using System.Runtime.InteropServices;
using System.Text;

namespace ClipThat.Engine.Recording;

/// <summary>
/// Turns an HDR screen picture into normal color. HDR screens place ordinary white several times above the usual level, so the
/// picture is divided by the brightness the user chose in Windows. Highlights beyond white keep their hue.
/// </summary>
internal sealed unsafe partial class HdrConverter : IDisposable
{
    private const string Code = """
        Texture2D<float4> screen : register(t0);
        float4 vs(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0, 1); }
        float4 ps(float4 at : SV_Position) : SV_Target
        {
            float3 c = max(0, screen.Load(int3(at.xy, 0)).rgb) / WHITE;
            c /= max(1, max(c.r, max(c.g, c.b)));
            return float4(c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1 / 2.4) - 0.055, 1);
        }
        """;

    private readonly Graphics _graphics;
    private readonly int _width, _height;
    private readonly Dictionary<nint, nint> _targets = [];
    private nint _copy, _view, _vertex, _pixel;

    public HdrConverter(Graphics graphics, int width, int height, float white)
    {
        (_graphics, _width, _height) = (graphics, width, height);
        try
        {
            _copy = graphics.Texture(width, height, Graphics.Float16);
            nint view = 0, vertex = 0, pixel = 0;
            var device = graphics.Device;
            Com.Check(((delegate* unmanaged<nint, nint, void*, nint*, int>)Com.Method(device, 7))(device, _copy, null, &view), "HDR picture");
            _view = view;
            var source = Code.Replace("WHITE", white.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture));
            var code = Compile(source, "vs", "vs_4_0");
            var result = ((delegate* unmanaged<nint, nint, nuint, nint, nint*, int>)Com.Method(device, 12))(device, Data(code), Size(code), 0, &vertex);
            Com.Release(ref code);
            Com.Check(result, "HDR shader");
            _vertex = vertex;
            code = Compile(source, "ps", "ps_4_0");
            result = ((delegate* unmanaged<nint, nint, nuint, nint, nint*, int>)Com.Method(device, 15))(device, Data(code), Size(code), 0, &pixel);
            Com.Release(ref code);
            Com.Check(result, "HDR shader");
            _pixel = pixel;
        }
        catch { Dispose(); throw; }
    }

    internal static nint Data(nint code) => ((delegate* unmanaged<nint, nint>)Com.Method(code, 3))(code);
    internal static nuint Size(nint code) => ((delegate* unmanaged<nint, nuint>)Com.Method(code, 4))(code);

    internal static nint Compile(string source, string entry, string profile, string what = "HDR shader")
    {
        nint code = 0, errors = 0;
        var text = Encoding.ASCII.GetBytes(source);
        int result;
        fixed (byte* p = text, e = Encoding.ASCII.GetBytes(entry + "\0"), t = Encoding.ASCII.GetBytes(profile + "\0"))
            result = D3DCompile(p, (nuint)text.Length, 0, 0, 0, e, t, 0, 0, &code, &errors);
        Com.Release(ref errors);
        Com.Check(result, what);
        return code;
    }

    public void Run(nint screen, Rect area, nint target)
    {
        _graphics.Copy(screen, _copy, area);
        if (!_targets.TryGetValue(target, out var output))
        {
            Com.Check(((delegate* unmanaged<nint, nint, void*, nint*, int>)Com.Method(_graphics.Device, 9))(_graphics.Device, target, null, &output), "HDR output");
            _targets[target] = output;
        }
        var c = _graphics.Context;
        var viewport = stackalloc float[6] { 0, 0, _width, _height, 0, 1 };
        nint view = _view, none = 0;
        ((delegate* unmanaged<nint, uint, nint*, nint, void>)Com.Method(c, 33))(c, 1, &output, 0);
        ((delegate* unmanaged<nint, uint, float*, void>)Com.Method(c, 44))(c, 1, viewport);
        ((delegate* unmanaged<nint, uint, void>)Com.Method(c, 24))(c, 4);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Com.Method(c, 11))(c, _vertex, 0, 0);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Com.Method(c, 9))(c, _pixel, 0, 0);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 8))(c, 0, 1, &view);
        ((delegate* unmanaged<nint, uint, uint, void>)Com.Method(c, 13))(c, 3, 0);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 8))(c, 0, 1, &none);
        ((delegate* unmanaged<nint, uint, nint*, nint, void>)Com.Method(c, 33))(c, 1, &none, 0);
    }

    public void Dispose()
    {
        foreach (var target in _targets.Values) { var t = target; Com.Release(ref t); }
        _targets.Clear();
        Com.Release(ref _pixel);
        Com.Release(ref _vertex);
        Com.Release(ref _view);
        Com.Release(ref _copy);
    }

    /// <summary>How many times brighter than standard white the user has set normal content on this monitor.</summary>
    public static float WhiteLevel(string monitorName)
    {
        uint paths = 0, modes = 0;
        if (GetDisplayConfigBufferSizes(2, &paths, &modes) != 0) return 1;
        var path = new byte[paths * 72];
        var mode = new byte[modes * 64];
        var name = stackalloc byte[84];
        var white = stackalloc byte[24];
        fixed (byte* p = path, m = mode)
        {
            if (QueryDisplayConfig(2, &paths, p, &modes, m, 0) != 0) return 1;
            for (var i = 0; i < paths; i++)
            {
                var entry = p + i * 72;
                new Span<byte>(name, 84).Clear();
                *(int*)name = 1; *(int*)(name + 4) = 84; *(long*)(name + 8) = *(long*)entry; *(int*)(name + 16) = *(int*)(entry + 8);
                if (DisplayConfigGetDeviceInfo(name) != 0 || new string((char*)(name + 20)) != monitorName) continue;
                *(int*)white = 11; *(int*)(white + 4) = 24; *(long*)(white + 8) = *(long*)(entry + 20); *(int*)(white + 16) = *(int*)(entry + 28); *(uint*)(white + 20) = 0;
                if (DisplayConfigGetDeviceInfo(white) == 0 && *(uint*)(white + 20) > 0) return *(uint*)(white + 20) / 1000f;
            }
        }
        return 1;
    }

    [LibraryImport("d3dcompiler_47")] private static partial int D3DCompile(byte* source, nuint size, nint name, nint defines, nint include, byte* entry, byte* target, uint flags, uint effectFlags, nint* code, nint* errors);
    [LibraryImport("user32")] private static partial int GetDisplayConfigBufferSizes(uint flags, uint* paths, uint* modes);
    [LibraryImport("user32")] private static partial int QueryDisplayConfig(uint flags, uint* pathCount, byte* paths, uint* modeCount, byte* modes, nint topology);
    [LibraryImport("user32")] private static partial int DisplayConfigGetDeviceInfo(byte* packet);
}
