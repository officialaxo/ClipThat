// Draws the animated themes without the window.
// ThemeCheck <folder> [scene ...]         large pictures, and how long each takes to prepare and draw
// ThemeCheck <folder> small [scene ...]   the small pictures for assets\themes
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ClipThat.Engine.Editing;
using ClipThat.Engine.Scenes;

string[] all = ["sunset", "lagoon", "berry", "ocean", "space", "blackhole", "rain", "aurora", "synthwave", "glass"];
if (args[0] == "find") { Console.WriteLine($"{args[1]}: {ClipThat.Engine.Recording.SoundPrograms.Find(args[1], 0)}"); return; }
if (args.Contains("box")) { BoxPictures(args[0]); return; }
var small = args.Contains("small");
var scenes = args.Skip(1).Where(all.Contains).ToArray();
Directory.CreateDirectory(args[0]);
using var form = new Form();
using var surface = new PreviewSurface(form.Handle);
foreach (var scene in scenes.Length == 0 ? all : scenes)
{
    var clock = Stopwatch.StartNew();
    using var renderer = new SceneRenderer(surface.AdapterId, scene);
    var prepared = clock.ElapsedMilliseconds;
    var (width, height) = small ? (672, 420) : (1280, 800);
    renderer.Resize(width, height);
    var values = new float[SceneRenderer.Values];
    void Set(int row, float a, float b, float c, float d) { values[row * 4] = a; values[row * 4 + 1] = b; values[row * 4 + 2] = c; values[row * 4 + 3] = d; }
    var unit = height / 660f;
    Set(1, 1.0f, 0.6f, 0, 0);
    if (!small) for (var i = 0; i < 6; i++) { float X(int n) => 0.4f + n * 0.12f; float Y(int n) => 0.66f + 0.05f * MathF.Sin(n); Set(2 + i, X(i), Y(i), X(i + 1), Y(i + 1)); Set(2 + SceneRenderer.Trail + i, 0.15f + (5 - i) * 0.095f, 0.45f, 0.095f, 0); }
    if (scene == "glass")
    {
        var row = 0;
        void Panel(float l, float t, float r, float b, float radius) { Set(2 + SceneRenderer.Trail * 2 + row, l * unit, t * unit, r * unit, b * unit); Set(2 + SceneRenderer.Trail * 2 + SceneRenderer.Panels + row, radius * unit, 0, height, 0); row++; }
        Panel(12, 46, 222, 648, 20);
        for (var i = 0; i < 5; i++) Panel(256, 130 + i * 78, 1010, 196 + i * 78, 12);
        values[7] = row;
    }
    Set(0, width, height, 41.3f, unit);
    renderer.Draw(values);
    var pixels = renderer.Read();
    clock.Restart();
    const int rounds = 120;
    for (var i = 0; i < rounds; i++) { values[2] += 0.016f; renderer.Draw(values); while (!renderer.Ready) Thread.Yield(); }
    Console.WriteLine($"{scene,-10} prepared in {prepared} ms, {clock.Elapsed.TotalMilliseconds / rounds:0.00} ms a picture at {width}x{height}");

    using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
    for (var y = 0; y < height; y++) Marshal.Copy(pixels, y * width * 4, data.Scan0 + y * data.Stride, width * 4);
    bitmap.UnlockBits(data);
    if (!small) { bitmap.Save(Path.Combine(args[0], scene + ".png")); continue; }
    using var little = new Bitmap(224, 140);
    using (var g = Graphics.FromImage(little)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(bitmap, new Rectangle(0, 0, 224, 140)); }
    using var options = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, 90L) } };
    little.Save(Path.Combine(args[0], scene + ".jpg"), ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"), options);
}

// Shows the Clipped box on the monitor FakeGame is on and photographs it as it slides.
static void BoxPictures(string folder)
{
    ClipThat.Engine.ClippedBox.LeftOutOfRecordings = false;
    var screen = System.Windows.Forms.Screen.FromHandle(FindFakeGame()).Bounds;
    var top = screen.Top + screen.Height / 18;
    foreach (var (name, title, reason) in new[] { ("a", "Not recording", "The game's picture is black. Try borderless or windowed mode."), ("b", "Recording again", "") })
    {
        if (reason == "") ClipThat.Engine.ClippedBox.Show(FindFakeGame(), title); else ClipThat.Engine.ClippedBox.Warn(FindFakeGame(), title, reason);
        Thread.Sleep(1000);
        using var warning = new Bitmap(640, 110);
        using (var g = Graphics.FromImage(warning)) g.CopyFromScreen(screen.Right - 640, top, 0, 0, warning.Size);
        warning.Save(Path.Combine(folder, $"warn-{name}.png"));
    }
    ClipThat.Engine.ClippedBox.Show(FindFakeGame());
    var clock = System.Diagnostics.Stopwatch.StartNew();
    foreach (var at in new[] { 60, 120, 220, 900, 2100, 2500 })
    {
        while (clock.ElapsedMilliseconds < at) Thread.Sleep(2);
        using var picture = new Bitmap(260, 90);
        using (var g = Graphics.FromImage(picture)) g.CopyFromScreen(screen.Right - 260, top, 0, 0, picture.Size);
        picture.Save(Path.Combine(folder, $"box{at}.png"));
    }
}

static nint FindFakeGame() => System.Diagnostics.Process.GetProcessesByName("FakeGame").Select(p => p.MainWindowHandle).FirstOrDefault(h => h != 0);
