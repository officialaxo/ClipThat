namespace ClipThat.Core;

public static partial class ClipFiles
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    private const string SessionMark = " session ";

    /// <summary>True only for a name exactly as ClipThat writes it. See ClipLibrary for sessions with another name.</summary>
    public static bool IsSession(string path) => Default(path, SessionMark);

    /// <summary>False while a clip still has the name ClipThat gave it.</summary>
    public static bool HasOwnName(string path) => !Default(path, SessionMark) && !Default(path, " ");

    private static bool Default(string path, string mark)
    {
        var start = Path.GetFileName(Path.GetDirectoryName(path)) + mark;
        var name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && Time().IsMatch(name[start.Length..]);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d-\d\d-\d\d( \(\d+\))?$")] private static partial System.Text.RegularExpressions.Regex Time();

    public static string SafeName(string game, int longest = 60, string kind = "game")
    {
        var name = new string(game.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? ' ' : c).ToArray());
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        if (name.Length > longest) name = name[..longest].TrimEnd('.', ' ');
        return name.Length == 0 ? char.ToUpper(kind[0]) + kind[1..] : Reserved.Contains(name) ? $"{name} {kind}" : name;
    }

    /// <summary>A new path such as Clips\Portal 2\Portal 2 2026-12-30 21-05-33.mp4.</summary>
    public static string NewPath(string clipFolder, string game, DateTime when, bool session = false)
    {
        var name = SafeName(game);
        var path = Path.Combine(clipFolder, name, $"{name}{(session ? SessionMark : " ")}{when:yyyy-MM-dd HH-mm-ss}");
        var result = path + ".mp4";
        for (var i = 2; File.Exists(result); i++) result = $"{path} ({i}).mp4";
        return result;
    }
}
