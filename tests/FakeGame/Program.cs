using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A stand-in game for testing. Every second it flashes white and beeps at the same moment.
// Windows starts the beep about 210 ms after it is asked to, which was measured against the recorder's clock.
// Sounds are almost silent, and windows open on the second monitor when there is one, so testing doesn't disturb anyone.
// "full" is borderless fullscreen. "private" is a plain magenta window with a low hum that must never appear in a clip.
// "load 60" is a borderless game without a frame limit that keeps the graphics card busy with that many large copies per frame.
// "noise" fills the window with moving noise, which makes clips as large as they get.
// "exclusive 1280 720" takes the whole monitor in that resolution. See Exclusive.cs.
if (args.Length > 1 && args[0] == "load") Application.Run(new ExclusiveForm(1920, 1080, black: false) { Work = int.Parse(args[1]) });
else if (args.Length > 2 && args[0] == "exclusive") Application.Run(new ExclusiveForm(int.Parse(args[1]), int.Parse(args[2]), args.Contains("black")));
else Application.Run(new GameForm(args.Contains("full"), args.Contains("private")) { Noise = args.Contains("noise") });

sealed class GameForm : Form
{
    private readonly bool _private;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _tone;
    private long _second = -1;
    public bool Noise;
    private Bitmap? _noise;

    public GameForm(bool full, bool isPrivate)
    {
        _private = isPrivate;
        DoubleBuffered = true;
        Text = isPrivate ? "Private" : "Fake game";
        FormBorderStyle = full ? FormBorderStyle.None : FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.Manual;
        var screen = (Screen.AllScreens.FirstOrDefault(s => !s.Primary) ?? Screen.PrimaryScreen!).Bounds;
        Console.WriteLine($"screen {screen}");
        Bounds = full ? screen : new Rectangle(screen.X + 60, screen.Y + 60, isPrivate ? 1100 : 1296, isPrivate ? 700 : 759);
        _tone = Wave(isPrivate ? 400 : 1000, isPrivate ? 1.0 : 0.1);
        var timer = new System.Windows.Forms.Timer { Interval = 5 };
        timer.Tick += (_, _) => Invalidate();
        timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var time = _clock.Elapsed.TotalSeconds;
        if ((long)time != _second) { _second = (long)time; PlaySound(_tone, 0, 5); Console.WriteLine($"beep {Stopwatch.GetTimestamp()}"); }
        var g = e.Graphics;
        if (_private) { g.Clear(Color.Magenta); return; }
        if (time % 1 < 0.1) { g.Clear(Color.White); return; }
        int w = ClientSize.Width, h = ClientSize.Height;
        g.Clear(Color.FromArgb(30, 60, 90));
        for (var x = 0; x < w; x += 12) g.FillRectangle(Brushes.DarkSeaGreen, x, h / 8, 6, h / 2);
        g.FillRectangle(Brushes.Orange, (float)(time * 400 % w), h * 0.68f, 60, h * 0.08f);
        if (Noise)
        {
            if (_noise is null)
            {
                _noise = new Bitmap(1600, 1000);
                var bits = _noise.LockBits(new Rectangle(0, 0, 1600, 1000), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                var random = new byte[1600 * 1000 * 4];
                new Random(1).NextBytes(random);
                Marshal.Copy(random, 0, bits.Scan0, random.Length);
                _noise.UnlockBits(bits);
            }
            g.DrawImageUnscaled(_noise, -Random.Shared.Next(300), -Random.Shared.Next(200));
        }
        var colors = new[] { Color.Red, Color.Lime, Color.Blue, Color.Gray };
        for (var i = 0; i < 4; i++) using (var brush = new SolidBrush(colors[i])) g.FillRectangle(brush, w * i / 10, h * 0.82f, w / 10, h * 0.18f);
    }

    private static byte[] Wave(double pitch, double seconds)
    {
        var count = (int)(48000 * seconds);
        var data = GC.AllocateArray<byte>(44 + count * 2, pinned: true);
        using var w = new BinaryWriter(new MemoryStream(data));
        w.Write("RIFF"u8); w.Write(36 + count * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(count * 2);
        for (var i = 0; i < count; i++) w.Write((short)(Math.Sin(2 * Math.PI * pitch * i / 48000) * 60));
        return data;
    }

    [DllImport("winmm")] private static extern bool PlaySound(byte[] sound, nint module, uint flags);
}
