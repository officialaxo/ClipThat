using System.Diagnostics;
using System.Runtime.InteropServices;
using ClipThat.Core;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine;

internal static class Program
{
    public const string CheckUpdate = "--check-update";

    /// <summary>
    /// "--restarted" comes from the watcher after a crash. "--replace" waits for the running engine to finish and takes over from it,
    /// followed by the user it is for, because Windows may have asked for another account.
    /// </summary>
    private static void Main(string[] args)
    {
        string? After(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        if (After(Watcher.Watch) is { } engine)
        {
            Watcher.Run(int.Parse(engine), int.Parse(args[^1]));
            return;
        }
        if (args is [CheckUpdate])
        {
            try { Updates.Check().GetAwaiter().GetResult(); }
            catch (Exception e) { Log.Write($"No answer about updates. {e.Message}"); }
            return;
        }
        var replace = After("--replace");
        if (replace is not null)
        {
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (me.User?.Value != replace) return;
            if (After("--data") is { } data) Environment.SetEnvironmentVariable("CLIPTHAT_DATA", data);
        }
        using var single = new Mutex(true, AppPaths.EngineMutex, out var first);
        try { if (!first && (replace is null || !single.WaitOne(30000))) return; }
        catch (AbandonedMutexException) { } // it is ours now
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Crash: {e.ExceptionObject}");
        var crashes = int.TryParse(After(Watcher.Restarted), out var count) ? count : 0;
        Watcher.Start(crashes);
        new Host(crashed: crashes > 0).Run();
    }
}

internal sealed partial class Host
{
    private const uint WmHotkey = 0x0312;
    private const int RetryDelay = 5000, BookmarkId = 1, ClipId = 2; // extra clip keys come after

    private readonly MessageLoop _loop = new();
    private readonly Settings _settings = SettingsStore.Load(AppPaths.SettingsFile);
    private readonly GameClassifier _classifier = new(new GameLibraries());
    private readonly GameDetector _detector;
    private readonly PipeServer _pipe;
    private readonly TrayIcon _tray;
    private Recorder? _recorder;
    private SessionTime? _played;
    private (int Process, RecordingSettings Settings, string Folder)? _recording;
    private List<(int Id, int Key, KeyModifiers Modifiers)> _hotkeys = [];
    private string? _saveProblem, _lastClip, _storageProblem, _update;
    private readonly Dictionary<string, (string Title, string Reason)> _troubles = [];
    private readonly Dictionary<string, (string Reason, long Time)> _warned = [];
    private readonly HashSet<string> _told = []; // warnings the user is waiting to hear the end of
    private bool _crashed, _adminGame;
    private int _checkedGame;
    private Task _tidying = Task.CompletedTask;
    private readonly List<SavingClip> _saving = [];
    private int _lastSaving;
    private Task _saves = Task.CompletedTask;
    private readonly List<Task> _finishing = [];

    /// <param name="crashed">The watcher started it again after a crash.</param>
    public Host(bool crashed)
    {
        _crashed = crashed;
        if (crashed) _ = Task.Delay(30000).ContinueWith(_ => _loop!.Post(() => _crashed = false), TaskScheduler.Default);
        _detector = new GameDetector(_loop, _classifier, () => _settings.Games);
        _detector.Started += Remember;
        _detector.Changed += () => { UpdateRecorder(); Publish(); };
        _pipe = new PipeServer(
            command => _loop.Post(() => Apply(command)),
            send => _loop.Post(() => send(new EngineMessage(State()))));
        _tray = new TrayIcon(_loop.Window) { Open = OpenApp, Quit = _loop.Close };
        Microphone.MuteChanged = muted => _loop.Post(() => ClippedBox.Show(_detector.CurrentWindow()(), muted ? "Voice muted" : "Voice on"));
        _loop.OnMessage = (message, id, l) =>
        {
            if (message != WmHotkey) return _tray.Handle(message, l);
            if (id == BookmarkId) Bookmark();
            else if (id == ClipId) SaveClip(Recording.Seconds);
            else if (id - ClipId - 1 is >= 0 and var extra && extra < _settings.Recording.ExtraKeys.Count) SaveClip(_settings.Recording.ExtraKeys[(int)extra].Seconds);
            return true;
        };
        _loop.OnClosing = Shutdown;
    }

