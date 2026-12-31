using System.Diagnostics;
using System.Runtime.InteropServices;
using ClipThat.Core;

namespace ClipThat.Engine;

/// <summary>
/// A second, sleeping copy of this program that starts the engine again after a crash. Quitting, or ending it in Task Manager, is
/// left alone. It gives its memory back to Windows and uses no processor time.
/// </summary>
internal static partial class Watcher
{
    public const string Watch = "--watch", Restarted = "--restarted";
    private const int MostCrashes = 3;

    /// <param name="crashes">How many crashes there have been shortly before this start.</param>
    public static void Start(int crashes)
    {
        _ = SetErrorMode(1 | 2); // Windows would hold a crashed program for seconds to write a report
        try { Process.Start(new ProcessStartInfo(AppPaths.EngineExe, $"{Watch} {Environment.ProcessId} {crashes}") { UseShellExecute = false })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { Log.Write($"Error: no restart after a crash. {e.Message}"); }
    }

    public static void Run(int engine, int crashes)
    {
        var process = OpenProcess(0x100000 | 0x1000, 0, engine); // wait, and read how it ended
        if (process == 0) return;
        var since = Stopwatch.StartNew();
        GC.Collect();
        _ = SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        _ = WaitForSingleObject(process, 0xFFFFFFFF);
        // A crash ends with a Windows error, which is negative. Being ended by another program gives 1 or -1.
        if (GetExitCodeProcess(process, out var code) == 0 || code is >= 0 or -1) return;
        crashes = since.Elapsed.TotalMinutes > 10 ? 1 : crashes + 1;
        Log.Write($"Error: the engine crashed (0x{code:X8})");
        if (crashes > MostCrashes) { Log.Write("Error: it keeps crashing, so it isn't started again"); return; }
        Process.Start(new ProcessStartInfo(AppPaths.EngineExe, $"{Restarted} {crashes}") { UseShellExecute = false })?.Dispose();
    }

    [LibraryImport("kernel32")] private static partial uint SetErrorMode(uint mode);
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, int inherit, int id);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32")] private static partial int GetExitCodeProcess(nint process, out int code);
    [LibraryImport("kernel32")] private static partial nint GetCurrentProcess();
    [LibraryImport("kernel32")] private static partial int SetProcessWorkingSetSize(nint process, nint least, nint most);
}
