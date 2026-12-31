using System.Diagnostics;
using ClipThat.Engine.Recording;

// Counts how often "Clip that" is spotted in 48 kHz mono speech files. Names starting with "yes" contain the phrase.
// Usage: VoiceCheck folder boost,threshold ...
foreach (var pair in args.Skip(1))
{
    var parts = pair.Split(',').Take(2).Select(p => float.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    int found = 0, phrases = 0, wrong = 0;
    double seconds = 0, delay = 0;
    var missed = new List<string>();
    var clock = new Stopwatch();
    var random = new Random(1);
    using var spotter = new PhraseSpotter(parts[0], parts[1], pair.Split(',')[2]);
    foreach (var path in Directory.GetFiles(args[0], "*.wav").Order())
    {
        var bytes = File.ReadAllBytes(path);
        var start = bytes.AsSpan().IndexOf("data"u8) + 8;
        var speech = new float[(bytes.Length - start) / 2 + 48000]; // a second of quiet afterwards
        for (var i = 0; i < speech.Length; i++)
            speech[i] = (i < speech.Length - 48000 ? BitConverter.ToInt16(bytes, start + i * 2) / 32768f * 0.3f : 0) + (random.NextSingle() - 0.5f) * 0.004f;
        int hits = 0, end = speech.Length - 48000;
        while (end > 0 && Math.Abs(speech[end - 1]) < 0.02f) end--;
        clock.Start();
        for (var i = 0; i < speech.Length; i += 4800)
            if (spotter.Heard(speech[i..Math.Min(i + 4800, speech.Length)])) { hits++; if (path.Contains("yes")) delay = Math.Max(delay, (i + 4800 - end) / 48000.0); }
        clock.Stop();
        seconds += speech.Length / 48000.0;
        if (!Path.GetFileName(path).StartsWith("yes")) { wrong += hits; if (hits > 0) missed.Add($"WRONG {Path.GetFileNameWithoutExtension(path)} x{hits}"); continue; }
        phrases++;
        if (hits > 0) found++; else missed.Add(Path.GetFileNameWithoutExtension(path));
    }
    Console.WriteLine($"{pair.Split(',')[2]} boost {parts[0]} threshold {parts[1]}: found {found} of {phrases}, wrong {wrong}, latest {delay:0.00}s after speech, {100 * clock.Elapsed.TotalSeconds / seconds:0.0}% of one core, {Process.GetCurrentProcess().PrivateMemorySize64 / 1048576} MB | {string.Join(", ", missed)}");
}
