using ClipThat.Engine.Editing;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine.Scenes;

/// <summary>Draws the moving picture behind an animated theme. Drawing never waits for the graphics card.</summary>
internal sealed unsafe class SceneRenderer : IDisposable
{
    public const int Trail = 64, Panels = 32, Values = 8 + (Trail + Panels) * 8;

    private readonly Graphics _graphics;
    private nint _vertex, _pixel, _buffer, _picture, _target, _shared;
    private bool _drawing;

    /// <summary>What <see cref="Show"/> fills. Replaced when the size changes.</summary>
    public PreviewPicture? Picture { get; private set; }

    /// <summary>Slow, because the drawing code is prepared for this graphics card.</summary>
    public SceneRenderer(long adapter, string scene)
    {
        _graphics = Graphics.ForAdapter(adapter);
        try
        {
            var gradient = scene is "sunset" or "lagoon" or "berry";
            var code = (gradient ? $"#define {scene.ToUpperInvariant()}\n" : "") + Text("common") + Text(gradient ? "gradient" : scene);
            _vertex = Shader(code, "vs", "vs_5_0", 12);
            _pixel = Shader(code, "ps", "ps_5_0", 15);
            var buffer = stackalloc uint[6] { Values * 4, 0, 4, 0, 0, 0 };
            nint made = 0;
            Com.Check(((delegate* unmanaged<nint, uint*, void*, nint*, int>)Com.Method(_graphics.Device, 3))(_graphics.Device, buffer, null, &made), "Theme");
            _buffer = made;
        }
        catch { Dispose(); throw; }
    }

    private static string Text(string name)
    {
        using var reader = new StreamReader(typeof(SceneRenderer).Assembly.GetManifestResourceStream($"{name}.hlsl")!);
        return reader.ReadToEnd();
    }

    private nint Shader(string text, string entry, string profile, int method)
    {
        nint made = 0;
        var code = HdrConverter.Compile(text, entry, profile, "Theme");
        var result = ((delegate* unmanaged<nint, nint, nuint, nint, nint*, int>)Com.Method(_graphics.Device, method))(_graphics.Device, HdrConverter.Data(code), HdrConverter.Size(code), 0, &made);
        Com.Release(ref code);
        Com.Check(result, "Theme");
        return made;
    }

    public void Resize(int width, int height)
    {
        if (Picture is { } now && now.Width == width && now.Height == height) return;
        Forget();
        _picture = _graphics.Texture(width, height, Graphics.Bgra);
        _shared = _graphics.Texture(width, height, Graphics.Bgra, shared: true);
        nint made = 0;
        Com.Check(((delegate* unmanaged<nint, nint, void*, nint*, int>)Com.Method(_graphics.Device, 9))(_graphics.Device, _picture, null, &made), "Theme");
        _target = made;
        var resource = Com.Query(_shared, new Guid("035f3ab4-482e-4e50-b41f-8a7f8bd8960b"), "Theme");
        nint handle = 0;
        var result = ((delegate* unmanaged<nint, nint*, int>)Com.Method(resource, 8))(resource, &handle);
        Com.Release(ref resource);
        Com.Check(result, "Theme");
        Picture = new PreviewPicture(handle, width, height);
    }

    /// <summary>Starts drawing. <paramref name="values"/> has the layout of the Frame block in common.hlsl.</summary>
    public void Draw(ReadOnlySpan<float> values)
    {
        var c = _graphics.Context;
        fixed (float* p = values) ((delegate* unmanaged<nint, nint, uint, void*, float*, uint, uint, void>)Com.Method(c, 48))(c, _buffer, 0, null, p, 0, 0);
        var viewport = stackalloc float[6] { 0, 0, Picture!.Width, Picture.Height, 0, 1 };
        nint target = _target, buffer = _buffer;
        ((delegate* unmanaged<nint, uint, nint*, nint, void>)Com.Method(c, 33))(c, 1, &target, 0);
        ((delegate* unmanaged<nint, uint, float*, void>)Com.Method(c, 44))(c, 1, viewport);
        ((delegate* unmanaged<nint, uint, void>)Com.Method(c, 24))(c, 4);
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)Com.Method(c, 16))(c, 0, 1, &buffer);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Com.Method(c, 11))(c, _vertex, 0, 0);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Com.Method(c, 9))(c, _pixel, 0, 0);
        ((delegate* unmanaged<nint, uint, uint, void>)Com.Method(c, 13))(c, 3, 0);
        _graphics.Mark();
        _drawing = true;
    }

    /// <summary>Whether a picture was started and is finished.</summary>
    public bool Ready => _drawing && _graphics.Done;
    public bool Drawing => _drawing;

    /// <summary>Puts the finished picture where the window reads it.</summary>
    public void Show()
    {
        _drawing = false;
        _graphics.Copy(_picture, _shared, new Rect(0, 0, Picture!.Width, Picture.Height));
        _graphics.Finish();
    }

    /// <summary>For making the small pictures in the settings.</summary>
    public byte[] Read()
    {
        _graphics.Finish();
        _drawing = false;
        return _graphics.Read(_picture, Picture!.Width, Picture.Height);
    }

    private void Forget()
    {
        Picture = null;
        _drawing = false;
        Com.Release(ref _target);
        Com.Release(ref _picture);
        Com.Release(ref _shared);
    }

    public void Dispose()
    {
        Forget();
        Com.Release(ref _buffer);
        Com.Release(ref _pixel);
        Com.Release(ref _vertex);
        _graphics.Dispose();
    }
}
