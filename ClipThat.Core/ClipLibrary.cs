using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipThat.Core;

/// <summary>What ClipThat remembers about a clip. Size and times recognize it after it is renamed outside ClipThat.</summary>
public sealed record ClipMark(string Path, long Size, DateTime Created, DateTime Changed, bool Favorite, bool Session)
{
    public bool Fits(FileInfo file) => file.Length == Size && Near(file.LastWriteTimeUtc, Changed);
    public bool IsSame(FileInfo file) => Fits(file) && Near(file.CreationTimeUtc, Created); // a copy is created later
    private static bool Near(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) <= 2; // some drives round times
}

/// <summary>
/// Favorites, and which clips are full sessions once their name no longer says so. Kept in the clip folder so it moves along with it.
/// Only the app writes it. The engine reads it before the storage limit removes anything.
/// </summary>
public sealed class ClipLibrary
{
    private const string FileName = ".clipthat.json";
    private static readonly Lock Writing = new();

    private readonly string _folder;
    private readonly Dictionary<string, ClipMark> _marks;

    private ClipLibrary(string folder, IEnumerable<ClipMark> marks)
    {
        _folder = folder;
        _marks = marks.Where(m => m.Path is not null).DistinctBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Throws when there is a list that can't be read, so nobody mistakes that for having no favorites.</summary>
    public static ClipLibrary Open(string folder)
    {
        var file = Path.Combine(folder, FileName);
        Exception? problem = null;
        foreach (var path in new[] { file, file + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try { return new(folder, JsonSerializer.Deserialize(File.ReadAllBytes(path), LibraryJson.Default.ListClipMark) ?? []); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { problem = e; }
        }
        return problem is null ? new(folder, []) : throw new IOException("The list of favorites can't be read", problem);
    }

    public bool IsFavorite(FileInfo file) => At(file.FullName) is { } mark ? mark.Favorite : Moved(file)?.Favorite == true;

    public bool IsSession(FileInfo file) =>
        (At(file.FullName) is { } mark && mark.Fits(file) ? mark : Moved(file))?.Session ?? ClipFiles.IsSession(file.FullName);

    private ClipMark? At(string path) => _marks.GetValueOrDefault(Path.GetRelativePath(_folder, path));
    private ClipMark? Moved(FileInfo file) => _marks.Values.FirstOrDefault(m => m.IsSame(file) && !File.Exists(Path.Combine(_folder, m.Path)));

    private void Set(string path, FileInfo like, bool favorite, bool session)
    {
        var name = Path.GetRelativePath(_folder, path);
        if (!favorite && session == ClipFiles.IsSession(path)) _marks.Remove(name);
        else _marks[name] = new ClipMark(name, like.Length, like.CreationTimeUtc, like.LastWriteTimeUtc, favorite, session);
    }

    private static void Change(string folder, Action<ClipLibrary> change)
    {
        lock (Writing)
        {
            var library = Open(folder);
            var before = library._marks.Values.ToHashSet();
            change(library);
            if (before.SetEquals(library._marks.Values)) return;
            var file = Path.Combine(folder, FileName);
            var temp = file + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, [.. library._marks.Values], LibraryJson.Default.ListClipMark);
                stream.Flush(flushToDisk: true);
            }
            File.SetAttributes(temp, FileAttributes.Hidden);
            if (File.Exists(file)) File.Replace(temp, file, file + ".bak", ignoreMetadataErrors: true);
            else File.Move(temp, file);
        }
    }

    public static void SetFavorite(string folder, IEnumerable<string> clips, bool favorite) => Change(folder, library =>
    {
        foreach (var file in clips.Select(c => new FileInfo(c)).Where(f => f.Exists)) library.Set(file.FullName, file, favorite, library.IsSession(file));
    });

    /// <summary>For an edited clip, which is never a full session any more.</summary>
    public static void AddEdited(string folder, string clip, bool favorite) => Change(folder, library => library.Set(clip, new FileInfo(clip), favorite, session: false));

    /// <summary>Renames or moves a clip. What is known about it is written under the new name first, so a favorite is protected the whole time.</summary>
    public static void Relocate(string folder, string from, string to)
    {
        var file = new FileInfo(from);
        var created = file.CreationTimeUtc;
        var inside = PathRules.IsInside(to, folder);
        if (inside) Change(folder, library => library.Set(to, file, library.IsFavorite(file), library.IsSession(file)));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
        }
        catch
        {
            if (inside && !from.Equals(to, StringComparison.OrdinalIgnoreCase)) Forget(to);
            throw;
        }
        try { File.SetCreationTimeUtc(to, created); } // another drive would give it today's date
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (!from.Equals(to, StringComparison.OrdinalIgnoreCase)) { Forget(from); EditDrafts.Move(from, to); }

        void Forget(string path) => Change(folder, library => library._marks.Remove(Path.GetRelativePath(folder, path)));
    }

