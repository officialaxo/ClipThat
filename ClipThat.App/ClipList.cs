using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>One clip on the Clips page. Saving is set while the clip is being made, and the path is then empty until it is finished.</summary>
public sealed class ClipRow(string path, string game, DateTime saved, long size, string length, bool session, bool favorite, SavingClip? saving = null) : INotifyPropertyChanged
{
    private bool _selected, _renaming;

    public string Path { get; } = path;
    public string Game { get; } = game;
    public DateTime Saved { get; } = saved;
    public long Size { get; } = size;
    public string Length { get; } = length;
    public bool Session { get; } = session;
    public bool Favorite { get; } = favorite;
    public SavingClip? Saving { get; } = saving;
    public bool Clipping => Saving is not null;

    /// <summary>Only a name the user gave it.</summary>
    public string? Name { get; } = path.Length > 0 && ClipFiles.HasOwnName(path) ? System.IO.Path.GetFileNameWithoutExtension(path) : null;
    public string When => Saved.Date == DateTime.Today ? $"Today, {Saved:t}" : Saved.Date == DateTime.Today.AddDays(-1) ? $"Yesterday, {Saved:t}" : $"{Saved:d MMM yyyy}, {Saved:t}";
    public string Caption => Session ? $"Full session, {When}" : When;
    public string Label => Clipping ? "Clipping" : $"Play {Name ?? "clip"} from {When}, {Length}";
    public string FavoriteLabel => Favorite ? "Remove from favorites" : "Add to favorites";

    public bool Selected { get => _selected; set { _selected = value; Tell(nameof(Selected)); } }
    public bool Renaming { get => _renaming; set { _renaming = value; Tell(nameof(Renaming)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Tell(string name) => PropertyChanged?.Invoke(this, new(name));

    public bool LooksLike(ClipRow other) => (Path, Game, Saved, Size, Length, Session, Favorite, Saving, Caption) ==
        (other.Path, other.Game, other.Saved, other.Size, other.Length, other.Session, other.Favorite, other.Saving, other.Caption);

    public bool Matches(string[] words) => words.All(w =>
        Game.Contains(w, StringComparison.CurrentCultureIgnoreCase) || Name?.Contains(w, StringComparison.CurrentCultureIgnoreCase) == true || Caption.Contains(w, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>A game's name above its clips.</summary>
public sealed record GameLine(string Name, string Info);

/// <summary>One line of clips. The page only builds the lines that are in view, which keeps thousands of clips quick.</summary>
public sealed class ClipLine(ClipRow[] clips)
{
    public ClipRow[] Clips { get; } = clips;
    public override bool Equals(object? other) => other is ClipLine line && line.Clips.SequenceEqual(Clips);
    public override int GetHashCode() => Clips.Length;
}

internal static class ClipList
{
    private static readonly string CacheFile = System.IO.Path.Combine(AppPaths.DataFolder, "lengths.txt");
    private static ConcurrentDictionary<string, (long Size, long Changed, int Length)>? _lengths; // milliseconds, or -1 for a file that isn't a finished clip

    /// <summary>Newest first. Lengths are remembered, so only new clips have to be opened.</summary>
    public static List<ClipRow> Read(string folder)
    {
        try
        {
            ClipLibrary? library = null;
            try { library = ClipLibrary.Open(folder); }
            catch (IOException) { }
            var lengths = _lengths ??= Load();
            var files = ClipLibrary.Games(folder).SelectMany(g => g.EnumerateFiles("*.mp4")).ToList();
            var fresh = files.Where(f => !lengths.TryGetValue(f.FullName, out var known) || known.Size != f.Length || known.Changed != f.LastWriteTimeUtc.Ticks).ToList();
            Parallel.ForEach(fresh, new ParallelOptions { MaxDegreeOfParallelism = 4 }, f =>
            {
                try { lengths[f.FullName] = (f.Length, f.LastWriteTimeUtc.Ticks, Mp4.ReadDuration(f.FullName) is { } time ? (int)Math.Min(time.TotalMilliseconds, int.MaxValue) : -1); }
                catch (IOException) { } // gone since the folder was read
            });
            if (fresh.Count > 0) Save(lengths, folder, files);
            return files.Where(f => lengths.TryGetValue(f.FullName, out var known) && known.Length >= 0)
                .OrderByDescending(f => f.CreationTimeUtc)
                .Select(f => new ClipRow(f.FullName, f.Directory!.Name, f.CreationTime, f.Length, Length(TimeSpan.FromMilliseconds(lengths[f.FullName].Length)),
                    library?.IsSession(f) ?? ClipFiles.IsSession(f.FullName), library?.IsFavorite(f) == true))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string Length(TimeSpan time) => time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time.Minutes}:{time.Seconds:00}";

    private static ConcurrentDictionary<string, (long, long, int)> Load()
    {
        var lengths = new ConcurrentDictionary<string, (long, long, int)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(CacheFile))
                foreach (var line in File.ReadLines(CacheFile))
                    if (line.Split('\t') is [var size, var changed, var length, var path] && long.TryParse(size, out var s) && long.TryParse(changed, out var c) && int.TryParse(length, out var l))
                        lengths[path] = (s, c, l);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return lengths;
    }

    private static void Save(ConcurrentDictionary<string, (long Size, long Changed, int Length)> lengths, string folder, List<FileInfo> files)
    {
        var here = files.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in lengths.Keys) if (!here.Contains(path) && PathRules.IsInside(path, folder)) lengths.TryRemove(path, out _);
        var text = new StringBuilder();
        foreach (var (path, (size, changed, length)) in lengths) text.Append(CultureInfo.InvariantCulture, $"{size}\t{changed}\t{length}\t{path}\n");
        try
        {
            Directory.CreateDirectory(AppPaths.DataFolder);
            File.WriteAllText(CacheFile + ".tmp", text.ToString());
            File.Move(CacheFile + ".tmp", CacheFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it is only read again next time
    }
}
