using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ClipThat.Engine.Editing;
using ClipThat.Engine.Recording;
using ClipThat.Engine.Scenes;
using Rect = System.Windows.Rect;

namespace ClipThat.App.Themes;

/// <summary>What is behind the pages. Animated themes only move while their window is in front, and cost nothing otherwise.</summary>
internal sealed class Backdrop : FrameworkElement
{
    private const double Frame = 1 / 62.0, MostPixels = 2_100_000;

    /// <summary>Set on a window whose backdrop should hold still, such as while a clip plays in it.</summary>
    public static readonly DependencyProperty HoldProperty = DependencyProperty.RegisterAttached("Hold", typeof(bool), typeof(Backdrop), new PropertyMetadata(false, (_, _) => Released?.Invoke()));
    private static event Action? Released;

    private readonly D3DImage _image = new();
    private readonly float[] _values = new float[SceneRenderer.Values];
    // Where the mouse went, as short lines. Each covers a set time, so moving fast never pushes older ones out early.
    private const double LineTime = 0.095, Life = 6;
    private readonly (Point From, Point To, double Started, double Ended, double Strength)[] _trail = new (Point, Point, double, double, double)[SceneRenderer.Trail];
    private Window? _window;
    private PreviewSurface? _surface;
    private SceneRenderer? _renderer;
    private PreviewPicture? _shown;
    private string? _scene; // the one being shown or prepared
    private bool _ticking, _wanted, _moved;
    private double _time, _last, _quality = 1;
    private int _late, _nextLine, _line = -1;
    private Point _mouse = new(0.5, 0.5), _smooth = new(0.5, 0.5);

