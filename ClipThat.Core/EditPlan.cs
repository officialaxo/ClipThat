using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipThat.Core;

public enum TransitionKind { None, Fade, Slide, Black, White }
public enum EditItemKind { Text, Image, Hide, Sound }
public enum TextLook { Outline, Box, Plain }

/// <summary>A part of the clip that is kept. Times are in the original clip, in 100 nanosecond units.</summary>
public sealed record EditPiece
{
    public int Id { get; init; }
    public long Start { get; init; }
    public long End { get; init; }
    public double Speed { get; init; } = 1;
    public double Volume { get; init; } = 1;
    public double Zoom { get; init; } = 1;
    public double X { get; init; } = 0.5; // the middle of the visible part, 0 to 1
    public double Y { get; init; } = 0.5;
    public TransitionKind Transition { get; init; } // from the piece before it
    public long TransitionTime { get; init; } = EditPlan.Second * 6 / 10;

    [JsonIgnore] public long Length => (long)((End - Start) / Speed);
}

/// <summary>
/// Something placed on the clip. Its times are in the original clip too, so it stays with the moment it was put on when parts
/// before it are cut or slowed down. Positions and sizes are fractions of the finished picture.
/// </summary>
public sealed record EditItem
{
    public int Id { get; init; }
    public EditItemKind Kind { get; init; }
    public long Start { get; init; }
    public long End { get; init; }
    public double X { get; init; } = 0.5;
    public double Y { get; init; } = 0.5;
    public double Width { get; init; } = 0.3;   // image and hide box
    public double Height { get; init; } = 0.1;  // hide box, and the letter height of text
    public string Text { get; init; } = "";
    public string Font { get; init; } = "Segoe UI";
    public string Color { get; init; } = "#FFFFFF";
    public TextLook Look { get; init; }
    public string Path { get; init; } = "";
    public double Volume { get; init; } = 1;
    public long Skip { get; init; } // how much of the start of a sound file is left out
    public long Duration { get; init; } // how long a sound plays, whatever the speed of the clip under it
}

/// <summary>Everything done to a clip. Never changed in place, so undo only has to keep earlier plans.</summary>
public sealed record EditPlan
{
    public const long Second = 10_000_000, Shortest = Second / 10;

    public List<EditPiece> Pieces { get; init; } = [];
    public List<EditItem> Items { get; init; } = [];
    public TransitionKind Ending { get; init; }
    public long EndingTime { get; init; } = Second;
    public bool Vertical { get; init; }
    public Dictionary<string, double> Volumes { get; init; } = []; // by sound track name

    public static EditPlan For(long length) => new() { Pieces = [new EditPiece { Id = 1, End = length }] };

    [JsonIgnore] public int NextId => Pieces.Select(p => p.Id).Concat(Items.Select(i => i.Id)).Append(0).Max() + 1;

    public EditPlan With(EditPiece piece) => this with { Pieces = Pieces.Select(p => p.Id == piece.Id ? piece : p).ToList() };
    public EditPlan With(EditItem item) => this with { Items = Items.Any(i => i.Id == item.Id) ? Items.Select(i => i.Id == item.Id ? item : i).ToList() : [.. Items, item] };

    /// <summary>Cuts in two at a moment of the original clip. Returns null when that is too close to an edge.</summary>
    public EditPlan? Split(long at)
    {
        var index = Pieces.FindIndex(p => at - p.Start >= Shortest * p.Speed && p.End - at >= Shortest * p.Speed);
        if (index < 0) return null;
        var pieces = Pieces.ToList();
        pieces.Insert(index + 1, pieces[index] with { Id = NextId, Start = at, Transition = TransitionKind.None });
        pieces[index] = pieces[index] with { End = at };
        return this with { Pieces = pieces };
    }

    public EditPlan? RemovePiece(int id)
    {
        if (Pieces.Count < 2) return null;
        var pieces = Pieces.Where(p => p.Id != id).ToList();
        // Only a fade in from a plain color makes sense where nothing comes before.
        if (pieces[0].Transition is TransitionKind.Fade or TransitionKind.Slide) pieces[0] = pieces[0] with { Transition = TransitionKind.None };
        return this with { Pieces = pieces };
    }

    /// <summary>Only what lies between two moments of the original clip, with every edit made there. Returns null when nothing is left.</summary>
    public EditPlan? Cut(long from, long to)
    {
        var pieces = Pieces.Where(p => Math.Min(p.End, to) - Math.Max(p.Start, from) >= Shortest * p.Speed)
            .Select(p => p with { Start = Math.Max(p.Start, from), End = Math.Min(p.End, to) }).ToList();
        if (pieces.Count == 0) return null;
        var began = Pieces.First(p => p.Id == pieces[0].Id).Start == pieces[0].Start;
        if (!began || pieces[0].Transition is TransitionKind.Fade or TransitionKind.Slide) pieces[0] = pieces[0] with { Transition = TransitionKind.None };

        var timeline = new EditTimeline(this);
        var items = new List<EditItem>();
        foreach (var item in Items.Where(i => i.Start < to))
        {
            if (item.Kind != EditItemKind.Sound)
            {
                if (item.End > from) items.Add(item with { Start = Math.Max(item.Start, from), End = Math.Min(item.End, to) });
                continue;
            }
            // A sound that is already playing carries on from where it is.
            var played = item.Start >= from ? 0 : timeline.ToOutput(from) - timeline.ToOutput(item.Start);
            if (played < item.Duration) items.Add(item with { Start = Math.Max(item.Start, from), Skip = item.Skip + played, Duration = item.Duration - played });
        }
        return this with { Pieces = pieces, Items = items, Ending = pieces[^1].End == Pieces[^1].End ? Ending : TransitionKind.None };
    }

