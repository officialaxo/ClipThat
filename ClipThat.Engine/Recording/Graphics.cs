using System.Runtime.InteropServices;

namespace ClipThat.Engine.Recording;

[StructLayout(LayoutKind.Sequential)]
internal record struct Rect(int Left, int Top, int Right, int Bottom)
{
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

/// <summary>A graphics device on the card that drives one monitor.</summary>
internal sealed unsafe partial class Graphics : IDisposable
{
    public const int Bgra = 87, Nv12 = 103, Float16 = 10;

    private readonly nint _timer = Recorder.CreateWaitableTimerEx(0, 0, 2, 0x1F0003);
    private nint _device, _context, _videoDevice, _videoContext, _output, _drawn;

    private bool _closed;

    public nint Device => _device;
    public nint Context => _context;
    public nint VideoDevice => _videoDevice;
    public nint VideoContext => _videoContext;
    public nint Monitor { get; }
    public string MonitorName { get; private set; } = "";
    public Rect MonitorArea { get; private set; }
    public long AdapterId { get; private set; }

    /// <summary>For recording: the card that drives a monitor, ahead of the game's own work.</summary>
    public Graphics(nint monitor) : this(monitor, 0) { }

    /// <summary>For editing: a chosen card, at normal priority.</summary>
    public static Graphics ForAdapter(long adapterId) => new(0, adapterId);

    private Graphics(nint monitor, long adapterId)
    {
        Monitor = monitor;
        nint factory = 0, adapter = 0;
        try
        {
            var factoryType = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            Com.Check(CreateDXGIFactory1(&factoryType, &factory), "Could not open graphics");
            adapter = monitor != 0 ? FindAdapter(factory) : AdapterWith(factory, adapterId);

            nint device = 0, context = 0;
            var level = 0xb000; // feature level 11.0
            Com.Check(D3D11CreateDevice(adapter, 0, 0, 0x20 | 0x800, &level, 1, 7, &device, null, &context), "Could not use the graphics card");
            (_device, _context) = (device, context);

            // Media Foundation uses the device from its own threads.
            var threading = Com.Query(_device, new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0"), "Graphics threading");
            ((delegate* unmanaged<nint, int, int>)Com.Method(threading, 5))(threading, 1);
            Com.Release(ref threading);

            if (monitor != 0)
            {
                // Lets short capture work run between a busy game's frames. Windows may refuse, which is fine.
                var dxgi = Com.Query(_device, new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), "Graphics device");
                ((delegate* unmanaged<nint, int, int>)Com.Method(dxgi, 10))(dxgi, 5);
                Com.Release(ref dxgi);
            }

            _videoDevice = Com.Query(_device, new Guid("10EC4D5B-975A-4689-B9E4-D0AAC30FE333"), "Video processing");
            _videoContext = Com.Query(_context, new Guid("61F21C45-3C0E-4a74-9CEA-67100D9AD5E4"), "Video processing");
        }
        catch { Dispose(); throw; }
        finally { Com.Release(ref adapter); Com.Release(ref factory); }
    }

