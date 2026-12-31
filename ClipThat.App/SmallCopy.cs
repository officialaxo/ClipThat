using System.IO;
using ClipThat.Core;
using ClipThat.Engine.Editing;

namespace ClipThat.App;

/// <summary>Makes a copy of a clip that is small enough to share. The clip itself is never touched.</summary>
internal static class SmallCopy
{
    private static readonly string Folder = Path.Combine(AppPaths.DataFolder, "copies");

    /// <summary>A copy that Discord takes from anyone. It stays until the next one is made, because Discord reads it after the paste.</summary>
    public static async Task<string> ForDiscord(string clip, long adapter, IProgress<(string Step, double Done)> progress, CancellationToken cancel)
    {
        Clean(TimeSpan.Zero);
        var folder = Path.Combine(Folder, Guid.NewGuid().ToString("N")); // of its own, so the copy can keep the clip's name
        var copy = Path.Combine(folder, Path.GetFileName(clip));
        Directory.CreateDirectory(folder);
        try { await Worker.Run(() => Write(clip, copy, LinkSize.Discord, "Discord's 20 MB", "so create a link instead, or cut it in the editor", adapter, progress, cancel)); }
        catch { Remove(folder); throw; }
        return copy;
    }

    /// <summary>Deletes copies that are no longer needed. One that is still being read stays until the next time.</summary>
    public static void Clean(TimeSpan age)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var folder in Directory.GetDirectories(Folder)) if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) >= age) Remove(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Remove(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="target">What the copy is for, and what to do when the clip is too long for it.</param>
    public static void Write(string clip, string copy, long limit, string target, string otherwise, long adapter, IProgress<(string, double)> progress, CancellationToken cancel)
    {
        var size = LinkCopy.Write(clip, copy, limit);
        if (size > 0 && size <= limit) return;

        var longest = LinkSize.Longest(limit);
        var tooLong = $"This clip is too long for {target}. The most is about {(int)longest.TotalMinutes} minutes, {otherwise}.";
        if (Mp4.ReadDuration(clip) is { } length && length > longest) throw new ClipLink.Problem(tooLong);
        MediaSource.PrepareThread();
        var details = ClipDetails.Read(clip);
        var goal = LinkSize.For(details.Width, details.Height, details.Fps, TimeSpan.FromTicks(details.Length), limit) ?? throw new ClipLink.Problem(tooLong);
        var steps = new Relay(p => progress.Report(("Making it smaller", p)));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var smaller = Path.Combine(Path.GetDirectoryName(copy)!, $"{Guid.NewGuid():N}.mp4");
            try
            {
                EditExport.Save(clip, details, EditPlan.For(details.Length), [], smaller, adapter, steps, cancel, goal);
                size = LinkCopy.Write(smaller, copy, limit);
            }
            finally { File.Delete(smaller); }
            if (size > 0 && size <= limit) return;
            goal = goal with { Bitrate = (int)(goal.Bitrate * 0.9 * limit / Math.Max(size, limit)) };
        }
        throw new ClipLink.Problem($"This clip couldn't be made small enough for {target}.");
    }

    /// <summary>Reports on the thread that does the work, in order.</summary>
    private sealed class Relay(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }
}
