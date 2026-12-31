using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClipThat.Core;

namespace ClipThat.App.Editor;

internal enum PickKind { None, Piece, Item, Transition, Ending }

/// <summary>What is selected. A transition has the id of the part it leads into.</summary>
internal readonly record struct Pick(PickKind Kind, int Id = 0);

/// <summary>The clip from left to right, with everything placed on it below.</summary>
internal sealed class TimelineView : FrameworkElement
{
    private const double Side = 16, Ruler = 22, ClipTop = 26, ClipHeight = 58, LanesTop = 94, Lane = 26, LaneStep = 30, Edge = 7, Marker = 9;
    private static readonly Brush Dim = Make("#99000000");
    private static Brush Card => Themes.Theme.Brush("Card");
    private static Brush Line => Themes.Theme.Brush("Line");
    private static Brush Text => Themes.Theme.Brush("Text");
    private static Brush Muted => Themes.Theme.Brush("Muted");
    private static Brush Dark => Themes.Theme.Brush("Popup");
    private static Brush Bar => Themes.Theme.Brush("Bar");
    private static readonly Dictionary<EditItemKind, Brush> Colors = new()
    { [EditItemKind.Text] = Make("#2F4A73"), [EditItemKind.Image] = Make("#2F5F4A"), [EditItemKind.Hide] = Make("#4A4C54"), [EditItemKind.Sound] = Make("#5A3F73") };
    private static readonly Typeface Face = new("Segoe UI"), Icons = new("Segoe MDL2 Assets");

    private EditPlan _plan = new();
    private EditTimeline? _timeline;
    private long _length, _fit = 1, _position;
    private Pick _selected;
    private ImageSource?[] _strip = [];
    private double _shape = 16 / 9.0, _zoom = 1, _scroll, _shift;
    private Dictionary<int, int> _lanes = [];

    private enum Hold { None, Scrub, Scroll, PieceLeft, PieceRight, ItemLeft, ItemRight, ItemMove, RangeFrom, RangeTo }
    private Hold _hold;
    private double _from, _scrollFrom;
    private EditPiece? _piece;
    private EditItem? _item;
    private EditTimeline? _before;

    public event Action<long>? Sought;
    public event Action<Pick>? Picked;
    /// <summary>The new plan, and the moment to show while it is being changed.</summary>
    public event Action<EditPlan, long?>? Changed;
    public event Action? Released;

    public const long ShortestRange = EditPlan.Second / 2;

    /// <summary>Bookmarks, in the original clip.</summary>
    public IReadOnlyList<long> Marks { get; set; } = [];

    /// <summary>The part chosen for a new clip, in the original clip.</summary>
    public (long From, long To)? Range { get; private set; }
    public event Action<long, long>? RangeMoved;

    public void SetRange((long From, long To)? range) { Range = range; InvalidateVisual(); }

    /// <summary>How long a sound file is, so it can't be stretched past its end.</summary>
    public Func<string, long> SoundLength { get; set; } = _ => long.MaxValue / 4;

