using ClipThat.Core;
using System.Runtime.InteropServices;

namespace ClipThat.Engine.Recording;

/// <summary>Records one chosen app, such as Discord. The app may start and close at any time.</summary>
internal sealed unsafe partial class AppSound : SoundCapture
{
    private readonly string _program;
    private readonly int _game;
    private nint _process;

    /// <param name="program">The file name, such as Discord.exe. Folders often change when an app updates.</param>
    public AppSound(string program, string name, int game, long start, SoundOutput output) : base(name, start, output)
    {
        (_program, _game) = (program, game);
        Begin();
    }

    protected override bool Lost => _process != 0 && WaitForSingleObject(_process, 0) == 0;
    protected override int RetrySeconds => 2;

    protected override void Open()
    {
        var id = SoundPrograms.Find(_program, _game);
        if (id == 0) throw new MediaException("Not running", 1);
        Closed();
        _process = OpenProcess(0x100000, 0, id);
        OpenProgram(id);
    }

    protected override void Opened() => Log.Write($"{Name} joined the recording");
    protected override void Failed(MediaException e) { if (e.Code != 1) base.Failed(e); }

    protected override void Closed()
    {
        if (_process != 0) _ = CloseHandle(_process);
        _process = 0;
    }

    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, int inherit, int id);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}

/// <summary>Finds which programs play sound.</summary>
internal static unsafe partial class SoundPrograms
{
    /// <summary>The program to record for an app, together with everything it started, or 0. Never includes the game.</summary>
    public static int Find(string program, int game) => Running().FindSound(program, game, Sounding());

    /// <summary>The files of programs that have played sound and are still open.</summary>
    public static List<string> List()
    {
        var found = new List<string>();
        var all = Running();
        foreach (var sounding in Sounding())
        {
            // Sound from the shared Windows browser part belongs to the app that opened it.
            var id = all.Line(sounding).FirstOrDefault(p => !ProgramTree.Same(p.Name, "msedgewebview2.exe"))?.Id ?? sounding;
            if (WindowProbe.PathOf((uint)id) is { } path && !found.Contains(path, StringComparer.OrdinalIgnoreCase)) found.Add(path);
        }
        return found;
    }

    private static long Started(int id)
    {
        var process = OpenProcess(0x1000, 0, id);
        if (process == 0) return 0;
        var ok = GetProcessTimes(process, out var created, out _, out _, out _);
        _ = CloseHandle(process);
        return ok == 0 ? 0 : created;
    }

    private static ProgramTree Running()
    {
        var found = new List<ProgramItem>();
        var list = CreateToolhelp32Snapshot(2, 0);
        if (list == -1) return new(found);
        var entry = new Entry { Size = (uint)sizeof(Entry) };
        for (var more = Process32First(list, &entry); more != 0; more = Process32Next(list, &entry))
            found.Add(new((int)entry.Id, (int)entry.Parent, new string(entry.File), Started((int)entry.Id)));
        _ = CloseHandle(list);
        return new(found);
    }

    /// <summary>Every program in the Windows volume mixer, on any speaker or headset. Those playing right now come first.</summary>
    private static List<int> Sounding()
    {
        var found = new List<int>();
        nint devices = 0, list = 0;
        try
        {
            _ = CoInitializeEx(0, 0);
            Guid kind = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), type = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
            if (CoCreateInstance(&kind, 0, 1, &type, &devices) < 0) return found;
            if (((delegate* unmanaged<nint, int, int, nint*, int>)Com.Method(devices, 3))(devices, 0, 1, &list) < 0) return found;
            uint count;
            ((delegate* unmanaged<nint, uint*, int>)Com.Method(list, 3))(list, &count);
            for (var i = 0u; i < count; i++)
            {
                nint device = 0, manager = 0, sessions = 0;
                try
                {
                    if (((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(list, 4))(list, i, &device) < 0) continue;
                    var managerType = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
                    if (((delegate* unmanaged<nint, Guid*, int, nint, nint*, int>)Com.Method(device, 3))(device, &managerType, 1, 0, &manager) < 0) continue;
                    if (((delegate* unmanaged<nint, nint*, int>)Com.Method(manager, 5))(manager, &sessions) < 0) continue;
                    int many;
                    ((delegate* unmanaged<nint, int*, int>)Com.Method(sessions, 3))(sessions, &many);
                    for (var s = 0; s < many; s++)
                    {
                        nint session = 0;
                        if (((delegate* unmanaged<nint, int, nint*, int>)Com.Method(sessions, 4))(sessions, s, &session) < 0) continue;
                        if (Com.TryQuery(session, new Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), out var details) >= 0)
                        {
                            uint id = 0;
                            ((delegate* unmanaged<nint, uint*, int>)Com.Method(details, 14))(details, &id);
                            int state = 0;
                            ((delegate* unmanaged<nint, int*, int>)Com.Method(session, 3))(session, &state);
                            if (id != 0 && state == 1) { found.Remove((int)id); found.Insert(0, (int)id); }
                            else if (id != 0 && !found.Contains((int)id)) found.Add((int)id);
                            Com.Release(ref details);
                        }
                        Com.Release(ref session);
                    }
                }
                finally { Com.Release(ref sessions); Com.Release(ref manager); Com.Release(ref device); }
            }
        }
        finally { Com.Release(ref list); Com.Release(ref devices); }
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entry { public uint Size, Usage, Id; public nuint Heap; public uint Module, Threads, Parent; public int Priority; public uint Flags; public fixed char File[260]; }

    [LibraryImport("ole32")] private static partial int CoInitializeEx(nint reserved, uint kind);
    [LibraryImport("ole32")] private static partial int CoCreateInstance(Guid* type, nint outer, uint context, Guid* asType, nint* result);
    [LibraryImport("kernel32")] private static partial nint CreateToolhelp32Snapshot(uint flags, uint process);
    [LibraryImport("kernel32", EntryPoint = "Process32FirstW")] private static partial int Process32First(nint list, Entry* entry);
    [LibraryImport("kernel32", EntryPoint = "Process32NextW")] private static partial int Process32Next(nint list, Entry* entry);
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, int inherit, int id);
    [LibraryImport("kernel32")] private static partial int GetProcessTimes(nint process, out long created, out long ended, out long system, out long user);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