    /// <summary>Where a clip goes when it gets a new name. Null when nothing would change.</summary>
    public static string? Renamed(string path, string name)
    {
        name = ClipFiles.SafeName(name, 100, "clip");
        return name == Path.GetFileNameWithoutExtension(path) ? null : Free(Path.GetDirectoryName(path)!, name, path);
    }

    /// <summary>Where a clip goes in another folder. A name ClipThat gave it follows the new game.</summary>
    public static string MovedTo(string path, string target)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (ClipFiles.HasOwnName(path) is false) name = Path.GetFileName(target) + name[Path.GetFileName(Path.GetDirectoryName(path))!.Length..];
        return Free(target, name, path);
    }

    private static string Free(string folder, string name, string current)
    {
        var path = Path.Combine(folder, name + ".mp4");
        for (var i = 2; File.Exists(path) && !path.Equals(current, StringComparison.OrdinalIgnoreCase); i++) path = Path.Combine(folder, $"{name} ({i}).mp4");
        return path;
    }

    /// <summary>The folders of all games. Links to other places are left out.</summary>
    public static IEnumerable<DirectoryInfo> Games(string folder) =>
        new DirectoryInfo(folder).EnumerateDirectories().Where(d => (d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0);
}

/// <param name="Used">Everything in the clip folder that ClipThat made, in bytes.</param>
/// <param name="Remove">Full sessions to delete, oldest first.</param>
public sealed record StoragePlan(long Used, List<FileInfo> Remove, long Limit)
{
    public const int Smallest = 5;
    public long Removed => Remove.Sum(f => f.Length);
    public bool Over => Used - Removed > Limit;

    /// <summary>
    /// Works out what the storage limit removes. Only full sessions, and never a favorite, one with an unfinished edit, or the newest one,
    /// which may have been recorded a moment ago.
    /// </summary>
    public static StoragePlan For(string folder, int gigabytes)
    {
        var limit = (long)gigabytes << 30;
        var library = ClipLibrary.Open(folder);
        var files = ClipLibrary.Games(folder).SelectMany(g => g.EnumerateFiles()).Where(f => f.Extension.ToLowerInvariant() is ".mp4" or ".recording").ToList();
        var used = files.Sum(f => f.Length);
        var sessions = files.Where(f => f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) && library.IsSession(f))
            .OrderBy(f => f.CreationTimeUtc < f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc).ToList();
        var remove = new List<FileInfo>();
        var left = used;
        foreach (var session in sessions.SkipLast(1).Where(s => !library.IsFavorite(s) && !EditDrafts.Exists(s.FullName)))
        {
            if (left <= limit) break;
            remove.Add(session);
            left -= session.Length;
        }
        return new(used, remove, limit);
    }

    /// <summary>Reads "100", "100 GB", "1.5 TB" or "off". The result is in GB, with 0 for no limit.</summary>
    public static bool TryParse(string? text, out int gigabytes)
    {
        gigabytes = 0;
        text = (text ?? "").Trim().ToLowerInvariant();
        if (text is "off" or "none" or "no limit" or "0") return true;
        var unit = text.EndsWith("tb") ? 1024 : 1;
        if (text.EndsWith("tb") || text.EndsWith("gb")) text = text[..^2];
        if (!double.TryParse(text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0) return false;
        gigabytes = (int)Math.Clamp(Math.Round(value * unit), Smallest, 1_000_000);
        return true;
    }

    public static string Name(int gigabytes) => gigabytes == 0 ? "Off" : gigabytes % 1024 == 0 ? $"{gigabytes / 1024} TB" : $"{gigabytes} GB";

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.0} TB",
        >= 10L << 30 => $"{bytes / (1L << 30)} GB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        _ => $"{(bytes + (1L << 20) - 1) / (1L << 20)} MB", // a small clip is never "0 MB"
    };
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<ClipMark>))]
internal sealed partial class LibraryJson : JsonSerializerContext;
