using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClipThat.Core;

// Measures what recording costs a game, by switching between ways of recording every few seconds while the scene stays the same.
//   FpsCheck run <process> <rounds> <blocks file> [quiet]   talks to a running test engine (CLIPTHAT_DATA) and writes when each block was
//   FpsCheck report <PresentMon csv> <blocks file> ...      compares the frame times of those blocks
// PresentMon runs next to it with --qpc_time, for the whole time.
const double Block = 10, Settle = 3.5;
if (args[0] == "report") { foreach (var blocks in args.Skip(2)) Report(args[1], blocks); return; }

var usual = new RecordingSettings { Resolution = ClipResolution.P1080, Fps = 60, Quality = ClipQuality.High, Seconds = 30, Key = 0x87 };
(string Name, RecordingSettings? Settings)[] ways =
[
    ("off", null),
    ("normal", usual),
    ("full", usual with { Mode = RecordingMode.FullSession, Resolution = ClipResolution.Game, Voice = true }),
    ("light", usual with { Resolution = ClipResolution.P720, Fps = 30, Quality = ClipQuality.Low }),
];
// For experiments: a list like "normal:101,light:104" where the number is sent as the game volume, which an experimental engine reads as a switch.
if (Environment.GetEnvironmentVariable("FPS_WAYS") is { Length: > 0 } custom)
    ways = [ways[0], .. custom.Split(',').Select(c => c.Split(':')).Select(c => (c[0] + c[1], ways.First(w => w.Name == c[0]).Settings! with { GameVolume = int.Parse(c[1]) }))];
var (name, rounds, output) = (args[1], int.Parse(args[2]), args[3]);
using var pipe = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
pipe.Connect(10000);
var writer = new StreamWriter(pipe) { AutoFlush = true };
EngineState? state = null;
var reader = new StreamReader(pipe);
_ = Task.Run(async () => { while (await reader.ReadLineAsync() is { } line) state = JsonSerializer.Deserialize(line, WireJson.Default.EngineMessage)?.State ?? state; });
void Send(EngineCommand command) => writer.WriteLine(JsonSerializer.Serialize(command, WireJson.Default.EngineCommand));

Process? game = null;
var sinceStart = Stopwatch.StartNew();
bool InFront() { _ = GetWindowThreadProcessId(GetForegroundWindow(), out var id); return game is not null && id == game.Id; }
// Minecraft adds " - Singleplayer" or the like to its title once a world is open. If a mod changes the title, it starts after 5 minutes.
bool Java() => game?.ProcessName is "java" or "javaw";
bool InWorld() { if (!Java()) return true; game!.Refresh(); return game.MainWindowTitle.Contains(" - ") || sinceStart.Elapsed.TotalMinutes > 5; }
var waiting = Stopwatch.StartNew();
var front = Stopwatch.StartNew();
while (front.Elapsed.TotalSeconds < (Java() ? 25 : 6) || state?.Current is null)
{
    if (waiting.Elapsed.TotalMinutes > 20) { Console.WriteLine("the game never came to the front"); return; }
    // Several names may be given, for whichever game is opened next.
    game = game is { HasExited: false } ? game : name.Split(',').SelectMany(Process.GetProcessesByName).FirstOrDefault(p => p.MainWindowHandle != 0);
    if (!InFront() || !InWorld()) front.Restart();
    Thread.Sleep(100);
}
var key = state.Current.Key;
var engine = Process.GetProcessesByName("ClipThat.Engine").Where(p => p.MainModule?.FileName == Environment.GetEnvironmentVariable("CLIPTHAT_ENGINE")).ToArray();
void Tell(string words) { if (!args.Contains("quiet")) ClipThat.Engine.ClippedBox.Show(game!.MainWindowHandle, words); }
void TellLong(string words, string more) { if (!args.Contains("quiet")) ClipThat.Engine.ClippedBox.Warn(game!.MainWindowHandle, words, more); }
TellLong("Measuring", "About 4 minutes. Please stand still");
Thread.Sleep(7500); // the box is gone before anything is measured
using var file = new StreamWriter(output) { AutoFlush = true };
file.WriteLine($"{game!.ProcessName},{game.Id},{state.Current.Name}");
for (int round = 0, lost = 0; round < rounds && !game.HasExited; round++)
    for (var i = 0; i < ways.Length && !game.HasExited; i++)
    {
        var way = ways[((round % 2 == 0 ? i : ways.Length - 1 - i) + round) % ways.Length]; // every order comes up, so a slow drift evens out
        if (way.Settings is not null) Send(new(CommandKind.SetRecording, Recording: way.Settings));
        Send(new(CommandKind.SetGameEnabled, key, way.Settings is not null));
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < Settle) Thread.Sleep(20);
        TimeSpan Used() => engine.Aggregate(TimeSpan.Zero, (sum, p) => { p.Refresh(); return sum + p.TotalProcessorTime; });
        var (from, used, away) = (Stopwatch.GetTimestamp(), Used(), false);
        while (clock.Elapsed.TotalSeconds < Block && !game.HasExited) { away |= !InFront(); Thread.Sleep(50); }
        if (away)
        {
            if (++lost < 20) i--; 
            for (var i2 = 0; !InFront() && !game.HasExited; i2++) { if (i2 % 30 == 0) Tell("Paused. Go back to the game"); Thread.Sleep(100); }
            continue;
        }
        var to = Stopwatch.GetTimestamp();
        file.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{way.Name},{round},{from},{to},{(Used() - used).TotalSeconds / ((to - from) / (double)Stopwatch.Frequency) * 100:0.00}"));
    }