    private nint AdapterWith(nint factory, long id)
    {
        for (uint a = 0; ; a++)
        {
            nint adapter = 0;
            if (((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(factory, 12))(factory, a, &adapter) < 0) break;
            AdapterDescription info;
            ((delegate* unmanaged<nint, AdapterDescription*, int>)Com.Method(adapter, 8))(adapter, &info);
            if (info.Luid == id) { AdapterId = id; return adapter; }
            Com.Release(ref adapter);
        }
        throw new MediaException("Could not find the graphics card", 0);
    }

    private nint FindAdapter(nint factory)
    {
        for (uint a = 0; ; a++)
        {
            nint adapter = 0;
            if (((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(factory, 12))(factory, a, &adapter) < 0) break;
            for (uint o = 0; ; o++)
            {
                nint output = 0;
                if (((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(adapter, 7))(adapter, o, &output) < 0) break;
                OutputDescription description;
                ((delegate* unmanaged<nint, OutputDescription*, int>)Com.Method(output, 7))(output, &description);
                if (description.Monitor == Monitor)
                {
                    if (description.Rotation > 1) { Com.Release(ref output); Com.Release(ref adapter); throw new MediaException("Rotated monitors aren't supported yet", 0); }
                    MonitorName = new string(description.Name);
                    MonitorArea = description.Area;
                    _output = Com.Query(output, new Guid("00cddea8-939b-4b83-a340-a685226666cc"), "Monitor");
                    Com.Release(ref output);
                    AdapterDescription info;
                    ((delegate* unmanaged<nint, AdapterDescription*, int>)Com.Method(adapter, 8))(adapter, &info);
                    AdapterId = info.Luid;
                    return adapter;
                }
                Com.Release(ref output);
            }
            Com.Release(ref adapter);
        }
        throw new MediaException("Could not find the game's monitor", 0);
    }

    /// <summary>Where a monitor is now. A game can change its resolution at any time.</summary>
    public static Rect AreaOf(nint monitor)
    {
        var info = stackalloc int[10];
        info[0] = 40;
        return GetMonitorInfo(monitor, info) != 0 ? new Rect(info[1], info[2], info[3], info[4]) : default;
    }

    /// <summary>Starts receiving the monitor's picture. Returns 0 with the reason when Windows won't allow it right now.</summary>
    public nint Duplicate(out int code)
    {
        nint result = 0;
        // Asking for both formats gives the HDR picture on an HDR screen, instead of a clipped version of it.
        if (Com.TryQuery(_output, new Guid("80A07424-AB52-42EB-833C-0C42FD282D98"), out var modern) >= 0)
        {
            var formats = stackalloc int[2] { Bgra, Float16 };
            code = ((delegate* unmanaged<nint, nint, uint, uint, int*, nint*, int>)Com.Method(modern, 26))(modern, _device, 0, 2, formats, &result);
            Com.Release(ref modern);
            if (code >= 0) return result;
        }
        code = ((delegate* unmanaged<nint, nint, nint*, int>)Com.Method(_output, 22))(_output, _device, &result);
        return code < 0 ? 0 : result;
    }

    public nint Texture(int width, int height, int format, bool drawable = false, bool shared = false)
    {
        var description = new TextureDescription
        {
            Width = (uint)width, Height = (uint)height, Mips = 1, Array = 1, Format = format, Samples = 1,
            Bind = format == Nv12 ? 0x20u : 0x20u | 0x8u, Misc = drawable ? 0x200u : shared ? 0x2u : 0,
        };
        nint texture = 0;
        Com.Check(((delegate* unmanaged<nint, TextureDescription*, void*, nint*, int>)Com.Method(_device, 5))(_device, &description, null, &texture), "Could not reserve graphics memory");
        return texture;
    }

    public static int FormatOf(nint texture)
    {
        TextureDescription description;
        ((delegate* unmanaged<nint, TextureDescription*, void>)Com.Method(texture, 10))(texture, &description);
        return description.Format;
    }

    public void Copy(nint source, nint target, Rect area)
    {
        var box = stackalloc uint[6] { (uint)area.Left, (uint)area.Top, 0, (uint)area.Right, (uint)area.Bottom, 1 };
        ((delegate* unmanaged<nint, nint, uint, uint, uint, uint, nint, uint, uint*, void>)Com.Method(_context, 46))(_context, target, 0, 0, 0, 0, source, 0, box);
    }

    /// <summary>Fills a texture from memory, four bytes per pixel.</summary>
    public void Upload(nint texture, ReadOnlySpan<byte> pixels, int stride)
    {
        fixed (byte* p = pixels)
            ((delegate* unmanaged<nint, nint, uint, uint*, byte*, uint, uint, void>)Com.Method(_context, 48))(_context, texture, 0, null, p, (uint)stride, 0);
    }

    /// <summary>Copies a texture to memory. Slow, so only for small pictures.</summary>
    public byte[] Read(nint texture, int width, int height)
    {
        var copy = Readable(width, height);
        try
        {
            Copy(texture, copy, new Rect(0, 0, width, height));
            var mapped = stackalloc long[2]; // address, then row size
            Com.Check(((delegate* unmanaged<nint, nint, uint, uint, uint, long*, int>)Com.Method(_context, 14))(_context, copy, 0, 1, 0, mapped), "Could not read a picture");
            var result = new byte[width * height * 4];
            for (var y = 0; y < height; y++) new ReadOnlySpan<byte>((byte*)mapped[0] + (long)y * (uint)mapped[1], width * 4).CopyTo(result.AsSpan(y * width * 4));
            ((delegate* unmanaged<nint, nint, uint, void>)Com.Method(_context, 15))(_context, copy, 0);
            return result;
        }
        finally { Com.Release(ref copy); }
    }

    /// <summary>A texture that <see cref="TryRead"/> can read.</summary>
    public nint Readable(int width, int height)
    {
        var description = new TextureDescription { Width = (uint)width, Height = (uint)height, Mips = 1, Array = 1, Format = Bgra, Samples = 1, Usage = 3, Cpu = 0x20000 };
        nint texture = 0;
        Com.Check(((delegate* unmanaged<nint, TextureDescription*, void*, nint*, int>)Com.Method(_device, 5))(_device, &description, null, &texture), "Could not read a picture");
        return texture;
    }

    /// <summary>The picture, or null while the graphics card is still working on it.</summary>
    public byte[]? TryRead(nint readable, int width, int height)
    {
        var mapped = stackalloc long[2];
        var code = ((delegate* unmanaged<nint, nint, uint, uint, uint, long*, int>)Com.Method(_context, 14))(_context, readable, 0, 1, 0x100000, mapped);
        if (code == unchecked((int)0x887A000A)) return null;
        Com.Check(code, "Could not read a picture");
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++) new ReadOnlySpan<byte>((byte*)mapped[0] + (long)y * (uint)mapped[1], width * 4).CopyTo(result.AsSpan(y * width * 4));
        ((delegate* unmanaged<nint, nint, uint, void>)Com.Method(_context, 15))(_context, readable, 0);
        return result;
    }

    /// <summary>Remembers this point, so <see cref="Done"/> can tell when everything asked for until now is drawn.</summary>
    public void Mark()
    {
        if (_drawn == 0)
        {
            var kind = stackalloc uint[2] { 0, 0 };
            nint query = 0;
            Com.Check(((delegate* unmanaged<nint, uint*, nint*, int>)Com.Method(_device, 24))(_device, kind, &query), "Graphics");
            _drawn = query;
        }
        ((delegate* unmanaged<nint, nint, void>)Com.Method(_context, 28))(_context, _drawn);
        Flush();
    }

    public bool Done
    {
        get
        {
            int done;
            var code = ((delegate* unmanaged<nint, nint, void*, uint, uint, int>)Com.Method(_context, 29))(_context, _drawn, &done, 4, 0);
            Com.Check(code, "The graphics card stopped responding");
            return code == 0;
        }
    }

    /// <summary>Waits until everything asked for has really been drawn, for pictures that another device reads.</summary>
    public void Finish()
    {
        Mark();
        for (var tries = 0; tries < 5000; tries++)
        {
            if (Done) return;
            Recorder.Sleep(_timer, Clock.Millisecond / 4);
        }
    }

    public void Flush() => ((delegate* unmanaged<nint, void>)Com.Method(_context, 111))(_context);

    public void Dispose()
    {
        if (!_closed) _ = Recorder.CloseHandle(_timer);
        _closed = true;
        Com.Release(ref _drawn);
        Com.Release(ref _videoContext);
        Com.Release(ref _videoDevice);
        Com.Release(ref _output);
        Com.Release(ref _context);
        Com.Release(ref _device);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription { public uint Width, Height, Mips, Array; public int Format; public uint Samples, SampleQuality, Usage, Bind, Cpu, Misc; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDescription { public fixed char Name[32]; public Rect Area; public int Attached; public int Rotation; public nint Monitor; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription { public fixed char Name[128]; public uint Vendor, Device, SubSystem, Revision; public nuint Video, System, Shared; public long Luid; }

    [LibraryImport("user32", EntryPoint = "GetMonitorInfoW")] private static partial int GetMonitorInfo(nint monitor, int* info);
    [LibraryImport("dxgi")] private static partial int CreateDXGIFactory1(Guid* type, nint* factory);
    [LibraryImport("d3d11")] private static partial int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, int* levels, uint count, uint sdk, nint* device, int* level, nint* context);
}

/// <summary>Resizes and converts a picture using the graphics card's video hardware. Adds black bars when shapes differ, unless told to stretch.</summary>
internal sealed unsafe class Scaler : IDisposable
{
    private readonly Graphics _graphics;
    private nint _enumerator, _processor;
    private readonly Dictionary<nint, nint> _outputs = [];
    private readonly Dictionary<(nint Texture, uint Slice), nint> _inputs = [];

    public Scaler(Graphics graphics, int fromWidth, int fromHeight, int toWidth, int toHeight, bool toVideo, bool stretch = false, bool fromVideo = false)
    {
        _graphics = graphics;
        try
        {
            var content = stackalloc uint[10] { 0, 60, 1, (uint)fromWidth, (uint)fromHeight, 60, 1, (uint)toWidth, (uint)toHeight, 1 };
            nint enumerator = 0, processor = 0;
            var device = graphics.VideoDevice;
            Com.Check(((delegate* unmanaged<nint, uint*, nint*, int>)Com.Method(device, 10))(device, content, &enumerator), "Video scaling isn't available");
            _enumerator = enumerator;
            Com.Check(((delegate* unmanaged<nint, nint, uint, nint*, int>)Com.Method(device, 4))(device, _enumerator, 0, &processor), "Video scaling isn't available");
            _processor = processor;

            var context = graphics.VideoContext;
            var scale = Math.Min((double)toWidth / fromWidth, (double)toHeight / fromHeight);
            int width = Math.Min(toWidth, (int)Math.Round(fromWidth * scale / 2) * 2), height = Math.Min(toHeight, (int)Math.Round(fromHeight * scale / 2) * 2);
            if (stretch) (width, height) = (toWidth, toHeight);
            int x = (toWidth - width) / 4 * 2, y = (toHeight - height) / 4 * 2;
            var source = new Rect(0, 0, fromWidth, fromHeight);
            var target = new Rect(x, y, x + width, y + height);
            var whole = new Rect(0, 0, toWidth, toHeight);
            uint fromColor = fromVideo ? 0x14u : 0, toColor = toVideo ? 0x14u : 0; // full range RGB in, BT.709 limited range out
            var black = stackalloc float[4] { toVideo ? 0.0627f : 0, toVideo ? 0.502f : 0, toVideo ? 0.502f : 0, 1 };

            ((delegate* unmanaged<nint, nint, int, Rect*, void>)Com.Method(context, 13))(context, _processor, 1, &whole);
            ((delegate* unmanaged<nint, nint, int, float*, void>)Com.Method(context, 14))(context, _processor, toVideo ? 1 : 0, black);
            ((delegate* unmanaged<nint, nint, uint*, void>)Com.Method(context, 15))(context, _processor, &toColor);
            ((delegate* unmanaged<nint, nint, uint, int, void>)Com.Method(context, 27))(context, _processor, 0, 0);
            ((delegate* unmanaged<nint, nint, uint, uint*, void>)Com.Method(context, 28))(context, _processor, 0, &fromColor);
            ((delegate* unmanaged<nint, nint, uint, int, Rect*, void>)Com.Method(context, 30))(context, _processor, 0, 1, &source);
            ((delegate* unmanaged<nint, nint, uint, int, Rect*, void>)Com.Method(context, 31))(context, _processor, 0, 1, &target);
            ((delegate* unmanaged<nint, nint, uint, int, void>)Com.Method(context, 37))(context, _processor, 0, 0); // no driver "enhancements"
        }
        catch { Dispose(); throw; }
    }

    /// <param name="slice">Which picture to use when the source holds several, as video decoders do.</param>
    public void Run(nint source, nint target, uint slice = 0)
    {
        var stream = new StreamData { Enable = 1, Input = Input(source, slice) };
        var context = _graphics.VideoContext;
        Com.Check(((delegate* unmanaged<nint, nint, nint, uint, uint, StreamData*, int>)Com.Method(context, 53))(context, _processor, Output(target), 0, 1, &stream), "Video scaling failed");
    }

    private nint Input(nint texture, uint slice)
    {
        if (_inputs.TryGetValue((texture, slice), out var view)) return view;
        var description = stackalloc uint[4] { 0, 1, 0, slice };
        Com.Check(((delegate* unmanaged<nint, nint, nint, uint*, nint*, int>)Com.Method(_graphics.VideoDevice, 8))(_graphics.VideoDevice, texture, _enumerator, description, &view), "Video scaling input");
        return _inputs[(texture, slice)] = view;
    }

    private nint Output(nint texture)
    {
        if (_outputs.TryGetValue(texture, out var view)) return view;
        var description = stackalloc uint[4] { 1, 0, 0, 0 };
        Com.Check(((delegate* unmanaged<nint, nint, nint, uint*, nint*, int>)Com.Method(_graphics.VideoDevice, 9))(_graphics.VideoDevice, texture, _enumerator, description, &view), "Video scaling output");
        return _outputs[texture] = view;
    }

    public void Dispose()
    {
        foreach (var view in _inputs.Values.Concat(_outputs.Values)) { var v = view; Com.Release(ref v); }
        _inputs.Clear();
        _outputs.Clear();
        Com.Release(ref _processor);
        Com.Release(ref _enumerator);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamData { public int Enable; public uint OutputIndex, InputIndex, Past, Future; public nint PastSurfaces, Input, FutureSurfaces, PastRight, InputRight, FutureRight; }
}
