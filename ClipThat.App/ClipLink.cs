using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using ClipThat.Core;
using ClipThat.Engine.Editing;

namespace ClipThat.App;

/// <summary>Puts a clip on Litterbox, a free host that deletes files after a while, and gives a link that plays inside Discord. Nothing is sent before the user asks for a link.</summary>
internal static class ClipLink
{
    /// <summary>A message that can be shown as it is.</summary>
    public sealed class Problem(string message) : Exception(message);

    private static readonly string Host = Environment.GetEnvironmentVariable("CLIPTHAT_LINK_HOST") is { Length: > 0 } custom ? custom : "https://litterbox.catbox.moe/resources/internals/api.php"; // tests use their own
    private static readonly string LinksFile = Path.Combine(AppPaths.DataFolder, "shared.txt"), Work = Path.Combine(AppPaths.DataFolder, "links");
    private static readonly Lazy<HttpClient> Web = new(() =>
    {
        var web = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        web.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        return web;
    });

    public sealed record Link(string Address, DateTime Ends)
    {
        public string Left => (Ends - DateTime.UtcNow) is var left && left.TotalHours >= 48 ? $"{Math.Round(left.TotalDays)} days left" : left.TotalHours >= 2 ? $"{Math.Round(left.TotalHours)} hours left"
            : left.TotalMinutes >= 2 ? $"{Math.Round(left.TotalMinutes)} minutes left" : "1 minute left";
    }

    /// <summary>The user is told once what making a link means.</summary>
    public static bool Agreed => File.Exists(LinksFile);

    // A clip is known by its contents, so its link survives a new name or folder, but not an edit.
    private static string KeyOf(string clip) => new FileInfo(clip) is var file ? string.Create(CultureInfo.InvariantCulture, $"{file.Length}\t{file.LastWriteTimeUtc.Ticks}\t") : "";

    /// <summary>A clip's link, if it has one that still works.</summary>
    public static Link? Find(string clip)
    {
        try
        {
            if (!File.Exists(LinksFile)) return null;
            var key = KeyOf(clip);
            return File.ReadLines(LinksFile).Where(l => l.StartsWith(key, StringComparison.Ordinal)).Select(Read).LastOrDefault(l => l is not null && l.Ends > DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static Link? Read(string line) => line.Split('\t') is [_, _, var ends, var address] && long.TryParse(ends, out var ticks) ? new Link(address, new DateTime(ticks, DateTimeKind.Utc)) : null;

    /// <summary>Drops a link, and any that have expired.</summary>
    public static void Forget(string? address = null)
    {
        try { if (File.Exists(LinksFile)) File.WriteAllLines(LinksFile, File.ReadAllLines(LinksFile).Where(l => Read(l) is { } link && link.Address != address && link.Ends > DateTime.UtcNow)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="adapter">The graphics card to use if the clip has to be made smaller.</param>
    public static async Task<string> Create(string clip, int hours, long adapter, IProgress<(string Step, double Done)> progress, CancellationToken cancel)
    {
        var key = KeyOf(clip);
        var copy = Path.Combine(Work, $"{Guid.NewGuid():N}.mp4");
        try
        {
            await Worker.Run(() => Prepare(clip, copy, adapter, progress, cancel));
            cancel.ThrowIfCancellationRequested();
            var ends = DateTime.UtcNow.AddHours(hours); // counted from before the upload, so a link is never offered too long
            var link = await Upload(copy, hours, progress, cancel);
            Forget();
            Directory.CreateDirectory(AppPaths.DataFolder);
            await File.AppendAllTextAsync(LinksFile, $"{key}{ends.Ticks}\t{link}\n", CancellationToken.None);
            return link;
        }
        catch (HttpRequestException) { throw new Problem("Litterbox can't be reached. Check your internet connection, or try again later."); }
        finally { Clean(); }
    }

    private static void Clean()
    {
        try { if (Directory.Exists(Work)) Directory.Delete(Work, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Prepare(string clip, string copy, long adapter, IProgress<(string, double)> progress, CancellationToken cancel)
    {
        Clean(); // anything left from a time the app was closed halfway
        Directory.CreateDirectory(Work);
        SmallCopy.Write(clip, copy, LinkSize.Limit, "a link", "so cut it in the editor first", adapter, progress, cancel);
    }

    private static async Task<string> Upload(string file, int hours, IProgress<(string, double)> progress, CancellationToken cancel)
    {
        progress.Report(("Uploading", 0));
        var size = new FileInfo(file).Length;
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in new[] { ("reqtype", "fileupload"), ("time", $"{hours}h"), ("fileNameLength", "16") }) // a long name can't be guessed
        {
            var field = new StringContent(value);
            field.Headers.ContentType = null;
            form.Add(field, $"\"{name}\"");
        }
        var content = new FileContent(file, sent => progress.Report(("Uploading", (double)sent / size)));
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        content.Headers.ContentDisposition = new("form-data") { Name = "\"fileToUpload\"", FileName = "\"clip.mp4\"" }; // the clip's own name stays private
        form.Add(content);

        using var request = new HttpRequestMessage(HttpMethod.Post, Host) { Content = form };
        using var answer = await Web.Value.SendAsync(request, cancel);
        var link = (await answer.Content.ReadAsStringAsync(cancel)).Trim();
        if (!answer.IsSuccessStatusCode || !Uri.TryCreate(link, UriKind.Absolute, out var address) || !link.EndsWith(".mp4", StringComparison.Ordinal) || link.Any(char.IsWhiteSpace)
            || address.Host != new Uri(Host).Host && !address.Host.EndsWith(".catbox.moe", StringComparison.Ordinal)) // Litterbox is part of Catbox
            throw new Problem(answer.StatusCode == HttpStatusCode.PreconditionFailed ? "Litterbox didn't accept the clip. It often refuses uploads through a VPN." : "Litterbox didn't accept the clip. Try again later.");
        if (await SizeOnline(link, cancel) is { } online && online != size) throw new Problem("Litterbox didn't keep the whole clip. Try again later.");
        return link;
    }

    /// <summary>True only when the host says the clip isn't there.</summary>
    public static async Task<bool> IsGone(string link) => await SizeOnline(link, default) == 0;

    /// <summary>How big the clip is on the host. Returns 0 when it isn't there and null when that can't be found out.</summary>
    private static async Task<long?> SizeOnline(string link, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, link);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var answer = await Web.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return 0;
            return answer.StatusCode == HttpStatusCode.PartialContent ? answer.Content.Headers.ContentRange?.Length : answer.StatusCode == HttpStatusCode.OK ? answer.Content.Headers.ContentLength : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested) { return null; }
    }

    private sealed class FileContent(string file, Action<long> sent) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = new FileInfo(file).Length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancel)
        {
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true);
            var buffer = new byte[128 * 1024];
            for (long total = 0; await input.ReadAsync(buffer, cancel) is var count && count > 0;)
            {
                await stream.WriteAsync(buffer.AsMemory(0, count), cancel);
                sent(total += count);
            }
        }
    }
}

internal static class Worker
{
    /// <summary>Runs long work on a thread of its own, which video needs.</summary>
    public static Task Run(Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => { try { work(); done.SetResult(); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true }.Start();
        return done.Task;
    }
}
