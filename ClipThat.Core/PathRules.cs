using System.Text.RegularExpressions;

namespace ClipThat.Core;

public static partial class PathRules
{
    public static bool IsInside(string path, string folder)
    {
        if (folder.Length == 0) return false;
        folder = folder.Replace('/', '\\').TrimEnd('\\');
        path = path.Replace('/', '\\');
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && (path.Length == folder.Length || path[folder.Length] == '\\');
    }

    /// <summary>Identifies an exe across updates that change a version folder, such as version-0f7d2691 or app-1.2.3.</summary>
    public static string KeyFor(string exePath) =>
        "path:" + VersionFolder().Replace(exePath.Replace('/', '\\').ToLowerInvariant(), @"\*\");

    [GeneratedRegex(@"\\(?:version-[0-9a-f]{8,}|app-\d+(?:\.\d+)+|\d+(?:\.\d+){2,})\\")]
    private static partial Regex VersionFolder();
}
