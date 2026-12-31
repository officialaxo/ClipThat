namespace ClipThat.Core;

public enum FolderProblem { None, Invalid, Protected, DriveMissing, NotWritable }

public static class ClipFolder
{
    public static string WindowsDrive { get; } =
        Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;

    public static bool IsOnWindowsDrive(string path) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(path)), WindowsDrive, StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks a folder by creating it and writing to it.</summary>
    public static FolderProblem Prepare(string? path, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path.Trim())) return FolderProblem.Invalid;
        try { fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return FolderProblem.Invalid; }

        if (IsProtected(fullPath)) return FolderProblem.Protected;
        if (!Directory.Exists(Path.GetPathRoot(fullPath))) return FolderProblem.DriveMissing;

        try
        {
            Directory.CreateDirectory(fullPath);
            var probe = Path.Combine(fullPath, $".clipthat-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return FolderProblem.None;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return FolderProblem.NotWritable;
        }
    }

    private static bool IsProtected(string path) =>
        new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
        }.Any(f => PathRules.IsInside(path, Environment.GetFolderPath(f)));
}
