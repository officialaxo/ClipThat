using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ClipThat.Core;
using ClipThat.Engine.Editing;

namespace ClipThat.App.Editor;

/// <summary>The preview picture. Text, images and hide boxes can be moved and resized right on it.</summary>
internal sealed class StageView : FrameworkElement
{
    private const double Grip = 5;
    private static readonly Pen Frame = Make(Color.FromRgb(0xEC, 0xED, 0xF0), 1.5), Shade = Make(Color.FromArgb(150, 0, 0, 0), 3), Guide = Make(Color.FromRgb(0xF0, 0xB4, 0x5B), 1);

    private readonly D3DImage _image = new();
    private PreviewSurface? _surface;
    private PreviewPicture? _shown;
    private EditPlan _plan = new();
    private EditTimeline? _timeline;
    private long _position;
    private int _selected;
    private List<int> _drawn = [];

    private enum Hold { None, Move, Size, Pan }
    private Hold _hold;
    private Point _from;
    private int _corner;
    private EditItem? _item;
    private EditPiece? _piece;
    private bool _middleX, _middleY;

    public event Action<Pick>? Picked;
    public event Action<EditPlan>? Changed;
    public event Action? Released;
    public event Action? TextWanted;

    public StageView()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        _image.IsFrontBufferAvailableChanged += (_, _) => { _shown = null; };
    }

    private static Pen Make(Color color, double width) { var pen = new Pen(new SolidColorBrush(color), width); pen.Freeze(); return pen; }

    public void Use(PreviewSurface surface) => _surface = surface;

    /// <summary>Shows the player's newest picture.</summary>
    public void Refresh(PreviewPicture? picture)
    {
        if (_surface is null || picture is null || !_image.IsFrontBufferAvailable) return;
        _image.Lock();
        try
        {
            if (picture != _shown)
            {
                var surface = _surface.Open(picture);
                if (surface == 0) return;
                _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface);
                _shown = picture;
                InvalidateVisual();
            }
            _image.AddDirtyRect(new Int32Rect(0, 0, picture.Width, picture.Height));
        }
        finally { _image.Unlock(); }
    }

    /// <summary>Lets go of the picture before its owner closes.</summary>
    public void Forget()
    {
        _image.Lock();
        _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
        _image.Unlock();
        (_shown, _surface) = (null, null);
        InvalidateVisual();
    }

    public void Show(EditPlan plan, EditTimeline timeline, long position, int selected)
    {
        var same = ReferenceEquals(plan, _plan) && selected == _selected;
        (_plan, _timeline, _position, _selected) = (plan, timeline, position, selected);
        // While playing, the picture updates by itself. Only items that come and go need a new drawing.
        var visible = Visible.Select(i => i.Id).ToList();
        if (same && visible.SequenceEqual(_drawn)) return;
        _drawn = visible;
        InvalidateVisual();
    }

    private double Wide => _shown?.Width ?? 16;
    private double Tall => _shown?.Height ?? 9;
    private double Scale => Math.Min(ActualWidth / Wide, ActualHeight / Tall);
    private Rect Fit => new((ActualWidth - Wide * Scale) / 2, (ActualHeight - Tall * Scale) / 2, Wide * Scale, Tall * Scale);

    private IEnumerable<EditItem> Visible => _timeline is null ? [] : _plan.Items.Where(i => i.Kind != EditItemKind.Sound && Composer.Showing(_timeline, i, Math.Min(_position, _timeline.Length - 1)));

    private Rect OnScreen(EditItem item)
    {
        var bounds = ItemArt.Bounds(item, Wide, Tall);
        return new Rect(Fit.Left + bounds.Left * Scale, Fit.Top + bounds.Top * Scale, bounds.Width * Scale, bounds.Height * Scale);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so clicks beside the picture count too
        if (_shown is null) return;
        var fit = Fit;
        drawing.DrawImage(_image, fit);
        drawing.PushClip(new RectangleGeometry(fit));
        drawing.PushTransform(new MatrixTransform(Scale, 0, 0, Scale, fit.Left, fit.Top));
        foreach (var item in Visible) ItemArt.Draw(drawing, item, Wide, Tall);
        drawing.Pop();
        if (_middleX) drawing.DrawLine(Guide, new Point(fit.Left + fit.Width / 2, fit.Top), new Point(fit.Left + fit.Width / 2, fit.Bottom));
        if (_middleY) drawing.DrawLine(Guide, new Point(fit.Left, fit.Top + fit.Height / 2), new Point(fit.Right, fit.Top + fit.Height / 2));
        drawing.Pop();

        if (Visible.FirstOrDefault(i => i.Id == _selected) is not { } selected) return;
        var box = OnScreen(selected);
        drawing.DrawRectangle(null, Shade, box);
        drawing.DrawRectangle(null, Frame, box);
        foreach (var corner in Corners(box)) drawing.DrawEllipse(Frame.Brush, Shade, corner, Grip, Grip);
    }

    private static Point[] Corners(Rect box) => [box.TopLeft, box.TopRight, box.BottomRight, box.BottomLeft];

    private int CornerAt(Point at) => Visible.FirstOrDefault(i => i.Id == _selected) is { } item
        ? Array.FindIndex(Corners(OnScreen(item)), c => (c - at).Length <= Grip + 5) : -1;

    private EditPiece? PieceHere => _timeline?.Parts[_timeline.IndexAt(_position)].Piece;
    private bool CanPan => PieceHere is { } piece && (piece.Zoom > 1.001 || _plan.Vertical);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_timeline is null || _shown is null) return;
        _from = e.GetPosition(this);
        _corner = CornerAt(_from);
        var hit = _corner >= 0 ? Visible.First(i => i.Id == _selected) : Visible.LastOrDefault(i => OnScreen(i).Contains(_from));
        if (hit is not null)
        {
            _item = hit;
            _hold = _corner >= 0 ? Hold.Size : Hold.Move;
            Picked?.Invoke(new Pick(PickKind.Item, hit.Id));
            if (e.ClickCount == 2 && hit.Kind == EditItemKind.Text) { _hold = Hold.None; TextWanted?.Invoke(); e.Handled = true; return; }
        }
        else if (Fit.Contains(_from) && PieceHere is { } piece)
        {
            Picked?.Invoke(new Pick(PickKind.Piece, piece.Id));
            if (CanPan) (_hold, _piece) = (Hold.Pan, piece);
        }
        else Picked?.Invoke(default);
        if (_hold != Hold.None) CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_hold == Hold.None)
        {
            var corner = CornerAt(at);
            Cursor = corner >= 0 ? corner % 2 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW
                : Visible.Any(i => OnScreen(i).Contains(at)) || (CanPan && Fit.Contains(at)) ? Cursors.SizeAll : null;
            return;
        }
        var fit = Fit;
        double dx = (at.X - _from.X) / fit.Width, dy = (at.Y - _from.Y) / fit.Height;
        switch (_hold)
        {
            case Hold.Move:
                double x = Math.Clamp(_item!.X + dx, 0, 1), y = Math.Clamp(_item.Y + dy, 0, 1);
                (_middleX, _middleY) = (Math.Abs(x - 0.5) * fit.Width < 6, Math.Abs(y - 0.5) * fit.Height < 6);
                Changed?.Invoke(_plan.With(_item with { X = _middleX ? 0.5 : x, Y = _middleY ? 0.5 : y }));
                break;
            case Hold.Size when _item!.Kind == EditItemKind.Hide:
                double left = _item.X - _item.Width / 2, top = _item.Y - _item.Height / 2, right = left + _item.Width, bottom = top + _item.Height;
                if (_corner is 0 or 3) left = Math.Clamp(left + dx, 0, right - 0.02); else right = Math.Clamp(right + dx, left + 0.02, 1);
                if (_corner is 0 or 1) top = Math.Clamp(top + dy, 0, bottom - 0.02); else bottom = Math.Clamp(bottom + dy, top + 0.02, 1);
                Changed?.Invoke(_plan.With(_item with { X = (left + right) / 2, Y = (top + bottom) / 2, Width = right - left, Height = bottom - top }));
                break;
            case Hold.Size:
                var middle = new Point(fit.Left + _item!.X * fit.Width, fit.Top + _item.Y * fit.Height);
                var factor = (at - middle).Length / Math.Max(1, (_from - middle).Length);
                Changed?.Invoke(_plan.With(_item.Kind == EditItemKind.Text ? _item with { Height = Math.Clamp(_item.Height * factor, 0.02, 0.6) } : _item with { Width = Math.Clamp(_item.Width * factor, 0.03, 2) }));
                break;
            case Hold.Pan:
                // The picture follows the mouse, so the visible part moves the other way.
                var part = _plan.Visible(_piece!, _wide, _tall);
                Changed?.Invoke(_plan.With(_piece! with
                {
                    X = Math.Clamp(part.Left + part.Width / 2 - dx * part.Width, part.Width / 2, 1 - part.Width / 2),
                    Y = Math.Clamp(part.Top + part.Height / 2 - dy * part.Height, part.Height / 2, 1 - part.Height / 2),
                }));
                break;
        }
    }

    private int _wide = 16, _tall = 9;

    /// <summary>The size of the clip before editing.</summary>
    public void SetOriginal(int width, int height) => (_wide, _tall) = (width, height);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_hold == Hold.None) return;
        (_hold, _middleX, _middleY) = (Hold.None, false, false);
        InvalidateVisual();
        Released?.Invoke();
    }
}
