using ClipThat.Core;

// Plain checks with no test framework, so nothing has to be downloaded.
var failed = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {name}"); if (!ok) failed++; }

var temp = Directory.CreateTempSubdirectory("clipthat-tests-").FullName;
try
{
    var classifier = new GameClassifier(new GameLibraries());
    ProgramWindow Win(string path, string cls = "Window", string title = "", bool full = false) => new(1, 1, path, cls, title, full);
    string? Name(ProgramWindow w, params GameEntry[] entries) => classifier.Classify(w, entries)?.Name;

    // Editing
    const long S = EditPlan.Second;
    var plan = EditPlan.For(10 * S).Split(2 * S)!.Split(5 * S)!;
    Check("split keeps everything", plan.Pieces.Count == 3 && new EditTimeline(plan).Length == 10 * S);
    Check("split too close to an edge is refused", plan.Split(2 * S + 10) is null);
    var cut = plan.RemovePiece(plan.Pieces[1].Id)!;
    Check("cut closes the gap", new EditTimeline(cut).Length == 7 * S && new EditTimeline(cut).ToSource(3 * S) == 6 * S && new EditTimeline(cut).ToOutput(6 * S) == 3 * S);
    Check("a cut-out moment lands on the next part", new EditTimeline(cut).ToOutput(3 * S) == 2 * S);
    var faded = new EditTimeline(cut.With(cut.Pieces[1] with { Transition = TransitionKind.Fade, TransitionTime = S }));
    Check("a fade overlaps two parts", faded.Length == 6 * S && faded.Parts[1].Start == S);
    var black = new EditTimeline(cut.With(cut.Pieces[1] with { Transition = TransitionKind.Black, TransitionTime = S }));
    Check("going through black does not change the length", black.Length == 7 * S && black.Parts[0].Out == S / 2 && black.Parts[1].In == S / 2);
    var slow = new EditTimeline(cut.With(cut.Pieces[0] with { Speed = 0.5 }));
    Check("text follows the moment it was put on", slow.Span(new EditItem { Start = 6 * S, End = 7 * S }) == (5 * S, 6 * S));
    Check("a sound keeps its own length", slow.Span(new EditItem { Kind = EditItemKind.Sound, Start = S, Duration = 3 * S }) == (2 * S, 5 * S));
    var part = cut.Cut(S, 7 * S)!;
    Check("a new clip keeps only what was chosen", part.Pieces.Count == 2 && part.Pieces[0].Start == S && part.Pieces[1].End == 7 * S && new EditTimeline(part).Length == 3 * S);
    Check("a new clip of a cut-out part is refused", cut.Cut(3 * S, 4 * S) is null);
    var song = (EditPlan.For(10 * S) with { Items = [new EditItem { Id = 5, Kind = EditItemKind.Sound, Start = S, Duration = 6 * S }, new EditItem { Id = 6, Start = 0, End = 2 * S }] }).Cut(4 * S, 9 * S)!;
    Check("a sound carries on in a new clip", song.Items is [{ Skip: 3 * S, Duration: 3 * S, Start: 4 * S }]);
    Check("vertical size", (plan with { Vertical = true }).Size(1920, 1080) == (1080, 1920));

    // Links
    Check("a short clip keeps its size", LinkSize.For(1920, 1080, 60, TimeSpan.FromSeconds(90)) is { Width: 1920, Height: 1080, Fps: 60, Bitrate: > 15_000_000 });
    Check("a long clip becomes 720p", LinkSize.For(1920, 1080, 60, TimeSpan.FromMinutes(12)) is { Width: 1280, Height: 720, Fps: 60 });
    Check("a very long clip becomes 540p at 30 FPS", LinkSize.For(1920, 1080, 60, TimeSpan.FromMinutes(30)) is { Width: 960, Height: 540, Fps: 30 });
    Check("an ultrawide clip keeps its shape", LinkSize.For(3440, 1440, 60, TimeSpan.FromMinutes(12)) is var wide && Math.Abs(wide!.Width / (double)wide.Height - 3440 / 1440.0) < 0.02);
    Check("a clip that is too long gets no link", LinkSize.For(1920, 1080, 60, LinkSize.Longest(LinkSize.Limit) + TimeSpan.FromSeconds(1)) is null && LinkSize.For(1920, 1080, 60, LinkSize.Longest(LinkSize.Limit) - TimeSpan.FromSeconds(1)) is not null);
    Check("a 30 second clip for Discord is 720p", LinkSize.For(1920, 1080, 60, TimeSpan.FromSeconds(30), LinkSize.Discord) is { Width: 1280, Height: 720, Fps: 60, Bitrate: < 5_000_000 });
    Check("a 3 minute clip for Discord still fits", LinkSize.For(1920, 1080, 60, TimeSpan.FromMinutes(3), LinkSize.Discord) is { Width: 640, Height: 360, Fps: 30 });
    Check("a 5 minute clip is too long for Discord", LinkSize.For(1920, 1080, 60, TimeSpan.FromMinutes(5), LinkSize.Discord) is null);

    // Settings for one game
    var usual = new RecordingSettings { Seconds = 60, Microphone = true, Quality = ClipQuality.Medium };
    Check("a game without changes follows the usual settings", new GameSettings().Over(usual) == usual.Validated() && new GameSettings().OrNothing() is null);
    Check("a game changes only what it sets", new GameSettings(Resolution: ClipResolution.P720, Microphone: false).Over(usual) is { Resolution: ClipResolution.P720, Microphone: false, Seconds: 60, Quality: ClipQuality.Medium });
    var gameFile = Path.Combine(temp, "own.json");
    SettingsStore.Save(gameFile, new Settings { Games = [new GameEntry { Key = "a", Name = "A", Path = "a.exe", Own = new(Fps: 30, Seconds: 9999) }] });
    Check("a game's settings are kept", SettingsStore.Load(gameFile).Games[0].Own is { Fps: 30, Resolution: null } own && own.Over(usual) is { Fps: 30, Seconds: 30 });
    foreach (var original in args)
    {
        var copy = Path.Combine(temp, "link.mp4");
        var made = LinkCopy.Write(original, copy, LinkSize.Limit);
        Check($"link copy of {Path.GetFileName(original)}", made == new FileInfo(copy).Length && Mp4.ReadDuration(copy) == Mp4.ReadDuration(original)
            && Mp4.ReadTracks(copy) is var after && Mp4.ReadTracks(original) is var before && after.Pictures == before.Pictures && after.Sounds.Select(s => s.Name).SequenceEqual(before.Sounds.Take(1).Select(s => s.Name)));
        File.Delete(copy);
        Check("nothing is written over the limit", LinkCopy.Write(original, copy, made - 1) == made && !File.Exists(copy));
    }

    // Steam
    var common = Path.Combine(temp, "steamapps", "common");
    Directory.CreateDirectory(common);
    void Manifest(string id, string name, string dir) => File.WriteAllText(Path.Combine(temp, "steamapps", $"appmanifest_{id}.acf"),
        $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{dir}\"\n}}");
    Manifest("730", "Counter-Strike 2", "Counter-Strike Global Offensive");
    Manifest("431960", "Wallpaper Engine", "wallpaper_engine");
    var cs = Path.Combine(common, @"Counter-Strike Global Offensive\game\bin\win64\cs2.exe");
    Check("steam game uses its store name", Name(Win(cs)) == "Counter-Strike 2");
    Check("steam game without a manifest uses its folder", Name(Win(Path.Combine(common, @"Old Game\old.exe"))) == "Old Game");
    Check("steam tool is not a game", Name(Win(Path.Combine(common, @"wallpaper_engine\ui.exe"), full: true)) is null);
    Check("crash reporter is not a game", Name(Win(Path.Combine(common, @"Old Game\UnityCrashHandler64.exe"))) is null);

    // Known programs
    Check("roblox", Name(Win(@"C:\r\Versions\version-0f7d2691d8c34f57\RobloxPlayerBeta.exe")) == "Roblox");
    Check("roblox studio is not a game", Name(Win(@"C:\r\Versions\version-0f7d2691d8c34f57\RobloxStudioBeta.exe", full: true)) is null);
    Check("minecraft java", Name(Win(@"C:\j\bin\javaw.exe", "GLFW30", "Minecraft 1.21")) == "Minecraft");
    Check("other java program", Name(Win(@"C:\j\bin\javaw.exe", "SunAwtFrame", "Some tool", true)) is null);
    Check("fullscreen browser", Name(Win(@"C:\b\chrome.exe", full: true)) is null);
    Check("windows program", Name(Win(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "x.exe"), full: true)) is null);

    // Guesses
    string Make(string dir, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp, dir)).FullName;
        foreach (var f in files) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, f))!); File.WriteAllText(Path.Combine(folder, f), ""); }
        return folder;
    }
    Check("unity game", Name(Win(Path.Combine(Make("Cool Game", "cool.exe", "UnityPlayer.dll"), "cool.exe"))) == "cool");
    Check("unreal game", Name(Win(Path.Combine(Make("u", "Sky-Win64-Shipping.exe"), "Sky-Win64-Shipping.exe"))) == "Sky");
    var plain = Path.Combine(Make("plain", "thing.exe"), "thing.exe");
    Check("unknown window", Name(Win(plain)) is null);
    Check("unknown fullscreen program", Name(Win(plain, full: true)) == "thing");
    Check("fullscreen browser-based app", Name(Win(Path.Combine(Make("el", "app.exe", @"resources\app.asar"), "app.exe"), full: true)) is null);

    // User choices
    GameEntry Entry(string key, bool on, string name = "Mine") => new() { Key = key, Name = name, Path = "x", Enabled = on };
    Check("user can add any program", Name(Win(plain), Entry(PathRules.KeyFor(plain), true)) == "Mine");
    Check("user can exclude a guess", Name(Win(plain, full: true), Entry(PathRules.KeyFor(plain), false)) is null);
    Check("user can exclude a store game", Name(Win(cs), Entry("steam:counter-strike global offensive", false)) is null);
    Check("key survives version folders", PathRules.KeyFor(@"C:\A\app-1.2.3\b.exe") == PathRules.KeyFor(@"c:\a\app-1.4.0\b.exe"));
    Check("similar folder names stay separate", !PathRules.IsInside(@"C:\Games2\a.exe", @"C:\Games"));

    // Clip folder
    var target = Path.Combine(temp, "my clips", "new");
    Check("clip folder is created", ClipFolder.Prepare(target + "\\", out var full) == FolderProblem.None && full == target && Directory.Exists(target));
    Check("write check leaves nothing behind", !Directory.EnumerateFileSystemEntries(target).Any());
    Check("empty path", ClipFolder.Prepare(" ", out _) == FolderProblem.Invalid);
    Check("relative path", ClipFolder.Prepare(@"clips", out _) == FolderProblem.Invalid);
    Check("windows folder", ClipFolder.Prepare(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\Clips", out _) == FolderProblem.Protected);
    Check("path escaping into windows", ClipFolder.Prepare(ClipFolder.WindowsDrive + @"a\..\Windows\Clips", out _) == FolderProblem.Protected);
    var free = Enumerable.Range('D', 23).Select(c => $@"{(char)c}:\").First(d => !Directory.Exists(d));
    Check("missing drive", ClipFolder.Prepare(free + "Clips", out _) == FolderProblem.DriveMissing);
    File.WriteAllText(Path.Combine(temp, "file"), "");
    Check("a file is not a folder", ClipFolder.Prepare(Path.Combine(temp, "file"), out _) == FolderProblem.NotWritable);

    // Recording settings
    var rec = new RecordingSettings();
    Check("ultrawide keeps its shape", rec.OutputSize(3440, 1440) == (1920, 804));
    Check("small games are not enlarged", rec.OutputSize(1281, 721) == (1280, 720));
    Check("same as game stops at 4K", (rec with { Resolution = ClipResolution.Game }).OutputSize(5120, 2880) == (3840, 2160));
    Check("the longest key decides what is kept ready", new RecordingSettings { ExtraKeys = [new(0x78, 0, 300), new(0, 0, 600)] }.Reach == 300);
    Check("extra keys are repaired", new RecordingSettings { ExtraKeys = [new(0x41, 0, 5), new(0x78, 0, 90)] }.Validated().ExtraKeys.SequenceEqual([new ClipKey(0, 0, 60), new ClipKey(0x78, 0, 90)]));
    Check("bad settings are repaired", (rec with { Seconds = 7, Fps = 500, Key = -1 }).Validated() == rec);
    Check("key names", KeyNames.For(0x77, KeyModifiers.None) == "F8" && KeyNames.For(0x43, KeyModifiers.Ctrl | KeyModifiers.Alt) == "Ctrl + Alt + C");
    Check("plain letters are refused as clip key", !KeyNames.Allowed(0x57, KeyModifiers.None) && !KeyNames.Allowed(0x57, KeyModifiers.Shift) && KeyNames.Allowed(0x57, KeyModifiers.Alt));

    Check("media keys sent by Fn combinations are accepted", KeyNames.Allowed(0xB3, KeyModifiers.None) && KeyNames.For(0xB3, KeyModifiers.None) == "Play/Pause");
    Check("Alt + 8 is accepted, plain 8 is not", KeyNames.Allowed(0x38, KeyModifiers.Alt) && !KeyNames.Allowed(0x38, KeyModifiers.None));

    // Typed clip lengths
    foreach (var (typed, expected) in new[] { ("45", 45), ("90 sec", 90), ("1:30", 90), ("2 min", 120), ("1m 30s", 90), ("1 min 30 sec", 90), ("5", 300), ("1.5 min", 90), ("9999", 600), ("12", 15), ("", 0), ("abc", 0), ("-5", 0), ("min", 0) })
        Check($"length \"{typed}\"", ClipLength.TryParse(typed, out var length) == (expected > 0) && length == expected);
    foreach (var seconds in new[] { 15, 60, 95, 600 }) Check($"length {seconds} reads back", ClipLength.TryParse(ClipLength.Name(seconds), out var same) && same == seconds);

    // Mixing
    {
        var mixed = new List<short>();
        var mixer = new Mixer(s => mixed.AddRange(s));
        mixer.Add(0, [1, 2, 3, 4]); mixer.Add(1, [10, 20]); mixer.Add(1, [30, 32767]); mixer.Add(1, [5, 6]);
        var before = mixed.Count;
        mixer.End(0);
        Check("mixer lines up, limits, and carries on alone", before == 4 && mixed.SequenceEqual(new short[] { 11, 22, 33, Mixer.Limit(32771), 5, 6 }));
        // Firefox as it was once found: the launcher that started it (20) has closed, and its number now belongs to one of Firefox's own tabs.
        var tree = new ProgramTree([new(1, 0, "explorer.exe", 1), new(10, 20, "firefox.exe", 100), new(20, 10, "firefox.exe", 110), new(30, 10, "firefox.exe", 120), new(50, 1, "game.exe", 200)]);
        Check("an app whose number was reused is found", tree.FindSound("Firefox.exe", 50, [30]) == 10 && tree.FindSound("firefox.exe", 50, []) == 10);
        tree = new ProgramTree([new(1, 0, "steam.exe", 1), new(2, 1, "helper.exe", 5), new(3, 1, "other.exe", 6), new(50, 1, "game.exe", 200), new(51, 50, "steam.exe", 210)]);
        Check("a launcher never brings the game along", tree.FindSound("steam.exe", 50, [51, 50, 3]) == 3 && tree.FindSound("game.exe", 50, [50]) == 0);
        Check("the copy playing sound is chosen", new ProgramTree([new(1, 0, "app.exe", 1), new(2, 0, "app.exe", 2)]).FindSound("app.exe", 9, [2, 1]) == 2);
        Check("mixing never goes past the limit", Mixer.Limit(90000) <= 32767 && Mixer.Limit(-90000) >= -32767 && Mixer.Limit(20000) == 20000);
        mixed.Clear();
        var three = new Mixer(s => mixed.AddRange(s), 3);
        three.Add(0, [1, 1]); three.Add(1, [2, 2]);
        var waits = mixed.Count == 0;
        three.Add(2, [4, 4]); three.End(1); three.Add(0, [1, 1]); three.Add(2, [4, 4]);
        Check("three sounds mix, and one may end", waits && mixed.SequenceEqual(new short[] { 7, 7, 5, 5 }));
        var apps = new RecordingSettings { Apps = [new("Discord.exe", "Discord", "", true, 500), new("discord.EXE", "Again", ""), new("", "Nameless", "")] }.Validated();
        Check("apps are cleaned up", apps.Apps.Count == 1 && apps.Apps[0].Volume == 200);
        var other = apps with { Apps = [new("Discord.exe", "Discord", "", true, 40)], GameVolume = 60 };
        Check("a volume change doesn't restart the recording", apps != other && apps.Fixed() == other.Fixed() && apps with { } == apps);
        var json = System.Text.Json.JsonSerializer.Serialize(new Settings { Recording = other }, SettingsJson.Default.Settings);
        Check("apps are saved and read back", System.Text.Json.JsonSerializer.Deserialize(json, SettingsJson.Default.Settings)!.Recording == other);
    }
    Check("microphone is off for new users", !new RecordingSettings().Microphone);

    // File names
    Check("unsafe game names", ClipFiles.SafeName("A: B/C?") == "A B C" && ClipFiles.SafeName("CON") == "CON game" && ClipFiles.SafeName("...") == "Game" && ClipFiles.SafeName("..\\..\\x") == ".. .. x");

    // Replay buffer, in memory and on disk
    foreach (var onDisk in new[] { false, true })
    {
        var name = onDisk ? "disk" : "memory";
        using var ring = new PacketRing(1000, onDisk ? Path.Combine(temp, "ring") : null);
        for (var i = 0; i < 50; i++) ring.Add(Enumerable.Repeat((byte)i, 90).ToArray(), i * 10, key: i % 5 == 0);
        var all = ring.Between(0, 10000);
        Check($"{name} buffer keeps only recent data", all.Count is > 5 and <= 11 && all[0].Key && all[^1].Time == 490);
        Check($"{name} buffer data is intact across the wrap", all.All(p => { var d = new byte[p.Length]; return ring.TryRead(p, d) && d.All(b => b == p.Time / 10); }));
        Check($"{name} buffer starts at the key before the cut", ring.Between(473, 485) is [{ Time: 450 }, .., { Time: 480 }]);
        var old = all[0];
        for (var i = 0; i < 12; i++) ring.Add(new byte[90], 1000 + i, true);
        Check($"{name} buffer reports overwritten data", !ring.TryRead(old, new byte[90]));
    }
    Check("disk buffer removes itself", !File.Exists(Path.Combine(temp, "ring")));

    // Stream conversion
    var h264 = new H264();
    var converted = h264.Convert([0, 0, 0, 1, 0x67, 100, 0, 40, 0, 0, 0, 1, 0x68, 9, 0, 0, 1, 0x65, 7, 7, 7], out var isKey).ToArray();
    Check("video headers are separated", h264.Sps!.SequenceEqual(new byte[] { 0x67, 100, 0, 40 }) && h264.Pps!.SequenceEqual(new byte[] { 0x68, 9 }));
    Check("video data is converted", isKey && converted.SequenceEqual(new byte[] { 0, 0, 0, 4, 0x65, 7, 7, 7 }));

    // Organizing and storage limit
    {
        var root = Path.Combine(temp, "library");
        var a = Directory.CreateDirectory(Path.Combine(root, "Game A")).FullName;
        string Clip(string name, int day, int megabytes = 1024)
        {
            var path = Path.Combine(a, name + ".mp4");
            using (var f = new FileStream(path, FileMode.CreateNew))
            {
                DeviceIoControl(f.SafeFileHandle, 0x900C4, 0, 0, 0, 0, out _, 0); // takes no real space
                f.SetLength((long)megabytes << 20);
            }
            File.SetCreationTime(path, new DateTime(2026, 1, day)); File.SetLastWriteTime(path, new DateTime(2026, 1, day));
            return path;
        }
        string[] Removed(int gb) => [.. StoragePlan.For(root, gb).Remove.Select(f => Path.GetFileNameWithoutExtension(f.Name))];
        FileInfo Info(string p) => new(p);

        var sessions = Enumerable.Range(1, 8).Select(d => Clip($"Game A session 2026-01-0{d} 10-00-00", d)).ToArray();
        var quick = Clip("Game A 2026-01-01 09-00-00", 1);
        var fooled = Clip("Game A session of my life", 1); // a name someone could type
        Check("sessions are recognized strictly", ClipFiles.IsSession(sessions[0]) && !ClipFiles.IsSession(quick) && !ClipFiles.IsSession(fooled));
        Check("own names are recognized", ClipFiles.HasOwnName(fooled) && !ClipFiles.HasOwnName(quick) && !ClipFiles.HasOwnName(sessions[0]));
        Check("limit removes the oldest sessions only", Removed(8) is [var r1, var r2] && r1.Contains("01-01") && r2.Contains("01-02"));
        Check("nothing goes while under the limit", Removed(10).Length == 0);
        ClipLibrary.SetFavorite(root, [sessions[0]], true);
        Check("favorites are never removed", Removed(8) is [var f1, var f2] && f1.Contains("01-02") && f2.Contains("01-03"));

        var renamed = ClipLibrary.Renamed(sessions[1], "Best run: ever?")!;
        ClipLibrary.Relocate(root, sessions[1], renamed);
        Check("a renamed session keeps its date and stays a session", Path.GetFileName(renamed) == "Best run ever.mp4" && File.GetCreationTime(renamed).Day == 2 && ClipLibrary.Open(root).IsSession(Info(renamed)) && Removed(8)[0] == "Best run ever");
        var clip = ClipLibrary.Renamed(quick, "Game A session 2026-01-01 08-00-00")!;
        ClipLibrary.Relocate(root, quick, clip);
        Check("a Quick Clip named like a session is still safe", !ClipLibrary.Open(root).IsSession(Info(clip)));
        var moved = ClipLibrary.MovedTo(sessions[0], Path.Combine(root, "Game B"));
        ClipLibrary.Relocate(root, sessions[0], moved);
        Check("moving to another game keeps the favorite", Path.GetFileName(moved) == "Game B session 2026-01-01 10-00-00.mp4" && ClipLibrary.Open(root).IsFavorite(Info(moved)));
        var outside = Path.Combine(a, "By Explorer.mp4");
        File.Move(sessions[2], outside);
        Check("a session renamed elsewhere is left alone", !ClipLibrary.Open(root).IsSession(Info(outside)));
        ClipLibrary.SetFavorite(root, [sessions[3]], true);
        File.Move(sessions[3], outside = Path.Combine(a, "Kept.mp4"));
        Check("a favorite renamed elsewhere is still one", ClipLibrary.Open(root).IsFavorite(Info(outside)));
        Check("the newest session always stays", !Removed(5).Any(n => n.Contains("01-08")) && StoragePlan.For(root, 5) is { Remove.Count: > 0 });
        Check("a taken name gets a number", Path.GetFileName(ClipLibrary.Renamed(fooled, "Kept")!) == "Kept (2).mp4");
        ClipLibrary.AddEdited(root, renamed, false);
        Check("an edited session is a normal clip", !ClipLibrary.Open(root).IsSession(Info(renamed)));

        var list = Path.Combine(root, ".clipthat.json");
        File.SetAttributes(list, FileAttributes.Normal);
        File.WriteAllText(list, "{ broken");
        Check("a damaged list falls back to the copy", ClipLibrary.Open(root).IsFavorite(Info(moved)));
        File.SetAttributes(list + ".bak", FileAttributes.Normal);
        File.WriteAllText(list + ".bak", "");
        var refused = false;
        try { StoragePlan.For(root, 5); } catch (IOException) { refused = true; }
        Check("nothing is removed when favorites can't be read", refused);
        int Gb(string text) => StoragePlan.TryParse(text, out var gb) ? gb : -1;
        Check("storage limits are understood", (Gb("100"), Gb("1.5 TB"), Gb("Off"), Gb("250gb"), Gb("2"), Gb("lots"), Gb("-5")) == (100, 1536, 0, 250, 5, -1, -1));
    }

    // Settings
    var file = Path.Combine(temp, "s", "settings.json");
    SettingsStore.Save(file, new Settings { ClipFolder = target, Games = [Entry("k", false)] });
    var loaded = SettingsStore.Load(file);
    Check("settings survive a restart", loaded.ClipFolder == target && loaded.Games is [{ Key: "k", Enabled: false }]);
    File.WriteAllText(file, """{"Games":[{"Key":"k","Name":"n","Path":"p"}],"Recording":{"Seconds":60}}""");
    var partial = SettingsStore.Load(file);
    var older = Path.Combine(temp, "older.json");
    File.WriteAllText(older, """{"Recording":{"PushToTalk":true,"TalkKey":66}}""");
    Check("push to talk from older settings is kept", SettingsStore.Load(older).Recording is { Talk: TalkMode.PushToTalk, TalkKey: 66, PushToTalk: false });
    Check("missing settings use their defaults", partial.Recording == new RecordingSettings { Seconds = 60 } && partial.Games[0].Enabled);
    Check("updates are looked for unless turned off", partial.CheckUpdates);
    const string site = "https://github.com/a/b/releases/download/";
    string Release(string tag, string name, string from, string hash) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"other.zip","size":1,"browser_download_url":"x"},{"name":"{{name}}","size":7,"digest":"{{hash}}","browser_download_url":"{{from}}"}]}""";
    var sum = "sha256:" + new string('a', 64);
    Check("a new version is read", Updates.Read(Release("v1.10.0", "ClipThat-Setup-1.10.0.exe", site + "v1.10.0/x.exe", sum), site) is { Size: 7, Version: { Major: 1, Minor: 10, Build: 0 } });
    Check("an installer from another place is refused", Updates.Read(Release("v1.1.0", "ClipThat-Setup-1.1.0.exe", "https://example.com/x.exe", sum), site) is null);
    Check("an installer without a checksum is refused", Updates.Read(Release("v1.1.0", "ClipThat-Setup-1.1.0.exe", site + "x.exe", ""), site) is null);
    Check("a release without an installer is ignored", Updates.Read(Release("v1.1.0", "source.zip", site + "x.exe", sum), site) is null);
    Check("a damaged answer is ignored", Updates.Read("<html>", site) is null && Updates.Read("{}", site) is null);
    File.WriteAllText(file, "{ broken");
    Check("damaged settings are kept aside", SettingsStore.Load(file).Games.Count == 0 && File.Exists(file + ".damaged"));
}
finally { Directory.Delete(temp, recursive: true); }

Console.WriteLine(failed == 0 ? "All passed" : $"{failed} failed");
return failed;

[System.Runtime.InteropServices.DllImport("kernel32")]
static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint code, nint a, int b, nint c, int d, out int e, nint f);
