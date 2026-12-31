using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClipThat.Core;

public sealed record StoreGame(string Key, string Name, bool IsGame = true);

public interface IGameLibraries
{
    StoreGame? FindStoreGame(string exePath);
    bool IsKnownToWindows(string exePath);
}

/// <summary>Reads what game stores and Windows already know about installed games.</summary>
public sealed partial class GameLibraries : IGameLibraries
{
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(1);

    // Tools sold or installed through Steam.
    private static readonly HashSet<string> SteamTools =
        ["228980", "250820", "431960", "365670", "431730", "1905180", "280680", "1840", "993090", "1070560", "1391110", "1628350"];

    private (DateTime At, List<(string Folder, string Name)> Games) _installs = (DateTime.MinValue, []);
    private (DateTime At, HashSet<string> Paths) _windows = (DateTime.MinValue, []);

    public StoreGame? FindStoreGame(string exePath)
    {
        exePath = exePath.Replace('/', '\\');
        if (FindSteam(exePath) is { } steam) return steam;

        if (DateTime.UtcNow - _installs.At > CacheTime) _installs = (DateTime.UtcNow, ReadInstalls());
        foreach (var (folder, name) in _installs.Games)
            if (PathRules.IsInside(exePath, folder)) return new StoreGame("store:" + name.ToLowerInvariant(), name);

        var match = StoreFolder().Match(exePath);
        if (!match.Success) return null;
        var title = match.Groups["name"].Value;
        return title.Equals("Riot Client", StringComparison.OrdinalIgnoreCase)
            ? new StoreGame("store:riot client", title, IsGame: false)
            : new StoreGame("store:" + title.ToLowerInvariant(), title);
    }

    public bool IsKnownToWindows(string exePath)
    {
        if (DateTime.UtcNow - _windows.At > CacheTime) _windows = (DateTime.UtcNow, ReadWindowsGames());
        return _windows.Paths.Contains(exePath);
    }

    private static StoreGame? FindSteam(string exePath)
    {
        var match = SteamFolder().Match(exePath);
        if (!match.Success) return null;
        var folder = match.Groups["folder"].Value;
        var name = folder;
        try
        {
            foreach (var manifest in Directory.EnumerateFiles(match.Groups["apps"].Value, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(manifest);
                if (!folder.Equals(Value(text, "installdir"), StringComparison.OrdinalIgnoreCase)) continue;
                name = Value(text, "name") ?? folder;
                if (Value(text, "appid") is { } id && SteamTools.Contains(id))
                    return new StoreGame("steam:" + folder.ToLowerInvariant(), name, IsGame: false);
                break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new StoreGame("steam:" + folder.ToLowerInvariant(), CleanName(name));

        static string? Value(string text, string key)
        {
            var m = Regex.Match(text, $"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }
    }

    private static List<(string, string)> ReadInstalls()
    {
        var found = new List<(string, string)>();

        var epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Epic\EpicGamesLauncher\Data\Manifests");
        if (Directory.Exists(epic))
        {
            foreach (var file in Directory.EnumerateFiles(epic, "*.item"))
            {
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                    var root = json.RootElement;
                    if (root.TryGetProperty("AppCategories", out var categories) && categories.ValueKind == JsonValueKind.Array
                        && categories.GetArrayLength() > 0 && !categories.EnumerateArray().Any(c => c.GetString() == "games")) continue;
                    if (root.TryGetProperty("InstallLocation", out var folder) && folder.GetString() is { Length: > 3 } f
                        && root.TryGetProperty("DisplayName", out var name) && name.GetString() is { Length: > 0 } n)
                        found.Add((f, CleanName(n)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
            }
        }

        using var gog = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        foreach (var id in gog?.GetSubKeyNames() ?? [])
        {
            using var game = gog!.OpenSubKey(id);
            if (game?.GetValue("path") is string { Length: > 3 } path && game.GetValue("gameName") is string { Length: > 0 } name)
                found.Add((path, CleanName(name)));
        }
        return found;
    }

    /// <summary>Windows keeps its own list of games it has seen, used by Game Bar and Game Mode.</summary>
    private static HashSet<string> ReadWindowsGames()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        foreach (var id in root?.GetSubKeyNames() ?? [])
        {
            using var game = root!.OpenSubKey(id);
            if (game?.GetValue("MatchedExeFullPath") is string { Length: > 0 } path) paths.Add(path);
        }
        return paths;
    }

    internal static string CleanName(string name) =>
        name.Replace("™", "").Replace("®", "").Replace("©", "").Trim();

    [GeneratedRegex(@"^(?<apps>.+\\steamapps)\\common\\(?<folder>[^\\]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex SteamFolder();

    [GeneratedRegex(@"\\(?:XboxGames|Riot Games|EA Games|Origin Games|Ubisoft Game Launcher\\games|GOG Games|Battle\.net Games)\\(?<name>[^\\]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex StoreFolder();
}