    public void Run()
    {
        Log.Write($"Engine started{(_crashed ? " again after a crash" : "")}{(Environment.IsPrivilegedProcess ? " as administrator" : "")}");
        _pipe.Start();
        if (_settings.ClipFolder is { } folder && SessionFile.FindUnfinished(folder) is { Count: > 0 } unfinished)
            _finishing.Add(Task.Run(() =>
            {
                foreach (var file in unfinished)
                {
                    try { Log.Write($"Recovered an interrupted session: {SessionFile.Finish(file)}"); }
                    catch (Exception e) { Log.Write($"Error: could not recover {file}. {e.Message}"); }
                }
                _loop.Post(() => { Publish(); Tidy(); });
            }));
        else Tidy();
        _loop.Post(_detector.Rescan);
        if (Updates.Possible) WatchForUpdates();
        _loop.Run();
    }

    /// <summary>Looks once a day, and never during a game. A separate run of this program does it, so the engine never loads what the internet needs.</summary>
    private void WatchForUpdates()
    {
        _update = Updates.Ready()?.Version.ToString();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(Updates.Testing ? TimeSpan.FromSeconds(2) : TimeSpan.FromMinutes(5));
                if (!_settings.CheckUpdates || _detector.Current is not null || !Updates.Due) continue;
                try
                {
                    using var check = Process.Start(new ProcessStartInfo(AppPaths.EngineExe, Program.CheckUpdate) { UseShellExecute = false });
                    await check!.WaitForExitAsync();
                    _loop.Post(ShowUpdate);
                }
                catch (System.ComponentModel.Win32Exception e) { Log.Write($"Error: updates not checked. {e.Message}"); }
                if (Updates.Due) await Task.Delay(TimeSpan.FromHours(1)); // no internet, perhaps
            }
        });
    }

    private void ShowUpdate()
    {
        var found = Updates.Ready()?.Version.ToString();
        if (found == _update) return;
        _update = found;
        if (found is not null) Log.Write($"Version {found} is available");
        Publish();
    }

    private void Shutdown()
    {
        _pipe.Broadcast(new EngineMessage(null, Quit: true));
        _recorder?.Stop();
        Task.WaitAll([_saves, .. _finishing], 20000); // finish anything being saved
        _detector.Dispose();
        _tray.Dispose();
        Log.Write("Engine stopped");
        Thread.Sleep(100); // let the app receive the message
    }

    private EngineState State() =>
        new(_detector.Current, _detector.RunningKeys, [.. _settings.Games], _settings.ClipFolder, Startup.Enabled,
            _settings.Recording, Problem(), _lastClip, AppPaths.Build, [.. _saving], _settings.StorageLimit, _adminGame, _settings.CheckUpdates, _update);

    /// <summary>The most important thing that is wrong.</summary>
    private string? Problem()
    {
        foreach (var kind in new[] { "folder", "recording", "picture", "session", "save", "key", "sound", "microphone" })
        {
            if (kind == "save" && _saveProblem is not null) return _saveProblem;
            if (_troubles.TryGetValue(kind, out var trouble)) return $"{trouble.Title}. {trouble.Reason}";
        }
        return _storageProblem;
    }

    /// <summary>Remembers what is wrong, and tells the user in the game when it begins and when it is over.</summary>
    private void Trouble(string kind, string? reason)
    {
        if (reason is null ? !_troubles.Remove(kind) : _troubles.TryGetValue(kind, out var now) && now.Reason == reason) return;
        if (reason is not null)
        {
            var title = kind switch
            {
                "session" => "Full session stopped",
                "microphone" => "Your voice isn't being recorded",
                "sound" => "The game's sound isn't being recorded",
                "key" => "A key doesn't work",
                _ => "Not recording",
            };
            _troubles[kind] = (title, reason);
            // The same thing again within a minute would only be a nuisance.
            if (!_warned.TryGetValue(kind, out var last) || last.Reason != reason || Clock.Now - last.Time > 60 * Clock.Second)
            {
                _warned[kind] = (reason, Clock.Now);
                _told.Add(kind);
                Warn(title, reason);
            }
        }
        else if (_told.Contains(kind))
            _ = Task.Delay(3000).ContinueWith(_ => _loop.Post(() =>
            {
                // It has to last a moment before it counts as over.
                if (_recorder is null || _troubles.ContainsKey(kind) || !_told.Remove(kind)) return;
                if (kind is "key" or "folder") return;
                Log.Write("Recording again");
                ClippedBox.Show(_detector.CurrentWindow()(), "Recording again");
            }), TaskScheduler.Default);
        Publish();
    }

    private void Warn(string title, string reason, bool sound = true)
    {
        Log.Write($"Warned: {title}. {reason}");
        if (sound) ClipSound.Failed();
        ClippedBox.Warn(_detector.CurrentWindow()(), title, reason);
    }

    /// <summary>Said once for every game.</summary>
    private void CheckAdministrator(RunningGame? game)
    {
        if (game?.ProcessId == _checkedGame) return;
        _checkedGame = game?.ProcessId ?? 0;
        _adminGame = game is not null && !Environment.IsPrivilegedProcess && Elevation.Of(game.ProcessId);
        if (_adminGame) Warn("This game runs as administrator", "Your keys may not work here. Open ClipThat to fix it.", sound: false);
    }

    /// <summary>The settings for the current game.</summary>
    private RecordingSettings Recording =>
        _detector.Current is { } game && _settings.Games.Find(g => g.Key == game.Key)?.Own is { } own ? own.Over(_settings.Recording) : _settings.Recording;

    /// <summary>Records the current game when there is one and the user has chosen where clips go.</summary>
    private void UpdateRecorder()
    {
        var game = _detector.Current;
        (int, RecordingSettings, string)? wanted = game is not null && _settings.ClipFolder is { } folder
            ? (game.ProcessId, Relevant(Recording), folder) : null;
        if (wanted is var (process, settings, target) && _recording is { } now && now.Process == process && now.Folder == target
            && now.Settings != settings && now.Settings.Fixed() == settings.Fixed() && _recorder?.TryChange(settings) == true)
            _recording = wanted;
        if (wanted != _recording)
        {
            if (wanted?.Item1 != _recording?.Process) Microphone.Muted = false; // every game starts with the voice on
            _recorder?.Stop();
            _recorder = null;
            _saveProblem = null;
            _troubles.Clear();
            _told.Clear();
            if (wanted?.Item1 != _recording?.Process) _warned.Clear();
            _recording = wanted;
            if (wanted is not null)
            {
                StartRecorder(game!);
                if (_crashed) Warn("Recording was interrupted", "ClipThat closed by mistake and started again.");
                _crashed = false;
            }
        }
        Trouble("folder", game is not null && _settings.ClipFolder is null ? "Choose a clip folder in ClipThat." : null);
        CheckAdministrator(game);
        UpdateHotkey();
    }

    /// <summary>Leaves out choices that change nothing right now, so changing them never interrupts a recording.</summary>
    private static RecordingSettings Relevant(RecordingSettings settings)
    {
        settings = settings with { Seconds = settings.Reach, ExtraKeys = [], Key = 0, Modifiers = 0, BookmarkKey = 0, BookmarkModifiers = 0, Apps = new(settings.Apps.Where(a => a.Enabled)) };
        if (!settings.Microphone) settings = settings with { Talk = TalkMode.Always };
        if (!settings.Microphone && !settings.Voice) settings = settings with { MicrophoneDevice = null };
        return settings.Talk != TalkMode.Always ? settings : settings with { TalkKey = 0 };
    }

    private void StartRecorder(RunningGame game)
    {
        if (_played?.ProcessId != game.ProcessId) _played = new SessionTime(game.ProcessId);
        Recorder? recorder = null;
        SavingClip? session = null;
        recorder = _recorder = new Recorder(game, Recording, _settings.ClipFolder!, _detector.CurrentWindow(), (kind, problem) => _loop.Post(() =>
        {
            if (_recorder != recorder) return;
            if (kind == "recording" && problem is not null)
                _ = Task.Delay(RetryDelay).ContinueWith(_ => _loop.Post(() => { if (_recorder == recorder) StartRecorder(game); }), TaskScheduler.Default);
            Trouble(kind, problem);
        }), () => _loop.Post(() => session = BeginSaving(game.Name, session: true)), path => _loop.Post(() =>
        {
            _lastClip = path ?? _lastClip;
            EndSaving(session, path);
            session = null;
        }), notice => _loop.Post(() => { _saveProblem = notice; Warn("Something isn't working", notice); Publish(); }), () => _loop.Post(() => { if (_recorder == recorder) SaveClip(Recording.Seconds); }), _played);
        _finishing.RemoveAll(t => t.IsCompleted);
        _finishing.Add(recorder.Done);
    }

    /// <summary>The keys are only taken while recording, so other programs can use them the rest of the time.</summary>
    private void UpdateHotkey()
    {
        List<(int Id, int Key, KeyModifiers Modifiers)> wanted = [];
        if (_recorder is not null)
        {
            var recording = Recording;
            wanted.Add((ClipId, recording.Key, recording.Modifiers));
            wanted.AddRange(recording.ExtraKeys.Select((k, i) => (ClipId + 1 + i, k.Key, k.Modifiers)));
            if (recording.Mode == RecordingMode.FullSession) wanted.Add((BookmarkId, recording.BookmarkKey, recording.BookmarkModifiers));
            wanted.RemoveAll(k => k.Key == 0);
        }
        if (wanted.SequenceEqual(_hotkeys)) return;
        foreach (var (id, _, _) in _hotkeys) UnregisterHotKey(_loop.Window, id);
        _hotkeys = wanted;
        var taken = wanted.Where(k => RegisterHotKey(_loop.Window, k.Id, (uint)k.Modifiers | 0x4000, (uint)k.Key) == 0).Select(k => KeyNames.For(k.Key, k.Modifiers)).ToList();
        Trouble("key", taken.Count == 0 ? null : $"{string.Join(" and ", taken)} {(taken.Count == 1 ? "is" : "are")} used by another program");
    }

    private void Bookmark()
    {
        if (_recorder?.Bookmark() == true) ClippedBox.Show(_detector.CurrentWindow()(), "Bookmarked");
    }

    private void SaveClip(int seconds)
    {
        if (_recorder is null) return;
        var saving = BeginSaving(_detector.Current?.Name ?? "", session: false);
        var save = _recorder.Clip(seconds);
        var window = _detector.CurrentWindow()();
        _saves = _saves.ContinueWith(_ =>
        {
            try
            {
                var path = save();
                ClipSound.Saved();
                ClippedBox.Show(window);
                _loop.Post(() => { (_lastClip, _saveProblem) = (path, null); EndSaving(saving, path); });
            }
            catch (Exception e)
            {
                Log.Write($"Error: clip not saved. {e}");
                ClipSound.Failed();
                var reason = e is IOException ? e.Message : "Something went wrong";
                ClippedBox.Warn(window, "The clip wasn't saved", reason);
                _loop.Post(() => { _saveProblem = $"The clip wasn't saved. {reason}"; EndSaving(saving, null); });
            }
        }, TaskScheduler.Default);
    }

    /// <summary>Keeps clips under the storage limit. Works in the background, one check at a time.</summary>
    private void Tidy()
    {
        _tidying = _tidying.ContinueWith(_ =>
        {
            string? problem = null;
            try
            {
                if (_settings is { StorageLimit: > 0, ClipFolder: { } folder } && Directory.Exists(folder))
                {
                    // Planned again before every file, in case the limit or a favorite has just changed.
                    var plan = StoragePlan.For(folder, _settings.StorageLimit);
                    while (plan.Remove.Count > 0)
                    {
                        var session = plan.Remove[0];
                        session.Delete();
                        Log.Write($"Storage limit removed a full session: {session.FullName}");
                        if (_settings.StorageLimit <= 0 || _settings.ClipFolder != folder) break;
                        plan = StoragePlan.For(folder, _settings.StorageLimit);
                    }
                    if (plan.Over) problem = $"Clips use {StoragePlan.Size(plan.Used)}, more than your storage limit";
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Something is open or can't be read. Nothing newer is removed in its place.
                Log.Write($"Error: storage limit not applied. {e.Message}");
            }
            _loop.Post(() => { _storageProblem = problem; Publish(); });
        }, TaskScheduler.Default);
    }

    /// <summary>Lets the app show a clip from the moment it is made.</summary>
    private SavingClip BeginSaving(string game, bool session)
    {
        var saving = new SavingClip(++_lastSaving, game, DateTime.Now, session);
        _saving.Add(saving);
        Publish();
        return saving;
    }

    private void EndSaving(SavingClip? saving, string? path)
    {
        if (path is not null && _settings.StorageLimit > 0) Tidy();
        var index = _saving.FindIndex(s => s.Id == saving?.Id);
        if (index >= 0 && path is not null)
        {
            if (saving!.Session) // it was there all along, so it becomes the clip right away
            {
                _saving.RemoveAt(index);
                Publish();
                return;
            }
            // Most clips are saved faster than anyone could see.
            _saving[index] = saving! with { Path = path };
            var left = Math.Max(1000, 2200 - (int)(DateTime.Now - saving.Started).TotalMilliseconds);
            _ = Task.Delay(Math.Min(left, 2200)).ContinueWith(_ => _loop.Post(() => { _saving.RemoveAll(s => s.Id == saving.Id); Publish(); }), TaskScheduler.Default);
        }
        else if (index >= 0) _saving.RemoveAt(index);
        Publish();
    }

    [LibraryImport("user32")] private static partial int RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [LibraryImport("user32")] private static partial int UnregisterHotKey(nint window, int id);

    private void Publish()
    {
        _tray.SetTooltip(_detector.Current is { } game ? $"ClipThat - {game.Name}" : "ClipThat");
        _pipe.Broadcast(new EngineMessage(State()));
    }

    private void Save()
    {
        try { SettingsStore.Save(AppPaths.SettingsFile, _settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"Error: settings not saved. {e.Message}"); }
    }

    private void Remember(GameIdentity game, string path)
    {
        var index = _settings.Games.FindIndex(g => g.Key == game.Key);
        if (index >= 0) _settings.Games[index] = _settings.Games[index] with { Path = path, LastPlayed = DateTime.UtcNow };
        else _settings.Games.Add(new GameEntry { Key = game.Key, Name = game.Name, Path = path, LastPlayed = DateTime.UtcNow });
        Save();
    }

    private void Apply(EngineCommand command)
    {
        switch (command.Kind)
        {
            case CommandKind.AddGame when File.Exists(command.Target):
                AddGame(command.Target);
                break;
            case CommandKind.SetGameEnabled:
                var index = _settings.Games.FindIndex(g => g.Key == command.Target);
                if (index < 0) break;
                _settings.Games[index] = _settings.Games[index] with { Enabled = command.Value };
                break;
            case CommandKind.SetGameSettings:
                var changed = _settings.Games.FindIndex(g => g.Key == command.Target);
                if (changed >= 0) _settings.Games[changed] = _settings.Games[changed] with { Own = command.Game?.OrNothing() };
                break;
            case CommandKind.RemoveGame:
                _settings.Games.RemoveAll(g => g.Key == command.Target);
                break;
            case CommandKind.SetClipFolder:
                if (ClipFolder.Prepare(command.Target, out var folder) == FolderProblem.None) _settings.ClipFolder = folder;
                Tidy();
                break;
            case CommandKind.SetStorageLimit when int.TryParse(command.Target, out var limit):
                _settings.StorageLimit = limit <= 0 ? 0 : Math.Max(limit, StoragePlan.Smallest);
                Tidy();
                break;
            case CommandKind.CheckStorage:
                Tidy();
                return;
            case CommandKind.SetCheckUpdates:
                _settings.CheckUpdates = command.Value;
                break;
            case CommandKind.UpdatesChecked:
                ShowUpdate();
                return;
            case CommandKind.SetStartWithWindows:
                Startup.Enabled = command.Value;
                break;
            case CommandKind.SetRecording when command.Recording is { } recording:
                _settings.Recording = recording.Validated();
                break;
        }
        Save();
        if (command.Kind is CommandKind.AddGame or CommandKind.SetGameEnabled) _detector.Rescan();
        UpdateRecorder();
        Publish();
    }

    private void AddGame(string path)
    {
        // Use the store's identity when there is one, so a game never appears twice.
        var known = _classifier.Identify(new ProgramWindow(0, 0, path, "", "", Fullscreen: false));
        var identity = known ?? new GameIdentity(PathRules.KeyFor(path), GameClassifier.NameFor(path));
        var index = _settings.Games.FindIndex(g => g.Key == identity.Key);
        if (index >= 0) _settings.Games[index] = _settings.Games[index] with { Enabled = true };
        else _settings.Games.Add(new GameEntry { Key = identity.Key, Name = identity.Name, Path = path });
    }

    private static void OpenApp()
    {
        if (!File.Exists(AppPaths.AppExe)) { Log.Write("Error: ClipThat.exe is missing."); return; }
        // Explorer opens the window as an ordinary program even when the engine runs as administrator.
        Process.Start(Environment.IsPrivilegedProcess ? new ProcessStartInfo("explorer.exe", $"\"{AppPaths.AppExe}\"") : new ProcessStartInfo(AppPaths.AppExe) { UseShellExecute = false })?.Dispose();
    }
}
