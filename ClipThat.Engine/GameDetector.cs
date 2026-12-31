using System.Runtime.InteropServices;
using ClipThat.Core;
using Microsoft.Win32.SafeHandles;

namespace ClipThat.Engine;

/// <summary>
/// Tracks running games. Reacts to Windows telling it when a window appears or comes to the front, so nothing is polled while idle.
/// </summary>
internal sealed unsafe partial class GameDetector : IDisposable
{
    private sealed class Session
    {
        public required RunningGame Game { get; init; }
        public required nint Window { get; set; }
        public long LastFocus { get; set; }
        public ProcessWait? Wait { get; set; }
        public RegisteredWaitHandle? Registration { get; set; }
        public bool Closing { get; set; }
    }

    private sealed class ProcessWait : WaitHandle
    {
        public ProcessWait(nint process) => SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true);
    }

    // A game may not look like one until it has loaded, so an unknown window is checked again a few times.
    private static readonly int[] RecheckDelays = [1500, 4000, 10000, 30000];
    private const int WindowGoneGrace = 3000;

    private static GameDetector? s_current;
    private readonly MessageLoop _loop;
    private readonly GameClassifier _classifier;
    private readonly Func<IReadOnlyList<GameEntry>> _entries;
    private readonly Dictionary<int, Session> _sessions = [];
    private readonly nint _hook, _shownHook, _uncloakedHook;
    private readonly HashSet<nint> _appearing = [];
    private long _focusCounter;
    private int _recheckId;

    public event Action<GameIdentity, string>? Started;
    public event Action? Changed;

    public GameDetector(MessageLoop loop, GameClassifier classifier, Func<IReadOnlyList<GameEntry>> entries)
    {
        (_loop, _classifier, _entries) = (loop, classifier, entries);
        s_current = this;
        _hook = SetWinEventHook(0x0003, 0x0003, 0, &OnForeground, 0, 0, 0x0002); // foreground changes, skipping our own process
        _shownHook = SetWinEventHook(0x8002, 0x8002, 0, &OnAppeared, 0, 0, 0x0002);
        _uncloakedHook = SetWinEventHook(0x8018, 0x8018, 0, &OnAppeared, 0, 0, 0x0002); // how store apps appear
        if (_hook == 0 || _shownHook == 0) Log.Write("Error: could not watch for window changes.");
    }

    public RunningGame? Current => _sessions.Values.MaxBy(s => s.LastFocus)?.Game;
    /// <summary>Follows the current game's window, from any thread.</summary>
    public Func<nint> CurrentWindow()
    {
        var session = _sessions.Values.MaxBy(s => s.LastFocus);
        return () => session?.Window ?? 0;
    }

    public List<string> RunningKeys => _sessions.Values.Select(s => s.Game.Key).Distinct().ToList();

    /// <summary>Checks everything that is open. Used at startup and after the user changes the games list.</summary>
    public void Rescan()
    {
        foreach (var session in _sessions.Values.ToList())
        {
            var window = WindowProbe.Describe(session.Window);
            if (window is not null && _classifier.Classify(window, _entries())?.Key != session.Game.Key) End(session, "removed by user");
        }
        foreach (var window in WindowProbe.OpenWindows()) Consider(window, focused: false);
        var front = GetForegroundWindow();
        if (front != 0) Check(front, attempt: 0);
    }

    [UnmanagedCallersOnly]
    private static void OnForeground(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        try { s_current?.Check(window, attempt: 0); }
        catch (Exception e) { Log.Write($"Error: {e}"); }
    }

    [UnmanagedCallersOnly]
    private static void OnAppeared(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            // Windows reports every menu, tooltip and button too, so those are dropped first.
            if (objectId != 0 || childId != 0 || GetAncestor(window, 2) != window || (GetWindowLong(window, -20) & 0x80) != 0) return;
            if (s_current is { } detector && detector._appearing.Add(window)) detector.CheckAppeared(window, attempt: 0);
        }
        catch (Exception e) { Log.Write($"Error: {e}"); }
    }

    /// <summary>Finds games that open behind other windows. The window may still be loading, so it is checked more than once.</summary>
    private void CheckAppeared(nint window, int attempt) => After(attempt == 0 ? 300 : RecheckDelays[attempt - 1], () =>
    {
        // Filling the screen only counts once the user goes there, because overlays and wallpapers do it too.
        var found = WindowProbe.Describe(window) is { } program && Consider(program with { Fullscreen = false }, focused: GetForegroundWindow() == window);
        if (found || attempt >= RecheckDelays.Length || IsWindow(window) == 0) _appearing.Remove(window);
        else CheckAppeared(window, attempt + 1);
    });

    private void Check(nint window, int attempt)
    {
        if (attempt == 0) { _recheckId++; CheckForClosedWindows(); }
        var program = WindowProbe.Describe(window);
        if (program is not null && Consider(program, focused: true)) return;

        if (attempt >= RecheckDelays.Length) return;
        var id = _recheckId;
        After(RecheckDelays[attempt], () =>
        {
            if (id == _recheckId && GetForegroundWindow() == window) Check(window, attempt + 1);
        });
    }

    private bool Consider(ProgramWindow program, bool focused)
    {
        if (_sessions.TryGetValue(program.ProcessId, out var known))
        {
            if (!WindowProbe.IsUsable(known.Window)) known.Window = program.Handle; // a loading window was replaced
            if (!focused) return true;
            known.Window = program.Handle;
            var before = Current;
            known.LastFocus = ++_focusCounter;
            if (!ReferenceEquals(before, Current)) Changed?.Invoke();
            return true;
        }

        if (_classifier.Classify(program, _entries()) is not { } identity) return false;

        var process = OpenProcess(0x00100000 | 0x1000, false, (uint)program.ProcessId); // wait for exit only
        var session = new Session
        {
            Game = new RunningGame(identity.Key, identity.Name, program.Path, program.ProcessId),
            Window = program.Handle,
            LastFocus = focused ? ++_focusCounter : 0,
        };
        _sessions[program.ProcessId] = session;
        if (process != 0)
        {
            session.Wait = new ProcessWait(process);
            session.Registration = ThreadPool.RegisterWaitForSingleObject(session.Wait,
                (_, _) => _loop.Post(() => End(session, "closed")), null, Timeout.Infinite, executeOnlyOnce: true);
        }
        else WatchWindow(session);

        Log.Write($"Game started: {identity.Name} [{identity.Key}] {program.Path}");
        Started?.Invoke(identity, program.Path);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Some games keep their process alive after the window closes. Others briefly replace the window, so wait before deciding.</summary>
    private void CheckForClosedWindows()
    {
        foreach (var session in _sessions.Values)
        {
            if (session.Closing || WindowProbe.IsUsable(session.Window)) continue;
            session.Closing = true;
            After(WindowGoneGrace, () =>
            {
                session.Closing = false;
                if (!_sessions.TryGetValue(session.Game.ProcessId, out var live) || live != session || WindowProbe.IsUsable(session.Window)) return;
                var other = WindowProbe.OpenWindows().FirstOrDefault(w => w.ProcessId == session.Game.ProcessId);
                if (other is not null) session.Window = other.Handle;
                else End(session, "window closed");
            });
        }
    }

    /// <summary>Only used when Windows refuses exit notifications for a protected game.</summary>
    private void WatchWindow(Session session) => After(WindowGoneGrace, () =>
    {
        if (!_sessions.TryGetValue(session.Game.ProcessId, out var live) || live != session) return;
        CheckForClosedWindows();
        WatchWindow(session);
    });

    private void End(Session session, string reason)
    {
        if (!_sessions.TryGetValue(session.Game.ProcessId, out var live) || live != session) return;
        _sessions.Remove(session.Game.ProcessId);
        Release(session);
        Log.Write($"Game ended: {session.Game.Name} ({reason})");
        Changed?.Invoke();
    }

    private static void Release(Session session)
    {
        session.Registration?.Unregister(null);
        session.Wait?.Dispose();
    }

    private void After(int milliseconds, Action action) =>
        _ = Task.Delay(milliseconds).ContinueWith(_ => _loop.Post(action), TaskScheduler.Default);

    public void Dispose()
    {
        foreach (var hook in new[] { _hook, _shownHook, _uncloakedHook }) if (hook != 0) UnhookWinEvent(hook);
        foreach (var session in _sessions.Values) Release(session);
        _sessions.Clear();
    }

    [LibraryImport("user32")] private static partial nint SetWinEventHook(uint min, uint max, nint module, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint pid, uint thread, uint flags);
    [LibraryImport("user32")] private static partial int UnhookWinEvent(nint hook);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial nint GetAncestor(nint window, uint kind);
    [LibraryImport("user32", EntryPoint = "GetWindowLongW")] private static partial int GetWindowLong(nint window, int index);
    [LibraryImport("user32")] private static partial int IsWindow(nint window);
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
}
