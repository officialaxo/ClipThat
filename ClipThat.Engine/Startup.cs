using ClipThat.Core;
using Microsoft.Win32;

namespace ClipThat.Engine;

internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string Command => $"\"{AppPaths.EngineExe}\"";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue("ClipThat") as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("ClipThat", Command);
            else key.DeleteValue("ClipThat", throwOnMissingValue: false);
        }
    }
}
