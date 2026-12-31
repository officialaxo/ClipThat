using ClipThat.Core;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine.Editing;

/// <summary>A picture in fractions of the finished video.</summary>
internal readonly record struct Area(double Left, double Top, double Width, double Height)
{
    public static readonly Area Full = new(0, 0, 1, 1);
}

/// <summary>Draws pictures and plain colors on top of each other on the graphics card.</summary>
internal sealed unsafe class Canvas : IDisposable
{
    private const string Code = """
        cbuffer Shape : register(b0) { float4 place; float4 part; float4 tint; float4 how; };
        Texture2D<float4> picture : register(t0);
        SamplerState smooth : register(s0);
        struct Corner { float4 at : SV_Position; float2 uv : TEXCOORD0; };
        Corner vs(uint id : SV_VertexID)
        {
            float2 c = float2(id & 1, id >> 1);
            float2 p = place.xy + c * place.zw;
            Corner o;
            o.at = float4(p.x * 2 - 1, 1 - p.y * 2, 0, 1);
            o.uv = part.xy + c * part.zw;
            return o;
        }
        float4 ps(Corner i) : SV_Target
        {
            if (how.x < 0.5) return float4(picture.Sample(smooth, i.uv).rgb * tint.a, tint.a);
            if (how.x < 1.5) return picture.Sample(smooth, i.uv) * tint.a;
            if (how.x < 2.5) return float4(tint.rgb * tint.a, tint.a);
            float2 block = floor(i.uv / how.yz) * how.yz;
            float3 sum = 0;
            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) sum += picture.SampleLevel(smooth, block + (float2(x, y) + 0.5) / 4 * how.yz, 0).rgb;
            return float4(sum / 16, 1);
        }
        """;

    private readonly Graphics _graphics;
    private readonly Dictionary<nint, nint> _views = [];
    private nint _texture, _under, _target, _vertex, _pixel, _shape, _sampler, _blend;

    public int Width { get; }
    public int Height { get; }
    public nint Texture => _texture;

    public Canvas(Graphics graphics, int width, int height)
    {
        (_graphics, Width, Height) = (graphics, width, height);
        try
        {
            _texture = graphics.Texture(width, height, Graphics.Bgra);
            var device = graphics.Device;
            nint made = 0;
            Com.Check(((delegate* unmanaged<nint, nint, void*, nint*, int>)Com.Method(device, 9))(device, _texture, null, &made), "Canvas");
            _target = made;

            var code = HdrConverter.Compile(Code, "vs", "vs_4_0", "Canvas shader");
            var result = ((delegate* unmanaged<nint, nint, nuint, nint, nint*, int>)Com.Method(device, 12))(device, HdrConverter.Data(code), HdrConverter.Size(code), 0, &made);
            Com.Release(ref code);
            Com.Check(result, "Canvas shader");
            _vertex = made;
            code = HdrConverter.Compile(Code, "ps", "ps_4_0", "Canvas shader");
            result = ((delegate* unmanaged<nint, nint, nuint, nint, nint*, int>)Com.Method(device, 15))(device, HdrConverter.Data(code), HdrConverter.Size(code), 0, &made);
            Com.Release(ref code);
            Com.Check(result, "Canvas shader");
            _pixel = made;

            var buffer = stackalloc uint[6] { 64, 0, 4, 0, 0, 0 };
            Com.Check(((delegate* unmanaged<nint, uint*, void*, nint*, int>)Com.Method(device, 3))(device, buffer, null, &made), "Canvas");
            _shape = made;
            var sampler = stackalloc uint[13] { 0x15, 3, 3, 3, 0, 1, 1, 0, 0, 0, 0, 0, 0x7f7fffff }; // smooth, edges repeat outward
            Com.Check(((delegate* unmanaged<nint, uint*, nint*, int>)Com.Method(device, 23))(device, sampler, &made), "Canvas");
            _sampler = made;
            var blend = stackalloc uint[2 + 8 * 8];
            new Span<uint>(blend, 66).Clear();
            (blend[2], blend[3], blend[4], blend[5], blend[6], blend[7], blend[8], blend[9]) = (1, 2, 6, 1, 2, 6, 1, 15); // colors already multiplied by their opacity
            Com.Check(((delegate* unmanaged<nint, uint*, nint*, int>)Com.Method(device, 20))(device, blend, &made), "Canvas");
            _blend = made;
        }
        catch { Dispose(); throw; }
    }

    public void Clear()
    {
        var black = stackalloc float[4] { 0, 0, 0, 1 };
        ((delegate* unmanaged<nint, nint, float*, void>)Com.Method(_graphics.Context, 50))(_graphics.Context, _target, black);
    }

    public void Video(nint picture, Area place, Area part, double opacity) => Draw(picture, place, part, 0, 0, 0, 0, opacity, 0, 0);
    public void Art(nint picture, Area place) => Draw(picture, place, Area.Full, 1, 0, 0, 0, 1, 0, 0);
    public void Color(float brightness, double opacity) => Draw(0, Area.Full, Area.Full, 2, brightness, brightness, brightness, opacity, 0, 0);

    /// <summary>Replaces part of the picture with large blocks, so what was there can't be read.</summary>
    public void Hide(Area place)
    {
        if (_under == 0) _under = _graphics.Texture(Width, Height, Graphics.Bgra);
        _graphics.Copy(_texture, _under, new Rect(0, 0, Width, Height));
        var block = Math.Max(16, Height / 28.0);
        Draw(_under, place, place, 3, 0, 0, 0, 1, block / Width, block / Height);
    }