    private static Brush Make(string color) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush; }

    // Drawn apart from the rest, so playing only has to move it.
    private readonly DrawingVisual _head = new();
    private double _headHeight;

    public TimelineView()
    {
        ClipToBounds = true;
        AddVisualChild(_head);
        Loaded += (_, _) => Themes.Theme.Changed += Recolor;
        Unloaded += (_, _) => Themes.Theme.Changed -= Recolor;
    }

    private void Recolor() { _headHeight = 0; InvalidateVisual(); }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _head;

    private void PlaceHead()
    {
        if (_headHeight != ActualHeight)
        {
            _headHeight = ActualHeight;
            using var d = _head.RenderOpen();
            d.DrawRectangle(Text, null, new Rect(-1, 6, 2, Math.Max(0, ActualHeight - 10)));
            d.DrawEllipse(Text, null, new Point(0, 8), 5, 5);
        }
        _head.Offset = new Vector(_timeline is null ? -100 : Math.Round(X(_position)), 0);
    }

    public void Start(long length, double shape, int pictures) => (_length, _shape, _strip) = (length, shape, new ImageSource?[pictures]);
    public void SetPicture(int index, ImageSource picture) { _strip[index] = picture; InvalidateVisual(); }

    public void Show(EditPlan plan, EditTimeline timeline, Pick selected)
    {
        (_plan, _timeline, _selected) = (plan, timeline, selected);
        if (_hold == Hold.None) _fit = Math.Max(1, timeline.Length);
        Arrange();
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void MoveTo(long position, bool follow)
    {
        if (position == _position) return;
        _position = position;
        if (follow && _hold == Hold.None && _zoom > 1 && (X(position) < Side || X(position) > ActualWidth - Side)) Scroll(_scroll + X(position) - Side * 3);
        PlaceHead();
    }

    public void ZoomBy(double factor, double? at = null)
    {
        var x = at ?? Math.Clamp(X(_position), 0, ActualWidth);
        var time = Time(x);
        _zoom = Math.Clamp(_zoom * factor, 1, Math.Max(1, _fit / (double)EditPlan.Second));
        Scroll(_scroll + X(time) - x);
        InvalidateVisual();
    }

    private double PerTick => Math.Max(1, ActualWidth - 2 * Side) * _zoom / _fit;
    private double X(long time) => Side + time * PerTick - _scroll + _shift;
    private long Time(double x) => (long)((x - Side + _scroll - _shift) / PerTick);
    private double MostScroll => Math.Max(0, (ActualWidth - 2 * Side) * (_zoom - 1));
    private void Scroll(double to) { _scroll = Math.Clamp(to, 0, MostScroll); InvalidateVisual(); }

    /// <summary>Things shown at the same time go on separate rows, sounds last.</summary>
    private void Arrange()
    {
        _lanes = [];
        var ends = new List<long>();
        foreach (var sounds in new[] { false, true })
        {
            var first = ends.Count;
            foreach (var item in _plan.Items.Where(i => i.Kind == EditItemKind.Sound == sounds).OrderBy(i => i.Start).ThenBy(i => i.Id))
            {
                var (start, end) = _timeline!.Span(item);
                var lane = ends.FindIndex(first, e => e <= start);
                if (lane < 0) { lane = ends.Count; ends.Add(0); }
                ends[lane] = end;
                _lanes[item.Id] = lane;
            }
        }
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 600 : available.Width, LanesTop + (_lanes.Count == 0 ? 0 : _lanes.Values.Max() + 1) * LaneStep + 12);

    protected override void OnRender(DrawingContext d)
    {
        d.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_timeline is null || ActualWidth < 50) return;
        DrawRuler(d);
        for (var i = 0; i < _timeline.Parts.Count; i++) DrawPart(d, _timeline.Parts[i]);
        foreach (var (at, pick, kind) in Markers()) DrawMarker(d, at, pick, kind);
        foreach (var item in _plan.Items) DrawItem(d, item);
        DrawRange(d);
        foreach (var mark in ShownMarks()) DrawMark(d, Math.Round(X(_timeline.ToOutput(mark))));

        PlaceHead();
        if (_zoom > 1.01)
        {
            var width = ActualWidth - 2 * Side;
            d.DrawRoundedRectangle(Bar, null, new Rect(Side + _scroll / _zoom, ActualHeight - 6, Math.Max(20, width / _zoom), 5), 2.5, 2.5);
        }
    }

    private void DrawRuler(DrawingContext d)
    {
        double[] steps = [0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800];
        var step = steps.FirstOrDefault(s => s * EditPlan.Second * PerTick > 64, 3600);
        for (var s = Math.Floor(Math.Max(0, Time(0)) / (double)EditPlan.Second / step) * step; ; s += step)
        {
            var time = (long)(s * EditPlan.Second);
            var x = X(time);
            if (time > _timeline!.Length || x > ActualWidth) break;
            d.DrawText(Label(Clock(time, step < 1), 11, Muted), new Point(x + 4, 2));
            d.DrawRectangle(Line, null, new Rect(Math.Round(x), 4, 1, Ruler - 6));
        }
    }

    /// <summary>Bookmarks in parts that were cut out are left out.</summary>
    private IEnumerable<long> ShownMarks() => Marks.Where(m => _plan.Pieces.Any(p => m >= p.Start && m <= p.End));

    private static void DrawMark(DrawingContext d, double x)
    {
        d.PushTransform(new TranslateTransform(x, 0));
        d.DrawGeometry(Themes.Theme.Brush("Accent"), new Pen(Dark, 1), Geometry.Parse("M-5,5 L5,5 L5,21 L0,16 L-5,21 Z"));
        d.Pop();
    }

    private void DrawRange(DrawingContext d)
    {
        if (Range is not var (from, to)) return;
        double left = X(_timeline!.ToOutput(from)), right = X(_timeline.ToOutput(to)), start = X(0), end = X(_timeline.Length);
        var accent = Themes.Theme.Brush("Accent");
        if (left > start) d.DrawRectangle(Dim, null, new Rect(start, ClipTop, left - start, ClipHeight));
        if (right < end) d.DrawRectangle(Dim, null, new Rect(right, ClipTop, end - right, ClipHeight));
        d.DrawRectangle(accent, null, new Rect(left, ClipTop - 3, Math.Max(1, right - left), 3));
        d.DrawRectangle(accent, null, new Rect(left - 2, ClipTop - 3, 4, ClipHeight + 6));
        d.DrawRectangle(accent, null, new Rect(right - 2, ClipTop - 3, 4, ClipHeight + 6));
    }

    public static string Clock(long time, bool tenths)
    {
        var span = TimeSpan.FromTicks(time);
        var text = span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span:mm\\:ss}" : $"{span.Minutes}:{span.Seconds:00}";
        return tenths ? $"{text}.{span.Milliseconds / 100}" : text;
    }

    private Rect AreaOf(EditTimeline.Part part) => new(X(part.Start) + 1, ClipTop, Math.Max(2, (part.End - part.Start) * PerTick - 2), ClipHeight);

    private void DrawPart(DrawingContext d, EditTimeline.Part part)
    {
        var area = AreaOf(part);
        if (area.Right < 0 || area.Left > ActualWidth) return;
        d.PushClip(new RectangleGeometry(area, 6, 6));
        d.DrawRectangle(Card, null, area);
        var tile = Math.Max(20, ClipHeight * _shape);
        for (var x = area.Left + Math.Max(0, Math.Floor(-area.Left / tile)) * tile; x < Math.Min(area.Right, ActualWidth); x += tile)
        {
            var source = part.ToSource(part.Start + (long)((x + tile / 2 - area.Left) / PerTick));
            if (_strip.Length > 0 && _strip[(int)Math.Clamp(source * _strip.Length / Math.Max(1, _length), 0, _strip.Length - 1)] is { } picture)
                d.DrawImage(picture, new Rect(x, ClipTop, tile + 0.5, ClipHeight));
        }
        var notes = part.Piece.Speed == 1 ? "" : $"{part.Piece.Speed:0.##}x";
        var left = area.Left + 6;
        if (part.Piece.Volume <= 0) { Note(Label("\uE74F", 12, Brushes.White, Icons)); }
        if (notes != "") Note(Label(notes, 12, Brushes.White));
        d.Pop();
        if (_selected == new Pick(PickKind.Piece, part.Piece.Id)) d.DrawRoundedRectangle(null, new Pen(Text, 2), area, 6, 6);

        void Note(FormattedText text)
        {
            if (left + text.Width + 10 > area.Right) return;
            d.DrawRoundedRectangle(Dim, null, new Rect(left, ClipTop + 5, text.Width + 10, 20), 4, 4);
            d.DrawText(text, new Point(left + 5, ClipTop + 15 - text.Height / 2));
            left += text.Width + 14;
        }
    }

    private IEnumerable<(double At, Pick Pick, TransitionKind Kind)> Markers()
    {
        foreach (var part in _timeline!.Parts)
            yield return (X(part.Start) + (part.Overlaps ? part.In * PerTick / 2 : 0), new Pick(PickKind.Transition, part.Piece.Id), part.Piece.Transition);
        yield return (X(_timeline.Length), new Pick(PickKind.Ending), _plan.Ending);
    }

    private void DrawMarker(DrawingContext d, double x, Pick pick, TransitionKind kind)
    {
        var y = ClipTop + ClipHeight / 2;
        var on = kind != TransitionKind.None;
        var body = new Rect(x - Marker, y - Marker, Marker * 2, Marker * 2);
        d.DrawRoundedRectangle(on ? Text : Dark, new Pen(_selected == pick ? Text : Bar, _selected == pick ? 2 : 1), body, 5, 5);
        var shape = Geometry.Parse("M-5,-4 L0,0 L-5,4 Z M5,-4 L0,0 L5,4 Z");
        d.PushTransform(new TranslateTransform(x, y));
        d.DrawGeometry(on ? Dark : Muted, null, shape);
        d.Pop();
        if (on && _selected == pick) d.DrawRoundedRectangle(null, new Pen(Text, 1.5), Rect.Inflate(body, 3, 3), 7, 7);
    }

    private Rect AreaOf(EditItem item)
    {
        var (start, end) = _timeline!.Span(item);
        return end <= start ? Rect.Empty : new Rect(X(start), LanesTop + _lanes[item.Id] * LaneStep, Math.Max(6, (end - start) * PerTick), Lane);
    }

    private void DrawItem(DrawingContext d, EditItem item)
    {
        var area = AreaOf(item);
        if (area.IsEmpty || area.Right < 0 || area.Left > ActualWidth) return;
        d.DrawRoundedRectangle(Colors[item.Kind], _selected == new Pick(PickKind.Item, item.Id) ? new Pen(Text, 2) : null, area, 5, 5);
        var (icon, name) = item.Kind switch
        {
            EditItemKind.Text => ("\uE8D2", item.Text.ReplaceLineEndings(" ")),
            EditItemKind.Image => ("\uEB9F", Path.GetFileName(item.Path)),
            EditItemKind.Sound => ("\uE8D6", Path.GetFileNameWithoutExtension(item.Path)),
            _ => ("\uE80A", "Hide"),
        };
        d.PushClip(new RectangleGeometry(area));
        var left = Math.Max(area.Left, 0) + 8;
        var symbol = Label(icon, 12, Brushes.White, Icons);
        d.DrawText(symbol, new Point(left, area.Top + (Lane - symbol.Height) / 2));
        var label = Label(name, 12, Brushes.White);
        d.DrawText(label, new Point(left + 19, area.Top + (Lane - label.Height) / 2));
        d.Pop();
    }

    private static FormattedText Label(string text, double size, Brush brush, Typeface? face = null) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face ?? Face, size, brush, 1);

    // What is under the mouse, the smallest things first.
    private (Hold Hold, Pick Pick) Under(Point at)
    {
        if (_timeline is null) return default;
        if (_zoom > 1.01 && at.Y >= ActualHeight - 9) return (Hold.Scroll, default);
        if (Range is var (from, to) && at.Y >= ClipTop - 4 && at.Y <= ClipTop + ClipHeight + 3)
        {
            double left = Math.Abs(at.X - X(_timeline.ToOutput(from))), right = Math.Abs(at.X - X(_timeline.ToOutput(to)));
            if (Math.Min(left, right) <= 5) return (left < right ? Hold.RangeFrom : Hold.RangeTo, default);
        }
        if (at.Y < Ruler) return (Hold.Scrub, default);
        foreach (var (x, pick, _) in Markers())
            if (Math.Abs(at.X - x) <= Marker + 1 && Math.Abs(at.Y - ClipTop - ClipHeight / 2) <= Marker + 1) return (Hold.None, pick);
        foreach (var item in _plan.Items.AsEnumerable().Reverse())
        {
            var area = AreaOf(item);
            if (area.IsEmpty || at.Y < area.Top || at.Y > area.Bottom || at.X < area.Left - 3 || at.X > area.Right + 3) continue;
            var edge = Math.Min(Edge, area.Width / 4);
            return (at.X < area.Left + edge ? Hold.ItemLeft : at.X > area.Right - edge ? Hold.ItemRight : Hold.ItemMove, new Pick(PickKind.Item, item.Id));
        }
        if (at.Y < ClipTop || at.Y > ClipTop + ClipHeight) return (Hold.Scrub, default);
        foreach (var part in _timeline.Parts.Reverse())
        {
            var area = AreaOf(part);
            if (at.X < area.Left - 4 || at.X > area.Right + 4) continue;
            var edge = Math.Min(Edge, area.Width / 4);
            return (at.X < area.Left + edge ? Hold.PieceLeft : at.X > area.Right - edge ? Hold.PieceRight : Hold.Scrub, new Pick(PickKind.Piece, part.Piece.Id));
        }
        return (Hold.Scrub, default);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_timeline is null) return;
        var at = e.GetPosition(this);
        (var hold, var pick) = Under(at);
        (_from, _scrollFrom, _before) = (at.X, _scroll, _timeline);
        _piece = _plan.Pieces.FirstOrDefault(p => p.Id == pick.Id);
        _item = _plan.Items.FirstOrDefault(i => i.Id == pick.Id);
        if (hold != Hold.Scroll && at.Y >= Ruler) Picked?.Invoke(pick);
        if (hold == Hold.Scrub && at.Y < Ruler && ShownMarks().Select(m => _timeline.ToOutput(m)).OrderBy(m => Math.Abs(X(m) - at.X)).Cast<long?>().FirstOrDefault() is { } mark && Math.Abs(X(mark) - at.X) <= 7)
        {
            Sought?.Invoke(mark);
            e.Handled = true;
            return; // nothing is held, so an unsteady click stays on the bookmark
        }
        if (hold == Hold.Scrub) Sought?.Invoke(Math.Clamp(Time(at.X), 0, _timeline.Length));
        _hold = hold;
        if (hold != Hold.None) CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_hold == Hold.None)
        {
            Cursor = Under(at) switch
            {
                (Hold.PieceLeft or Hold.PieceRight or Hold.ItemLeft or Hold.ItemRight or Hold.RangeFrom or Hold.RangeTo, _) => Cursors.SizeWE,
                (Hold.None, { Kind: not PickKind.None }) or (Hold.ItemMove, _) => Cursors.Hand,
                _ => null,
            };
            return;
        }
        if (_hold == Hold.Scrub) { Sought?.Invoke(Math.Clamp(Time(at.X), 0, _timeline!.Length)); return; }
        if (_hold == Hold.Scroll) { Scroll(_scrollFrom + (at.X - _from) * _zoom); return; }
        if (_hold is Hold.RangeFrom or Hold.RangeTo && Range is var (from, to))
        {
            var (left, right, length) = (_timeline!.ToOutput(from), _timeline.ToOutput(to), _timeline.Length);
            if (_hold == Hold.RangeFrom) from = _timeline.ToSource(left = Math.Clamp(Time(at.X), 0, Math.Max(0, right - ShortestRange)));
            else to = _timeline.ToSource(right = Math.Clamp(Time(at.X), Math.Min(length, left + ShortestRange), length));
            RangeMoved?.Invoke(from, to);
            Sought?.Invoke(_hold == Hold.RangeFrom ? left : right);
            return;
        }
        if (Math.Abs(at.X - _from) < 3 && _shift == 0 && !_moved) return; // a click with a slightly unsteady hand
        _moved = true;
        var moved = (long)((at.X - _from) / PerTick);
        if (_hold is Hold.PieceLeft or Hold.PieceRight) Trim(moved); else MoveItem(moved);
    }

    private bool _moved;

    private void Trim(long moved)
    {
        var index = _plan.Pieces.FindIndex(p => p.Id == _piece!.Id);
        var shortest = (long)(EditPlan.Shortest * _piece!.Speed);
        var source = (long)(moved * _piece.Speed);
        EditPiece piece;
        if (_hold == Hold.PieceLeft)
        {
            var least = index > 0 ? _plan.Pieces[index - 1].End : 0;
            piece = _piece with { Start = Math.Clamp(_piece.Start + source, least, _piece.End - shortest) };
        }
        else
        {
            var most = index + 1 < _plan.Pieces.Count ? _plan.Pieces[index + 1].Start : _length;
            piece = _piece with { End = Math.Clamp(_piece.End + source, _piece.Start + shortest, most) };
        }
        var plan = _plan.With(piece);
        var timeline = new EditTimeline(plan);
        // Keeps everything to the right still while the left edge is pulled.
        _shift = _hold == Hold.PieceLeft ? (_before!.Length - timeline.Length) * PerTick : 0;
        var part = timeline.Parts[index];
        Changed?.Invoke(plan, _hold == Hold.PieceLeft ? part.Start + part.In : part.End - 1);
    }

    private void MoveItem(long moved)
    {
        var (start, end) = _timeline!.Span(_item!);
        var sound = _item!.Kind == EditItemKind.Sound;
        long wasStart = _before!.ToOutput(_item.Start), wasEnd = sound ? wasStart + _item.Duration : _before.ToOutput(_item.End), shortest = EditPlan.Second / 5, all = _timeline.Length;
        if (_hold == Hold.ItemMove)
        {
            var length = wasEnd - wasStart;
            start = Snap(wasStart + moved);
            if (start == wasStart + moved) start = Snap(wasEnd + moved) - length;
            start = Math.Clamp(start, 0, Math.Max(0, all - (sound ? shortest : length))); // a long song may run past the end
            end = start + length;
        }
        var skip = _item.Skip;
        if (_hold == Hold.ItemLeft)
        {
            var least = sound ? Math.Max(0, wasStart - _item.Skip) : 0;
            start = Math.Clamp(Snap(wasStart + moved), least, Math.Max(least, wasEnd - shortest));
            end = wasEnd;
            if (sound) skip = _item.Skip + start - wasStart;
        }
        if (_hold == Hold.ItemRight)
        {
            start = wasStart;
            var most = sound ? Math.Min(all, wasStart + SoundLength(_item.Path) - _item.Skip) : all;
            end = Math.Clamp(Snap(wasEnd + moved), Math.Min(most, wasStart + shortest), most);
        }
        Changed?.Invoke(_plan.With(_item with { Start = _timeline.ToSource(start), End = end >= all ? _plan.Pieces[^1].End : _timeline.ToSource(end), Skip = skip, Duration = sound ? end - start : 0 }), null);
    }

    /// <summary>Catches on the playhead and on cuts when close to them.</summary>
    private long Snap(long time)
    {
        var near = _timeline!.Parts.Select(p => p.Start).Append(_timeline.Length).Append(_position).MinBy(t => Math.Abs(t - time));
        return Math.Abs(near - time) * PerTick < 7 ? near : time;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_hold == Hold.None) return;
        (_hold, _shift, _moved) = (Hold.None, 0, false);
        _fit = Math.Max(1, _timeline!.Length);
        Scroll(_scroll);
        Released?.Invoke();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) ZoomBy(e.Delta > 0 ? 1.3 : 1 / 1.3, e.GetPosition(this).X);
        else if (_zoom > 1.01) Scroll(_scroll - e.Delta);
        else return;
        e.Handled = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Scroll(_scroll); }
}
