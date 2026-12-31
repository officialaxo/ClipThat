using System.Runtime.InteropServices;

namespace ClipThat.Engine;

/// <summary>Tells whether a program runs as administrator. Windows hides keys pressed in such a program from ClipThat.</summary>
internal static partial class Elevation
{
    public static bool Of(int processId)
    {
        var process = OpenProcess(0x1000, 0, processId); // the least there is to ask for
        if (process == 0) return false;
        nint token = 0;
        try
        {
            if (OpenProcessToken(process, 0x0008, out token) == 0) return false; // not known, so nothing is claimed
            return GetTokenInformation(token, 20, out var elevated, sizeof(int), out _) != 0 && elevated != 0;
        }
        finally { if (token != 0) _ = CloseHandle(token); _ = CloseHandle(process); }
    }

    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, int inherit, int id);
    [LibraryImport("advapi32", SetLastError = true)] private static partial int OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32")] private static partial int GetTokenInformation(nint token, int kind, out int value, int size, out int needed);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