    public Backdrop()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => Want();
        _image.IsFrontBufferAvailableChanged += (_, _) => { Release(); OnTheme(); }; // the screen was locked, or the graphics card restarted
    }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private bool Animated => Theme.Current.Kind == ThemeKind.Animated && _window is { ShowInTaskbar: true };
    private bool Moving => _window is { IsActive: true } && !(bool)_window.GetValue(HoldProperty);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null || Window.GetWindow(this) is not { } window) return;
        _window = window;
        Theme.Changed += OnTheme;
        window.Activated += OnActive;
        window.StateChanged += OnState;
        window.PreviewMouseMove += OnMouse;
        window.PreviewMouseDown += OnPress;
        window.LayoutUpdated += OnLayout;
        window.Closed += OnClosed;
        Released += Want;
        OnTheme();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => OnClosed(null, e);

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_window is null) return;
        Theme.Changed -= OnTheme;
        _window.Activated -= OnActive;
        _window.StateChanged -= OnState;
        _window.PreviewMouseMove -= OnMouse;
        _window.PreviewMouseDown -= OnPress;
        _window.LayoutUpdated -= OnLayout;
        _window.Closed -= OnClosed;
        Released -= Want;
        _window = null;
        Release();
    }

    private void OnActive(object? sender, EventArgs e) => Want();
    private void OnLayout(object? sender, EventArgs e) { if (Theme.Current.Glass) { _moved = true; Want(); } }

    private void OnState(object? sender, EventArgs e)
    {
        if (_window!.WindowState == WindowState.Minimized) Release(); // gives the graphics memory back
        else OnTheme();
    }

    private async void OnTheme()
    {
        InvalidateVisual();
        if (!Animated || !_image.IsFrontBufferAvailable || _window!.WindowState == WindowState.Minimized) { Release(); return; }
        var scene = Theme.Current.Scene;
        if (scene == _scene) return;
        Release();
        _scene = scene;
        try
        {
            _surface = new PreviewSurface(new WindowInteropHelper(_window).EnsureHandle());
            var adapter = _surface.AdapterId;
            var renderer = await Task.Run(() => new SceneRenderer(adapter, scene));
            if (_scene != scene || _surface?.AdapterId != adapter) { renderer.Dispose(); return; } // another theme was picked meanwhile
            _renderer?.Dispose();
            _renderer = renderer;
            (_quality, _late, _moved) = (1, 0, true);
            Array.Clear(_trail);
            _line = -1;
            Want();
        }
        catch (MediaException) { if (_scene == scene) Fail(); }
    }

    /// <summary>Without a working graphics card, the plain color stays.</summary>
    private void Fail()
    {
        var scene = _scene;
        Release();
        _scene = scene; // not tried again until the theme or window changes
        InvalidateVisual();
    }

    private void Release()
    {
        Tick(false);
        _scene = null;
        if (_shown is not null)
        {
            _image.Lock();
            _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
            _image.Unlock();
            _shown = null;
            InvalidateVisual();
        }
        _renderer?.Dispose();
        _surface?.Dispose();
        (_renderer, _surface) = (null, null);
    }

    /// <summary>Asks for at least one new picture.</summary>
    private void Want()
    {
        _wanted = true;
        if (_renderer is not null) Tick(true);
    }

    private void Tick(bool on)
    {
        if (on == _ticking) return;
        _ticking = on;
        if (on) { _last = Now; CompositionTarget.Rendering += OnTick; }
        else CompositionTarget.Rendering -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_renderer is null || _window is null) { Tick(false); return; }
        try
        {
            if (_renderer.Drawing)
            {
                if (!_renderer.Ready)
                {
                    // Too much for this graphics card at this size, so the picture gets a little softer.
                    if (Now - _last > Frame * 1.5 && ++_late > 20 && _quality > 0.4) (_quality, _late) = (_quality * 0.8, 0);
                    return;
                }
                _late = Math.Max(0, _late - 1);
                Show();
            }
            var now = Now;
            if (now - _last < Frame * 0.9) return;
            if (!Moving && !_wanted) { Tick(false); return; }
            if (ActualWidth < 1 || ActualHeight < 1) return;
            _wanted = false;
            if (Moving) _time += Math.Min(now - _last, 0.1);
            _last = now;
            Start();
        }
        catch (MediaException) { Fail(); }
    }

    private void Start()
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var scale = dpi * Math.Min(1, Math.Sqrt(MostPixels / (ActualWidth * ActualHeight * dpi * dpi))) * _quality;
        int width = Math.Max(8, (int)Math.Round(ActualWidth * scale)), height = Math.Max(8, (int)Math.Round(ActualHeight * scale));
        _renderer!.Resize(width, height);

        _smooth += (_mouse - _smooth) * 0.10;
        Set(0, width, height, _time, scale);
        Set(1, _smooth.X, _smooth.Y, 0, _values[7]);
        for (var i = 0; i < _trail.Length; i++)
        {
            var (from, to, started, ended, strength) = _trail[i];
            Set(2 + i, from.X, from.Y, to.X, to.Y);
            Set(2 + SceneRenderer.Trail + i, _time - ended, _time - ended < Life ? strength : 0, ended - started, 0);
        }
        if (Theme.Current.Glass && _moved) FindPanels(scale);
        _renderer.Draw(_values);
    }

    private void Set(int row, double a, double b, double c, double d)
    {
        var at = row * 4;
        (_values[at], _values[at + 1], _values[at + 2], _values[at + 3]) = ((float)a, (float)b, (float)c, (float)d);
    }

    private void Show()
    {
        var picture = _renderer!.Picture!;
        _renderer.Show();
        _image.Lock();
        try
        {
            if (picture != _shown)
            {
                var surface = _surface!.Open(picture);
                if (surface == 0) return;
                _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface);
                _shown = picture;
                InvalidateVisual();
            }
            _image.AddDirtyRect(new Int32Rect(0, 0, picture.Width, picture.Height));
        }
        finally { _image.Unlock(); }
    }

    private void OnMouse(object sender, MouseEventArgs e)
    {
        if (_renderer is null || ActualHeight < 1) return;
        var at = Place(e);
        _mouse = at;
        if (_line < 0 || _time - _trail[_line].Ended > 0.3) // the mouse was still or away
        {
            _line = Add(at, 0.0001);
            return;
        }
        ref var line = ref _trail[_line];
        if (_time - line.Started < LineTime)
        {
            line.To = at;
            line.Ended = _time;
        }
        else
        {
            var (from, since) = (line.To, line.Ended);
            _line = Add(at, 0.0001);
            _trail[_line].From = from;
            _trail[_line].Started = since;
        }
        ref var grown = ref _trail[_line];
        grown.Strength = 0.0001 + 0.45 * Math.Min(1, (grown.To - grown.From).Length / 0.045);
    }

    private void OnPress(object sender, MouseButtonEventArgs e) { if (_renderer is not null && ActualHeight >= 1) Add(Place(e), 1); }
    private Point Place(MouseEventArgs e) { var p = e.GetPosition(this); return new(p.X / ActualHeight, p.Y / ActualHeight); }

    private int Add(Point at, double strength)
    {
        var place = _nextLine++ % _trail.Length;
        _trail[place] = (at, at, _time, _time, strength);
        return place;
    }

    /// <summary>For liquid glass: finds the cards on the page, so they bend what is behind them.</summary>
    private void FindPanels(double scale)
    {
        _moved = false;
        Brush card = Theme.Brush("Card"), side = Theme.Brush("Side"), hover = Theme.Brush("CardHover");
        var count = 0;
        Walk(_window!, new Rect(0, 0, ActualWidth, ActualHeight));
        _values[7] = count;

        void Walk(DependencyObject parent, Rect visible)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                if (count >= SceneRenderer.Panels || VisualTreeHelper.GetChild(parent, i) is not UIElement child || !child.IsVisible) continue;
                var seen = visible;
                if (child is ScrollContentPresenter) seen.Intersect(child.TransformToVisual(this).TransformBounds(new Rect(child.RenderSize)));
                if (seen.IsEmpty) continue;
                if (child is Border border && border.Background is { } brush && (brush == card || brush == side || brush == hover))
                {
                    var area = child.TransformToVisual(this).TransformBounds(new Rect(child.RenderSize));
                    if (!area.IntersectsWith(seen)) continue;
                    Set(2 + SceneRenderer.Trail * 2 + count, area.Left * scale, area.Top * scale, area.Right * scale, area.Bottom * scale);
                    Set(2 + SceneRenderer.Trail * 2 + SceneRenderer.Panels + count, border.CornerRadius.TopLeft * scale, seen.Top * scale, seen.Bottom * scale, 0);
                    count++;
                }
                Walk(child, seen);
            }
        }
    }

    protected override void OnRender(DrawingContext d)
    {
        var theme = Theme.Current;
        var area = new Rect(RenderSize);
        if (theme.Kind == ThemeKind.Framed) Decor.Background(d, theme, area);
        else if (_shown is not null) d.DrawImage(_image, area);
        else d.DrawRectangle(new SolidColorBrush(theme.Base), null, area);
    }
}
