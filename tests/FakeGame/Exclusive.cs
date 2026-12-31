using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

/// <summary>
/// A Direct3D 11 game that takes the whole monitor for itself, with its own resolution. Its color goes red, green, blue and
/// gray, one second each, with a white flash at the start of each. "black" shows nothing at all.
/// </summary>
sealed unsafe class ExclusiveForm : Form
{
    private readonly int _width, _height;
    private readonly bool _black;
    public int Work; // 0 for exclusive fullscreen
    private volatile bool _stop;
    private Thread? _thread;

    public ExclusiveForm(int width, int height, bool black)
    {
        (_width, _height, _black) = (width, height, black);
        Text = "Fake game";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = (Screen.AllScreens.FirstOrDefault(s => !s.Primary) ?? Screen.PrimaryScreen!).Bounds;
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Shown += (_, _) => { Activate(); var window = Handle; (_thread = new Thread(() => Play(window)) { IsBackground = true }).Start(); };
        FormClosing += (_, _) => { _stop = true; for (var i = 0; i < 200 && _thread!.IsAlive; i++) { Application.DoEvents(); Thread.Sleep(10); } };
    }

    private static void* Method(nint o, int i) => (*(void***)o)[i];
    private static void Check(int code, string what) { if (code < 0) { Console.WriteLine($"{what}: 0x{code:X8}"); throw new InvalidOperationException(what); } }

    private void Play(nint window)
    {
        nint factory = 0, output = 0, adapter = 0;
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Check(CreateDXGIFactory1(&id, &factory), "factory");
        var monitor = MonitorFromWindow(window, 2);
        var description = stackalloc byte[96];
        for (uint a = 0; output == 0; a++)
        {
            Check(((delegate* unmanaged<nint, uint, nint*, int>)Method(factory, 12))(factory, a, &adapter), "adapter");
            for (uint o = 0; output == 0; o++)
            {
                nint found = 0;
                if (((delegate* unmanaged<nint, uint, nint*, int>)Method(adapter, 7))(adapter, o, &found) < 0) break;
                ((delegate* unmanaged<nint, byte*, int>)Method(found, 7))(found, description);
                if (*(nint*)(description + 88) == monitor) output = found;
            }
        }
        var chain = new SwapChain { Width = _width, Height = _height, Format = 87, Samples = 1, Usage = 0x20, Buffers = 2, Window = window, Windowed = 1, Flags = 2 }; // the old way of showing pictures, which can own the monitor
        if (Work > 0) (chain.Effect, chain.Flags) = (4, 2048); // like a current game
        nint swap = 0, device = 0, context = 0, buffer = 0, target = 0;
        Check(D3D11CreateDeviceAndSwapChain(adapter, 0, 0, 0, null, 0, 7, &chain, &swap, &device, null, &context), "device");
        nint big = 0, other = 0;
        if (Work > 0)
        {
            var texture4K = new Texture { Width = 3840, Height = 2160, Mips = 1, Layers = 1, Format = 87, Samples = 1, Bind = 8 };
            Check(((delegate* unmanaged<nint, Texture*, void*, nint*, int>)Method(device, 5))(device, &texture4K, null, &big), "texture");
            Check(((delegate* unmanaged<nint, Texture*, void*, nint*, int>)Method(device, 5))(device, &texture4K, null, &other), "texture");
        }
        var mode = new Mode { Width = _width, Height = _height, Format = 87 };
        if (Work == 0) ((delegate* unmanaged<nint, Mode*, int>)Method(swap, 14))(swap, &mode);
        var clock = Stopwatch.StartNew();
        var colors = stackalloc float[16] { 0.8f, 0, 0, 1, 0, 0.8f, 0, 1, 0, 0, 0.8f, 1, 0.4f, 0.4f, 0.4f, 1 };
        var white = stackalloc float[4] { 1, 1, 1, 1 };
        var none = stackalloc float[4] { 0, 0, 0, 1 };
        var texture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        var owned = false;
        while (!_stop)
        {
            if (Work == 0 && !owned && GetForegroundWindow() == window)
            {
                var code = ((delegate* unmanaged<nint, int, nint, int>)Method(swap, 10))(swap, 1, output);
                Console.WriteLine($"exclusive fullscreen {_width}x{_height}: 0x{code:X8}");
                if (code < 0) { Thread.Sleep(300); continue; }
                owned = true;
                if (target != 0) { Marshal.Release(target); Marshal.Release(buffer); target = 0; }
                Check(((delegate* unmanaged<nint, uint, uint, uint, int, uint, int>)Method(swap, 13))(swap, 2, (uint)_width, (uint)_height, 87, 2), "resize");
            }
            if (Work > 0 && target != 0) { Marshal.Release(target); Marshal.Release(buffer); target = 0; }
            if (target == 0)
            {
                Check(((delegate* unmanaged<nint, uint, Guid*, nint*, int>)Method(swap, 9))(swap, 0, &texture, &buffer), "buffer");
                Check(((delegate* unmanaged<nint, nint, void*, nint*, int>)Method(device, 9))(device, buffer, null, &target), "target");
            }
            var time = clock.Elapsed.TotalSeconds;
            var color = _black ? none : time % 1 < 0.1 ? white : colors + (int)time % 4 * 4;
            ((delegate* unmanaged<nint, nint, float*, void>)Method(context, 50))(context, target, color);
            for (var i = 0; i < Work; i++) ((delegate* unmanaged<nint, nint, nint, void>)Method(context, 47))(context, i % 2 == 0 ? big : other, i % 2 == 0 ? other : big);
            ((delegate* unmanaged<nint, uint, uint, int>)Method(swap, 8))(swap, Work > 0 ? 0u : 1u, Work > 0 ? 0x200u : 0u);
            int still;
            ((delegate* unmanaged<nint, int*, nint*, int>)Method(swap, 11))(swap, &still, null);
            if (owned && still == 0) { owned = false; Console.WriteLine("lost the monitor"); }
        }
        ((delegate* unmanaged<nint, int, nint, int>)Method(swap, 10))(swap, 0, 0); // gives the monitor back
    }

    [StructLayout(LayoutKind.Sequential)] private struct SwapChain { public int Width, Height, Rate, Per, Format, Scan, Scaling, Samples, Quality, Usage, Buffers; public nint Window; public int Windowed, Effect, Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Texture { public int Width, Height, Mips, Layers, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)] private struct Mode { public int Width, Height, Rate, Per, Format, Scan, Scaling; }
    [DllImport("dxgi")] private static extern int CreateDXGIFactory1(Guid* type, nint* factory);
    [DllImport("d3d11")] private static extern int D3D11CreateDeviceAndSwapChain(nint adapter, int driver, nint software, uint flags, int* levels, uint count, uint sdk, SwapChain* chain, nint* swap, nint* device, int* level, nint* context);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
}
