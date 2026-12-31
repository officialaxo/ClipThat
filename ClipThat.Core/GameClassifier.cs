using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ClipThat.Core;

/// <summary>What can be learned about a window from outside its process.</summary>
public sealed record ProgramWindow(nint Handle, int ProcessId, string Path, string Class, string Title, bool Fullscreen);

public sealed record GameIdentity(string Key, string Name);

/// <summary>
/// Decides whether a window belongs to a game. Never opens a game's memory or modules, because anti-cheat systems watch for that.
/// </summary>
public sealed partial class GameClassifier(IGameLibraries libraries)
{
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Browsers
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "arc", "zen", "librewolf", "waterfox", "chromium", "iexplore",
        // Launchers and stores
        "steam", "steamwebhelper", "epicgameslauncher", "eadesktop", "ealauncher", "origin", "upc", "ubisoftconnect", "uplaywebcore",
        "battle.net", "galaxyclient", "riotclientservices", "riotclientux", "riotclientuxrender", "riot client", "xboxpcapp", "modrinthapp", "modrinth app",
        "curseforge", "prismlauncher", "multimc", "minecraftlauncher", "minecraft launcher", "rockstargameslauncher", "launcher", "socialclubhelper",
        "itch", "playnite.desktopapp", "playnite.fullscreenapp", "robloxplayerlauncher", "bloxstrap", "oculusclient", "vrmonitor", "vrdashboard",
        // Chat, media and streaming
        "discord", "discordptb", "discordcanary", "slack", "teams", "ms-teams", "zoom", "telegram", "whatsapp", "signal", "skype", "guilded",
        "spotify", "vlc", "mpv", "mpc-hc", "mpc-hc64", "mpc-be64", "potplayermini64", "wmplayer", "plex", "netflix", "stremio", "kodi", "itunes",
        "obs64", "obs32", "obs", "streamlabs obs", "xsplit.core", "medal", "medalencoder", "outplayed", "overwolf", "nvidia app", "nvidia overlay",
        "nvidia share", "nvcontainer", "radeonsoftware", "gamebar", "action", "bandicam", "fraps",
        // Creation tools and editors
        "robloxstudiobeta", "robloxstudio", "unity", "unity hub", "unrealeditor", "ue4editor", "godot", "blender", "photoshop", "illustrator",
        "afterfx", "adobe premiere pro", "resolve", "gimp", "krita", "paintdotnet", "aseprite", "code", "devenv", "rider64", "idea64", "claude",
        "cursor", "notepad++", "windowsterminal", "blockbench", "fl64", "ableton live",
        // Office, remote and system tools
        "winword", "excel", "powerpnt", "outlook", "onenote", "acrobat", "acrord32", "anydesk", "teamviewer", "parsecd", "moonlight", "vmware",
        "vmware-vmx", "virtualboxvm", "vmconnect", "wallpaper32", "wallpaper64", "lively", "rainmeter", "msiafterburner", "rtss",
        "sharex", "lightshot", "greenshot", "taskmgr", "explorer", "textinputhost", "lockapp", "clipthat", "clipthat.engine",
    };

    private static readonly string[] GenericNames =
        ["", "unity", "unityplayer", "bootstrappackagedgame", "unreal engine", "electron", "game", "application", "todo: <product name>", "java", "openjdk", "love", "godot engine"];

    private static readonly HashSet<string> PlainFolders = new(StringComparer.OrdinalIgnoreCase)
    { "bin", "bin64", "binaries", "win64", "win32", "wingdk", "x64", "x86", "build", "release", "windows", "game", "retail", "client", "system", "*" };

    public GameIdentity? Classify(ProgramWindow window, IReadOnlyList<GameEntry> entries)
    {
        // The user's own choice for this exact program always wins.
        var pathKey = PathRules.KeyFor(window.Path);
        if (entries.FirstOrDefault(e => e.Key == pathKey) is { } own)
            return own.Enabled ? new GameIdentity(own.Key, own.Name) : null;

        if (Identify(window) is not { } identity) return null;
        var saved = entries.FirstOrDefault(e => e.Key == identity.Key);
        if (saved is { Enabled: false }) return null;
        return saved is null ? identity : identity with { Name = saved.Name };
    }

    public GameIdentity? Identify(ProgramWindow window)
    {
        var exe = Path.GetFileNameWithoutExtension(window.Path);
        var folder = Path.GetDirectoryName(window.Path) ?? "";

        if (exe.StartsWith("RobloxPlayer", StringComparison.OrdinalIgnoreCase) && !NotGames.Contains(exe)) return new("known:roblox", "Roblox");
        if (exe.Equals("Minecraft.Windows", StringComparison.OrdinalIgnoreCase)) return new("known:minecraft bedrock", "Minecraft Bedrock");
        if (exe.Equals("java", StringComparison.OrdinalIgnoreCase) || exe.Equals("javaw", StringComparison.OrdinalIgnoreCase))
            return IsMinecraft(window) ? new("known:minecraft", "Minecraft") : null;

        if (NotGames.Contains(exe) || HelperName().IsMatch(exe)) return null;
        if (PathRules.IsInside(window.Path, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return null;
        if (window.Path.Contains(@"\oculus-client\", StringComparison.OrdinalIgnoreCase)) return null;

        if (libraries.FindStoreGame(window.Path) is { } store)
            return store.IsGame ? new(store.Key, store.Name) : null;

        if (libraries.IsKnownToWindows(window.Path) || HasGameFiles(window.Path, folder)
            || (window.Fullscreen && !IsBrowserBased(folder)))
            return new(PathRules.KeyFor(window.Path), NameFor(window.Path));

        return null;
    }

    private static bool IsMinecraft(ProgramWindow window) =>
        window.Class is "GLFW30" or "LWJGL" || window.Title.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase) && window.Class != "SunAwtFrame";

    /// <summary>Looks for files that game engines place next to the exe.</summary>
    private static bool HasGameFiles(string path, string folder)
    {
        if (path.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase)) return true;
        string[] markers =
        [
            "UnityPlayer.dll", "GameAssembly.dll", "steam_api64.dll", "steam_api.dll", "data.win", "lime.ndll",
            "nw.pak", Path.GetFileNameWithoutExtension(path) + ".pck",
        ];
        return markers.Any(m => File.Exists(Path.Combine(folder, m)));
    }

    /// <summary>Desktop apps built on a browser can go fullscreen without being games.</summary>
    private static bool IsBrowserBased(string folder) =>
        File.Exists(Path.Combine(folder, "chrome_100_percent.pak"))
        || File.Exists(Path.Combine(folder, "libcef.dll"))
        || File.Exists(Path.Combine(folder, "resources", "app.asar"));

    public static string NameFor(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            foreach (var candidate in new[] { info.ProductName, info.FileDescription })
            {
                var name = GameLibraries.CleanName(candidate ?? "");
                if (name.Length <= 60 && !GenericNames.Contains(name.ToLowerInvariant())) return name;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        var exe = BuildSuffix().Replace(Path.GetFileNameWithoutExtension(path), "");
        if (!GenericNames.Contains(exe.ToLowerInvariant()) && !PlainFolders.Contains(exe)) return exe;
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)!); dir?.Parent is not null; dir = dir.Parent)
            if (!PlainFolders.Contains(dir.Name)) return dir.Name;
        return exe;
    }

    [GeneratedRegex(@"crash|unins\d|^setup|installer|redist|easyanticheat|^eac|beservice|bootstrapper|updater|launcher|webhelper|cefprocess", RegexOptions.IgnoreCase)]
    private static partial Regex HelperName();

    [GeneratedRegex(@"-Win(?:64|32|GDK)-Shipping$", RegexOptions.IgnoreCase)]
    private static partial Regex BuildSuffix();
}