Send(new(CommandKind.SetGameEnabled, key, true));
TellLong("Done", "Thank you. You can move again");
Thread.Sleep(7500);

static void Report(string csv, string blocksFile)
{
    var blocks = File.ReadAllLines(blocksFile);
    var id = blocks[0].Split(',')[1];
    string[]? head = null;
    var frames = new List<(long Time, double Frame, double Gpu, string Mode, string Chain)>();
    foreach (var line in File.ReadLines(csv))
    {
        var part = line.Split(',');
        if (head is null) { head = part; continue; }
        if (part.Length < head.Length || part[Array.IndexOf(head, "ProcessID")] != id) continue;
        double Number(string column) => Array.IndexOf(head, column) is >= 0 and var at && double.TryParse(part[at], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN;
        frames.Add(((long)Number("TimeInQPC"), Number("MsBetweenPresents"), Number("MsGPUBusy"), part[Array.IndexOf(head, "PresentMode")], part[Array.IndexOf(head, "SwapChainAddress")]));
    }
    Console.WriteLine($"== {blocks[0]}, {frames.Count} frames, {string.Join(" / ", frames.GroupBy(f => f.Mode).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"))}");
    if (frames.Count == 0) { Console.WriteLine(string.Join(",", head ?? [])); return; }
    var chain = frames.GroupBy(f => f.Chain).MaxBy(g => g.Count())!.Key;
    frames = [.. frames.Where(f => f.Chain == chain).OrderBy(f => f.Time)];
    var measured = blocks.Skip(1).Select(b => b.Split(',')).Select(b =>
    {
        var (from, to) = (long.Parse(b[2]), long.Parse(b[3]));
        var inside = frames.Where(f => f.Time >= from && f.Time < to && f.Frame > 0).ToList();
        var times = inside.Select(f => f.Frame).Order().ToList();
        var slow = times.TakeLast(Math.Max(1, times.Count / 100)).DefaultIfEmpty(double.NaN).Average();
        return (Way: b[0], Round: b[1], Fps: 1000 / times.DefaultIfEmpty(double.NaN).Average(), Low: 1000 / slow, Gpu: inside.Select(f => f.Gpu).DefaultIfEmpty(double.NaN).Average(), Cpu: double.Parse(b[4], CultureInfo.InvariantCulture));
    }).ToList();
    var off = measured.Where(m => m.Way == "off").ToDictionary(m => m.Round);
    foreach (var way in measured.GroupBy(m => m.Way).OrderBy(g => g.Key == "off" ? "" : g.Key))
    {
        // Compared within each round, so the scene getting heavier over time doesn't count as a cost.
        var loss = way.Where(m => off.ContainsKey(m.Round)).Select(m => (1 - m.Fps / off[m.Round].Fps) * 100).ToList();
        var lows = way.Where(m => off.ContainsKey(m.Round)).Select(m => (1 - m.Low / off[m.Round].Low) * 100).ToList();
        var mean = loss.Average();
        var error = loss.Count < 2 ? double.NaN : 2 * Math.Sqrt(loss.Sum(l => (l - mean) * (l - mean)) / (loss.Count - 1) / loss.Count);
        Console.WriteLine($"{way.Key,-10} {way.Average(m => m.Fps),7:0.0} FPS  loss {mean,5:0.0}% +-{error:0.0}   1% low {way.Average(m => m.Low),6:0.0}  loss {lows.Average(),5:0.0}%   GPU {way.Average(m => m.Gpu):0.00} ms/frame   engine {way.Average(m => m.Cpu),5:0.0}% of one core   ({way.Count()} blocks)");
    }
}

[DllImport("user32")] static extern nint GetForegroundWindow();
[DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int id);