    /// <summary>The size of the finished video. Vertical clips are made as tall as the original is wide.</summary>
    public (int Width, int Height) Size(int width, int height)
    {
        if (!Vertical) return (width, height);
        var tall = Math.Min(1920, (int)Math.Round(height * 16 / 9.0 / 16) * 16);
        return (tall * 9 / 16 / 2 * 2, tall);
    }

    /// <summary>The part of the original picture a piece shows, in fractions.</summary>
    public (double Left, double Top, double Width, double Height) Visible(EditPiece piece, int width, int height)
    {
        var (outWidth, outHeight) = Size(width, height);
        double shape = (double)outWidth / outHeight * height / width;
        double w = Math.Min(1, shape) / piece.Zoom, h = Math.Min(1, 1 / shape) / piece.Zoom;
        return (Math.Clamp(piece.X - w / 2, 0, 1 - w), Math.Clamp(piece.Y - h / 2, 0, 1 - h), w, h);
    }

    public string ToJson() => JsonSerializer.Serialize(this, EditJson.Default.EditPlan);
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(EditPlan))]
[JsonSerializable(typeof(EditDraft))]
internal sealed partial class EditJson : JsonSerializerContext;

/// <summary>Where each piece lands in the finished video. Fades and slides overlap two pieces, so cut-out parts never show.</summary>
public sealed class EditTimeline
{
    /// <param name="In">How long it takes to appear.</param>
    /// <param name="Out">How long it takes to go to a plain color at its end.</param>
    public sealed record Part(EditPiece Piece, long Start, long End, long In, long Out, TransitionKind OutKind)
    {
        public long ToSource(long time) => Math.Clamp(Piece.Start + (long)((time - Start) * Piece.Speed), Piece.Start, Piece.End);
        public bool Overlaps => Piece.Transition is TransitionKind.Fade or TransitionKind.Slide;
    }

    public IReadOnlyList<Part> Parts { get; }
    public long Length { get; }

    public EditTimeline(EditPlan plan)
    {
        var parts = new List<Part>();
        long at = 0;
        for (var i = 0; i < plan.Pieces.Count; i++)
        {
            var piece = plan.Pieces[i];
            long length = piece.Length, before = i == 0 ? long.MaxValue : parts[^1].End - parts[^1].Start;
            var time = piece.Transition == TransitionKind.None ? 0 : Math.Min(piece.TransitionTime, Math.Min(before, length) / 2);
            var overlaps = i > 0 && piece.Transition is TransitionKind.Fade or TransitionKind.Slide;
            if (i == 0 && piece.Transition is TransitionKind.Fade or TransitionKind.Slide) time = 0;
            if (overlaps) at -= time;
            else if (i > 0 && time > 0)
            {
                time /= 2;
                parts[^1] = parts[^1] with { Out = time, OutKind = piece.Transition };
            }
            parts.Add(new Part(piece, at, at + length, time, 0, TransitionKind.None));
            at += length;
        }
        if (plan.Ending is TransitionKind.Black or TransitionKind.White)
            parts[^1] = parts[^1] with { Out = Math.Min(plan.EndingTime, (parts[^1].End - parts[^1].Start) / 2), OutKind = plan.Ending };
        Parts = parts;
        Length = at;
    }

    public int IndexAt(long time)
    {
        for (var i = Parts.Count - 1; i > 0; i--) if (time >= Parts[i].Start) return i;
        return 0;
    }

    public long ToSource(long time) => Parts[IndexAt(time)].ToSource(time);

    /// <summary>Moments that were cut out land where the next kept part begins.</summary>
    public long ToOutput(long source)
    {
        foreach (var part in Parts)
            if (source <= part.Piece.End) return part.Start + (long)(Math.Max(0, source - part.Piece.Start) / part.Piece.Speed);
        return Length;
    }

    /// <summary>When an item is on screen. The end is not included.</summary>
    public (long Start, long End) Span(EditItem item)
    {
        var start = ToOutput(item.Start);
        return (start, item.Kind == EditItemKind.Sound ? Math.Min(Length, start + item.Duration) : ToOutput(item.End));
    }
}

public sealed record EditDraft(string Clip, long Size, EditPlan Plan);

/// <summary>Unfinished edits, kept apart from the clips until they are saved.</summary>
public static class EditDrafts
{
    private static string Folder => Path.Combine(AppPaths.DataFolder, "drafts");
    private static string FileFor(string clip) => Path.Combine(Folder,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(clip).ToLowerInvariant())))[..24] + ".json");

    public static EditPlan? Load(string clip, long length)
    {
        try
        {
            var draft = JsonSerializer.Deserialize(File.ReadAllBytes(FileFor(clip)), EditJson.Default.EditDraft);
            if (draft?.Plan is not { Pieces.Count: > 0 } plan || draft.Size != new FileInfo(clip).Length) return null;
            return plan.Pieces.All(p => p.Start >= 0 && p.End <= length && p.End > p.Start && p.Speed is >= 0.1 and <= 10 && p.Zoom >= 1) ? plan : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Save(string clip, EditPlan plan)
    {
        Directory.CreateDirectory(Folder);
        var file = FileFor(clip);
        File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(new EditDraft(clip, new FileInfo(clip).Length, plan), EditJson.Default.EditDraft));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    public static bool Exists(string clip) => File.Exists(FileFor(clip));

    public static void Move(string from, string to)
    {
        try { if (Exists(from)) File.Move(FileFor(from), FileFor(to), overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void Delete(string clip)
    {
        try { if (Directory.Exists(Folder)) File.Delete(FileFor(clip)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