    private void Draw(nint picture, Area place, Area part, float how, float r, float g, float b, double opacity, double blockX, double blockY)
    {
        var shape = stackalloc float[16]
        {
            (float)place.Left, (float)place.Top, (float)place.Width, (float)place.Height, (float)part.Left, (float)part.Top, (float)part.Width, (float)part.Height,
            r, g, b, (float)opacity, how, (float)blockX, (float)blockY, 0,
        };
        var c = _graphics.Context;
        ((delegate* unmanaged<nint, nint, uint, void*, float*, uint, uint, void>)Com.Method(c, 48))(c, _shape, 0, null, shape, 0, 0);
        var viewport = stackalloc float[6] { 0, 0, Width, Height, 0, 1 };
        nint target = _target, buffer = _shape, sampler = _sampler, view = picture == 0 ? 0 : View(picture), none = 0;
        ((delegate* unmanaged<nint, uint, nint*, nint, void>)Com.Method(c, 33))(c, 1, &target, 0);
        ((delegate* unmanaged<nint, nint, float*, uint, void>)Com.Method(c, 35))(c, _blend, null, 0xffffffff);
        ((delegate* unmanaged<nint, uint, float*, void>)Com.Method(c, 44))(c, 1, viewport);
        ((delegate* unmanaged<nint, uint, void>)Com.Method(c, 24))(c, 5);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 7))(c, 0, 1, &buffer);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 16))(c, 0, 1, &buffer);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Com.Method(c, 11))(c, _vertex, 0, 0);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Com.Method(c, 9))(c, _pixel, 0, 0);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 10))(c, 0, 1, &sampler);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 8))(c, 0, 1, &view);
        ((delegate* unmanaged<nint, uint, uint, void>)Com.Method(c, 13))(c, 4, 0);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 8))(c, 0, 1, &none);
        ((delegate* unmanaged<nint, uint, nint*, nint, void>)Com.Method(c, 33))(c, 1, &none, 0);
    }

    private nint View(nint texture)
    {
        if (_views.TryGetValue(texture, out var view)) return view;
        Com.Check(((delegate* unmanaged<nint, nint, void*, nint*, int>)Com.Method(_graphics.Device, 7))(_graphics.Device, texture, null, &view), "Canvas picture");
        return _views[texture] = view;
    }

    public void Dispose()
    {
        foreach (var view in _views.Values) { var v = view; Com.Release(ref v); }
        _views.Clear();
        Com.Release(ref _blend); Com.Release(ref _sampler); Com.Release(ref _shape); Com.Release(ref _pixel); Com.Release(ref _vertex);
        Com.Release(ref _target); Com.Release(ref _under); Com.Release(ref _texture);
    }
}

/// <summary>Draws an edited clip at any moment. The preview and the saved file both come from here, so they always match.</summary>
internal sealed class Composer(Graphics graphics, string path, ClipDetails clip) : IDisposable
{
    // Neighbouring parts use different readers, so both can be shown during a fade and the next one is ready in time.
    private readonly PictureReader?[] _readers = new PictureReader?[2];
    private long _prepared = -1;

    public void Draw(Canvas canvas, EditPlan plan, EditTimeline timeline, long time, bool prepareNext)
    {
        var index = timeline.IndexAt(time);
        var part = timeline.Parts[index];
        var into = time - part.Start;
        canvas.Clear();
        if (part.Overlaps && into < part.In)
        {
            var progress = (double)into / part.In;
            if (part.Piece.Transition == TransitionKind.Slide)
            {
                progress = progress * progress * (3 - 2 * progress);
                Picture(index - 1, new Area(-progress, 0, 1, 1), 1);
                Picture(index, new Area(1 - progress, 0, 1, 1), 1);
            }
            else
            {
                Picture(index - 1, Area.Full, 1);
                Picture(index, Area.Full, progress);
            }
        }
        else Picture(index, Area.Full, 1);

        foreach (var item in plan.Items)
            if (item.Kind == EditItemKind.Hide && Showing(timeline, item, time)) canvas.Hide(PlaceOf(item));

        if (!part.Overlaps && into < part.In) canvas.Color(Plain(part.Piece.Transition), 1 - (double)into / part.In);
        if (part.End - time < part.Out) canvas.Color(Plain(part.OutKind), 1 - (double)(part.End - time) / part.Out);

        if (prepareNext && index + 1 < timeline.Parts.Count && _prepared != timeline.Parts[index + 1].Piece.Start && (!part.Overlaps || into >= part.In))
        {
            _prepared = timeline.Parts[index + 1].Piece.Start;
            Reader(index + 1).Prepare(_prepared);
        }

        void Picture(int which, Area place, double opacity)
        {
            var shown = timeline.Parts[which];
            var (left, top, width, height) = plan.Visible(shown.Piece, clip.Width, clip.Height);
            canvas.Video(Reader(which).At(Math.Min(shown.ToSource(time), shown.Piece.End - 1)), place, new Area(left, top, width, height), opacity);
        }
    }

    public static bool Showing(EditTimeline timeline, EditItem item, long time)
    {
        var (start, end) = timeline.Span(item);
        return time >= start && time < end;
    }

    private static Area PlaceOf(EditItem item) => new(item.X - item.Width / 2, item.Y - item.Height / 2, item.Width, item.Height);
    private static float Plain(TransitionKind kind) => kind == TransitionKind.White ? 1 : 0;
    private PictureReader Reader(int part) => _readers[part % 2] ??= new PictureReader(graphics, path, clip.Width, clip.Height);

    public void Dispose() { foreach (var reader in _readers) reader?.Dispose(); }
}
