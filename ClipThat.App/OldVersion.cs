using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>Closes parts of ClipThat still running from before an update, letting them finish saving first.</summary>
internal static class OldVersion
{
    private const int CloseTimeout = 25000;

    public static async Task CloseEngine(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var id)) return;
        try
        {
            using var engine = Process.GetProcessById(id);
            for (nint window = 0; (window = FindWindowEx(0, window, "ClipThatEngine", null)) != 0;)
            {
                GetWindowThreadProcessId(window, out var owner);
                if (owner == id) PostMessage(window, 0x0010, 0, 0); // the same as choosing Quit
            }
            using var limit = new CancellationTokenSource(CloseTimeout);
            await engine.WaitForExitAsync(limit.Token);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // One that runs as administrator can't be waited for, but it can be seen to go.
            for (var i = 0; i < CloseTimeout / 100 && File.Exists($@"\\.\pipe\{AppPaths.PipeName}"); i++) await Task.Delay(100);
        }
        catch (Exception e) when (e is ArgumentException or OperationCanceledException or InvalidOperationException) { }
    }

    /// <summary>Closes a window opened from another copy of ClipThat. Returns false if the open window is this same copy.</summary>
    public static bool CloseWindow()
    {
        var closed = false;
        foreach (var other in Process.GetProcessesByName("ClipThat"))
        {
            using (other)
            {
                try
                {
                    if (other.Id == Environment.ProcessId || string.Equals(other.MainModule?.FileName, AppPaths.AppExe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (other.CloseMainWindow() && other.WaitForExit(5000)) closed = true;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return closed;
    }

    [DllImport("kernel32")] private static extern bool GetNamedPipeServerProcessId(nint pipe, out int id);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int id);
    [DllImport("user32")] private static extern bool PostMessage(nint window, uint message, nint w, nint l);
}
