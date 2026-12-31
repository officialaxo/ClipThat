using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipThat.Core;
using ClipThat.Engine.Editing;
using Microsoft.Win32;

namespace ClipThat.App.Editor;

public partial class EditorWindow : AppWindow
{
    private const int Pictures = 40;
    private static readonly double[] Speeds = [0.25, 0.5, 1, 2, 4];
    private static readonly long[] Times = [EditPlan.Second * 3 / 10, EditPlan.Second * 6 / 10, EditPlan.Second * 12 / 10];
    private static readonly string[] Tints = ["#FFFFFF", "#111214", "#FFD84D", "#FF5A5A", "#58C27D", "#4DA3FF", "#C77DFF", "#FF8FC8"];

    private readonly string _path;
    private readonly ClipDetails _clip;
    private readonly PreviewSurface _surface;
    private readonly CancellationTokenSource _closing = new();
    private readonly Stack<EditPlan> _undo = new(), _redo = new();
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, long> _soundLengths = [];
    private readonly Thread _strip;
    private EditPlayer? _player;
    private EditPlan _plan, _saved;
    private EditTimeline _timeline;
    private Pick _pick;
    private string? _gesture;
    private bool _filling;
    private int _drawing;
    private CancellationTokenSource? _saving;

    public string ClipPath => _path;

    /// <summary>The edited clip, once it has been saved.</summary>
    public string? Result { get; private set; }

    /// <summary>A new clip was saved next to the original, which stays.</summary>
    public event Action? Added;

    /// <summary>Set when the original had to be kept too.</summary>
    public string? Problem { get; private set; }

    /// <summary>Fails with an exception when the clip can't be read.</summary>
    public EditorWindow(string path)
    {
        _path = path;
        _clip = ClipDetails.Read(path);
        _plan = _saved = EditDrafts.Load(path, _clip.Length) ?? EditPlan.For(_clip.Length);
        _timeline = new EditTimeline(_plan);
        _surface = new PreviewSurface(new WindowInteropHelper(this).EnsureHandle());
        InitializeComponent();

        foreach (var speed in Speeds) SpeedBox.Items.Add(new ListBoxItem { Content = $"{speed:0.##}x", Padding = new Thickness(0) });
        foreach (var font in ItemArt.Fonts) FontBox.Items.Add(font);
        foreach (var tint in Tints)
        {
            var swatch = new Button { Width = 28, Height = 28, Margin = new Thickness(3), Padding = new Thickness(0), Background = ItemArt.Tint(tint), Tag = tint, BorderThickness = new Thickness(1) };
            swatch.SetResourceReference(BorderBrushProperty, "Track");
            System.Windows.Automation.AutomationProperties.SetName(swatch, $"Color {tint}");
            swatch.Click += (_, _) => EditItem("color", i => i with { Color = tint });
            Swatches.Children.Add(swatch);
        }
        PieceVolume.Content = new VolumeRow("Part volume", v => EditPiece("volume", p => p with { Volume = v }), EndGesture);
        SoundVolume.Content = new VolumeRow("Sound volume", v => EditItem("volume", i => i with { Volume = v }), EndGesture);
        foreach (var sound in _clip.Sounds)
        {
            var name = _clip.Sounds.Count == 1 ? "Volume" : sound.Name;
            Volumes.Children.Add(new TextBlock { Style = (Style)Resources["Name"], Text = name });
            Volumes.Children.Add(new VolumeRow($"{sound.Name} volume", v => Change(_plan with { Volumes = new(_plan.Volumes) { [sound.Name] = v } }, "track " + sound.Name), EndGesture) { Tag = sound.Name });
        }

        Line.Start(_clip.Length, (double)_clip.Width / _clip.Height, Pictures);
        Line.SoundLength = SoundLength;
        Line.Sought += time => { _player?.Play(false); Seek(time); };
        Line.Picked += Choose;
        Line.Changed += (plan, show) => { _player?.Play(false); Change(plan, "timeline", show); };
        Line.Released += EndGesture;
        Line.RangeMoved += (from, to) => { _player?.Play(false); Choose((from, to)); };
        Line.Marks = Mp4.ReadMarks(path);
        Stage.SetOriginal(_clip.Width, _clip.Height);
        Stage.Picked += Choose;
        Stage.Changed += plan => Change(plan, "stage");
        Stage.Released += EndGesture;
        Stage.TextWanted += () => { WordsBox.Focus(); WordsBox.SelectAll(); };
        ZoomBox.Released += EndGesture;
        WordsBox.LostKeyboardFocus += (_, _) => EndGesture();
        _draftTimer.Tick += (_, _) => SaveDraft();
        StartPlayer(0);
        ShowAll();

        var token = _closing.Token;
        _strip = new Thread(() =>
        {
            try { EditExport.Strip(_path, _clip, Pictures, 58, _surface.AdapterId, AddPicture, token); }
            catch (Exception e) when (e is not OutOfMemoryException) { } // the timeline works without pictures
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        _strip.Start();
    }

    /// <summary>Opens in the middle of another window, but not tied to it, so either can be in front.</summary>
    public void OpenOver(Window window)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = window.WindowState == WindowState.Maximized ? window.RestoreBounds : new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        Left = area.Left + (area.Width - Width) / 2;
        Top = Math.Max(area.Top, area.Top + (area.Height - Height) / 2);
    }

    private void AddPicture(int index, int width, byte[] pixels)
    {
        var picture = BitmapSource.Create(width, pixels.Length / width / 4, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        picture.Freeze();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Line.SetPicture(index, picture));
    }

    // ---- Playing ----

    private void StartPlayer(long position)
    {
        Stage.Use(_surface);
        _player = new EditPlayer(_path, _clip, _plan, _surface.AdapterId, () =>
        {
            if (Interlocked.Exchange(ref _drawing, 1) == 0) Dispatcher.BeginInvoke(DispatcherPriority.Render, OnDrawn);
        }, problem => Dispatcher.BeginInvoke(() => Notice.Text = problem));
        if (position > 0) _player.Seek(position);
    }

    private void OnDrawn()
    {
        Interlocked.Exchange(ref _drawing, 0);
        if (_player is null) return;
        Stage.Refresh(_player.Picture);
        ShowPosition();
    }

    private long Position => _player?.Position ?? 0;

    private void ShowPosition()
    {
        var (position, playing) = (Position, _player?.Playing == true);
        Line.MoveTo(position, follow: playing);
        Stage.Show(_plan, _timeline, position, _pick.Kind == PickKind.Item ? _pick.Id : 0);
        TimeText.Text = $"{TimelineView.Clock(position, true)} / {TimelineView.Clock(_timeline.Length, true)}";
        if ((bool)GetValue(Themes.Backdrop.HoldProperty) != playing) SetValue(Themes.Backdrop.HoldProperty, playing); // the clip gets the graphics card to itself
        PlayButton.Content = playing ? "\uE769" : "\uE768";
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, playing ? "Pause" : "Play");
    }

    private void Seek(long time) { _player?.Seek(time); ShowPosition(); }
    private void OnPlay(object sender, RoutedEventArgs e) => TogglePlay();
    private void TogglePlay() { _player?.Play(!_player.Playing); ShowPosition(); }

    // ---- Changing ----

    /// <param name="gesture">Changes with the same name in a row, such as one drag, are undone together.</param>
    private void Change(EditPlan plan, string? gesture = null, long? show = null)
    {
        if (gesture is null || gesture != _gesture) { _undo.Push(_plan); _redo.Clear(); }
        _gesture = gesture;
        // Stays on the same moment of the original when the length changes.
        var position = show ?? (plan.Pieces.SequenceEqual(_plan.Pieces) ? Position : new EditTimeline(plan).ToOutput(_timeline.ToSource(Position)));
        Use(plan, position);
    }

    private void Use(EditPlan plan, long position)
    {
        _plan = plan;
        _timeline = new EditTimeline(plan);
        var exists = _pick.Kind switch
        {
            PickKind.Piece or PickKind.Transition => plan.Pieces.Any(p => p.Id == _pick.Id),
            PickKind.Item => plan.Items.Any(i => i.Id == _pick.Id),
            _ => true,
        };
        if (!exists) _pick = default;
        _player?.Show(plan, position);
        _draftTimer.Stop();
        _draftTimer.Start();
        ShowAll();
    }

    private void EndGesture() => _gesture = null;

    private void EditPiece(string gesture, Func<EditPiece, EditPiece> edit)
    {
        if (_filling || _pick.Kind != PickKind.Piece) return;
        var piece = _plan.Pieces.First(p => p.Id == _pick.Id);
        var changed = edit(piece);
        if (changed != piece) Change(_plan.With(changed), $"piece {gesture} {piece.Id}");
    }

    private void EditItem(string gesture, Func<EditItem, EditItem> edit)
    {
        if (_filling || _pick.Kind != PickKind.Item) return;
        var item = _plan.Items.First(i => i.Id == _pick.Id);
        var changed = edit(item);
        if (changed != item) Change(_plan.With(changed), $"item {gesture} {item.Id}");
    }

    private void OnUndo(object sender, RoutedEventArgs e) => Step(_undo, _redo);
    private void OnRedo(object sender, RoutedEventArgs e) => Step(_redo, _undo);

    private void Step(Stack<EditPlan> from, Stack<EditPlan> to)
    {
        if (from.Count == 0) return;
        to.Push(_plan);
        _gesture = null;
        var plan = from.Pop();
        Use(plan, new EditTimeline(plan).ToOutput(_timeline.ToSource(Position)));
    }

    private void OnReset(object sender, RoutedEventArgs e) => Change(EditPlan.For(_clip.Length), show: 0);

    private void OnSplit(object sender, RoutedEventArgs e) => Split();

    private void Split()
    {
        var at = _timeline.ToSource(Position);
        if (_plan.Split(at) is not { } plan) return;
        var position = Position;
        Change(plan, show: position);
        Choose(new Pick(PickKind.Piece, plan.Pieces.First(p => p.Start == at).Id));
    }

    private void OnDelete(object sender, RoutedEventArgs e) => DeletePicked();

    private void DeletePicked()
    {
        if (_pick.Kind == PickKind.Item) Change(_plan with { Items = _plan.Items.Where(i => i.Id != _pick.Id).ToList() });
        else if (_pick.Kind == PickKind.Piece && _plan.RemovePiece(_pick.Id) is { } plan)
        {
            var at = _timeline.Parts.First(p => p.Piece.Id == _pick.Id).Start;
            Change(plan, show: Math.Min(at, new EditTimeline(plan).Length));
        }
    }

    // ---- Choosing a part for a new clip ----

    private void OnSetStart(object sender, RoutedEventArgs e) => SetEdge(start: true);
    private void OnSetEnd(object sender, RoutedEventArgs e) => SetEdge(start: false);
    private void OnClearRange(object sender, RoutedEventArgs e) => Choose(null);

    /// <summary>One edge on its own reaches to the start or end of the clip, and so does the other edge when they would cross.</summary>
    private void SetEdge(bool start)
    {
        // Worked out in the edited clip, so parts that were cut out don't count.
        var (length, shortest) = (_timeline.Length, TimelineView.ShortestRange);
        var (from, to) = Line.Range is var (a, b) ? (_timeline.ToOutput(a), _timeline.ToOutput(b)) : (0, length);
        if (start) from = Math.Max(0, Math.Min(Position, length - shortest)); else to = Math.Min(length, Math.Max(Position, shortest));
        if (to - from < shortest) (from, to) = start ? (from, length) : (0, to);
        Choose((_timeline.ToSource(from), _timeline.ToSource(to)));
    }

    private void Choose((long, long)? range)
    {
        Notice.Text = "";
        Line.SetRange(range);
        ShowAll();
    }

    // ---- Adding ----

    private void Add(EditItem item, long length)
    {
        var start = Math.Min(Position, Math.Max(0, _timeline.Length - Math.Min(length, EditPlan.Second)));
        var end = start + length;
        item = item with { Id = _plan.NextId, Duration = length, Start = _timeline.ToSource(start), End = end >= _timeline.Length ? _plan.Pieces[^1].End : _timeline.ToSource(end) };
        Change(_plan with { Items = [.. _plan.Items, item] }, show: start);
        Choose(new Pick(PickKind.Item, item.Id));
    }

    private void OnAddText(object sender, RoutedEventArgs e)
    {
        _player?.Play(false);
        Add(new EditItem { Kind = EditItemKind.Text, Text = "Text", Y = 0.8 }, 3 * EditPlan.Second);
        WordsBox.Focus();
        WordsBox.SelectAll();
    }

    private void OnAddHide(object sender, RoutedEventArgs e)
    {
        _player?.Play(false);
        Add(new EditItem { Kind = EditItemKind.Hide, Width = 0.25, Height = 0.15 }, 3 * EditPlan.Second);
    }

    private void OnAddImage(object sender, RoutedEventArgs e)
    {
        _player?.Play(false);
        var dialog = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp" };
        if (dialog.ShowDialog(this) != true) return;
        if (ItemArt.Image(dialog.FileName) is not { } image) { Notice.Text = "That image can't be opened."; return; }
        Notice.Text = "";
        var (width, height) = _plan.Size(_clip.Width, _clip.Height);
        Add(new EditItem { Kind = EditItemKind.Image, Path = dialog.FileName, Width = Math.Min(0.35, 0.6 * height / width * image.PixelWidth / image.PixelHeight) }, 3 * EditPlan.Second);
    }

    private void OnAddSound(object sender, RoutedEventArgs e)
    {
        _player?.Play(false);
        var dialog = new OpenFileDialog { Filter = "Sounds|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.wma;*.mp4" };
        if (dialog.ShowDialog(this) != true) return;
        var length = SoundLength(dialog.FileName);
        if (length <= 0) { Notice.Text = "That sound can't be opened."; return; }
        Notice.Text = "";
        Add(new EditItem { Kind = EditItemKind.Sound, Path = dialog.FileName }, length);
    }

    private long SoundLength(string file)
    {
        if (_soundLengths.TryGetValue(file, out var length)) return length;
        try { length = SoundReader.LengthOf(file); }
        catch (Exception e) when (e is Engine.Recording.MediaException) { length = 0; }
        return _soundLengths[file] = length;
    }

    // ---- The panel on the right ----

    private void Choose(Pick pick)
    {
        if (pick == _pick) return;
        EndGesture();
        _pick = pick;
        ShowAll();
    }

    private void ShowAll()
    {
        Line.Show(_plan, _timeline, _pick);
        ShowPosition();
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
        var changed = _undo.Count > 0 || !ReferenceEquals(_plan, _saved) || _plan.ToJson() != EditPlan.For(_clip.Length).ToJson();
        var range = Line.Range;
        SaveButton.IsEnabled = changed && range is null; // with a start and end chosen, only a new clip makes sense
        SaveNewButton.IsEnabled = changed || range is not null;
        RangeText.Text = range is var (from, to) ? $"{TimelineView.Clock(_timeline.ToOutput(to) - _timeline.ToOutput(from), true)} chosen" : "";
        RangeClear.Visibility = range is null ? Visibility.Collapsed : Visibility.Visible;

        _filling = true;
        var item = _pick.Kind == PickKind.Item ? _plan.Items.First(i => i.Id == _pick.Id) : null;
        var piece = _pick.Kind is PickKind.Piece or PickKind.Transition ? _plan.Pieces.First(p => p.Id == _pick.Id) : null;
        Heading.Text = _pick.Kind switch
        {
            PickKind.Piece => "Part",
            PickKind.Transition or PickKind.Ending => "Transition",
            PickKind.Item => item!.Kind.ToString(),
            _ => "Clip",
        };
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        ClipPanel.Visibility = If(_pick.Kind == PickKind.None);
        PiecePanel.Visibility = If(_pick.Kind == PickKind.Piece);
        TransitionPanel.Visibility = If(_pick.Kind is PickKind.Transition or PickKind.Ending);
        TextPanel.Visibility = If(item?.Kind == EditItemKind.Text);
        SoundPanel.Visibility = If(item?.Kind == EditItemKind.Sound);
        DeleteButton.Visibility = If(item is not null || (_pick.Kind == PickKind.Piece && _plan.Pieces.Count > 1));

        if (_pick.Kind == PickKind.None)
        {
            ShapeBox.SelectedIndex = _plan.Vertical ? 1 : 0;
            foreach (var row in Volumes.Children.OfType<VolumeRow>()) row.Show(_plan.Volumes.GetValueOrDefault((string)row.Tag, 1));
            ResetButton.IsEnabled = changed;
        }
        if (_pick.Kind == PickKind.Piece)
        {
            ((VolumeRow)PieceVolume.Content).Show(piece!.Volume);
            SpeedBox.SelectedIndex = Array.IndexOf(Speeds, piece.Speed);
            ZoomBox.Value = piece.Zoom;
            ZoomText.Text = $"{piece.Zoom:0.0}x";
        }
        if (_pick.Kind is PickKind.Transition or PickKind.Ending)
        {
            var between = _pick.Kind == PickKind.Transition && _plan.Pieces[0].Id != _pick.Id;
            var kinds = between ? Between : AtEdge;
            if (!ReferenceEquals(TransitionBox.Tag, kinds)) { TransitionBox.Tag = kinds; TransitionBox.ItemsSource = kinds.Select(k => k.Name).ToList(); }
            var (kind, time) = piece is null ? (_plan.Ending, _plan.EndingTime) : (piece.Transition, piece.TransitionTime);
            TransitionBox.SelectedIndex = Array.FindIndex(kinds, k => k.Kind == kind);
            TransitionTime.Visibility = If(kind != TransitionKind.None);
            TimeBox.SelectedIndex = Array.IndexOf(Times, Times.MinBy(t => Math.Abs(t - time)));
        }
        if (item?.Kind == EditItemKind.Text)
        {
            if (WordsBox.Text != item.Text) WordsBox.Text = item.Text;
            FontBox.SelectedItem = item.Font;
            LookBox.SelectedIndex = (int)item.Look;
            foreach (Button swatch in Swatches.Children) swatch.Content = (string)swatch.Tag == item.Color ? new TextBlock { Text = "\uE73E", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13, Foreground = (string)swatch.Tag == "#111214" ? Brushes.White : Brushes.Black } : null;
        }
        if (item?.Kind == EditItemKind.Sound)
        {
            SoundName.Text = Path.GetFileName(item.Path);
            ((VolumeRow)SoundVolume.Content).Show(item.Volume);
        }
        _filling = false;
    }

    private static readonly (string Name, TransitionKind Kind)[] Between =
        [("None", TransitionKind.None), ("Fade", TransitionKind.Fade), ("Slide", TransitionKind.Slide), ("Through black", TransitionKind.Black), ("Through white", TransitionKind.White)];
    private static readonly (string Name, TransitionKind Kind)[] AtEdge =
        [("None", TransitionKind.None), ("Black", TransitionKind.Black), ("White", TransitionKind.White)];

    private void OnShape(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && ShapeBox.SelectedIndex >= 0) Change(_plan with { Vertical = ShapeBox.SelectedIndex == 1 });
    }

    private void OnSpeed(object sender, SelectionChangedEventArgs e) { if (SpeedBox.SelectedIndex >= 0) EditPiece("speed", p => p with { Speed = Speeds[SpeedBox.SelectedIndex] }); }
    private void OnZoom(object sender, RoutedPropertyChangedEventArgs<double> e) => EditPiece("zoom", p => p with { Zoom = Math.Round(ZoomBox.Value, 2) });
    private void OnWords(object sender, TextChangedEventArgs e) => EditItem("words", i => i with { Text = WordsBox.Text });
    private void OnFont(object sender, SelectionChangedEventArgs e) { if (FontBox.SelectedItem is string font) EditItem("font", i => i with { Font = font }); }
    private void OnLook(object sender, SelectionChangedEventArgs e) { if (LookBox.SelectedIndex >= 0) EditItem("look", i => i with { Look = (TextLook)LookBox.SelectedIndex }); }

    private void OnTransition(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || TransitionBox.SelectedIndex < 0) return;
        SetTransition((((string Name, TransitionKind Kind)[])TransitionBox.Tag)[TransitionBox.SelectedIndex].Kind, null);
    }

    private void OnTransitionTime(object sender, SelectionChangedEventArgs e) { if (!_filling && TimeBox.SelectedIndex >= 0) SetTransition(null, Times[TimeBox.SelectedIndex]); }

    /// <summary>Changes it, then plays across it so the result is seen right away.</summary>
    private void SetTransition(TransitionKind? kind, long? time)
    {
        EditPlan plan;
        if (_pick.Kind == PickKind.Ending) plan = _plan with { Ending = kind ?? _plan.Ending, EndingTime = time ?? _plan.EndingTime };
        else
        {
            var piece = _plan.Pieces.First(p => p.Id == _pick.Id);
            plan = _plan.With(piece with { Transition = kind ?? piece.Transition, TransitionTime = time ?? piece.TransitionTime });
        }
        var timeline = new EditTimeline(plan);
        var at = _pick.Kind == PickKind.Ending ? timeline.Length - plan.EndingTime : timeline.Parts.First(p => p.Piece.Id == _pick.Id).Start;
        Change(plan, show: Math.Max(0, at - EditPlan.Second * 7 / 10));
        _player?.Play(true);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => Line.ZoomBy(1.6);
    private void OnZoomOut(object sender, RoutedEventArgs e) => Line.ZoomBy(1 / 1.6);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_saving is not null || Keyboard.FocusedElement is TextBox or ComboBoxItem || FontBox.IsDropDownOpen) return;
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        if (!control && Keyboard.Modifiers != ModifierKeys.None && !(e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))) return;
        var step = EditPlan.Second / _clip.Fps;
        switch (e.Key)
        {
            case Key.Space when !control: TogglePlay(); break;
            case Key.S when !control: Split(); break;
            case Key.I when !control: SetEdge(start: true); break;
            case Key.O when !control: SetEdge(start: false); break;
            case Key.Delete: DeletePicked(); break;
            case Key.Z when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): Step(_redo, _undo); break;
            case Key.Z when control: Step(_undo, _redo); break;
            case Key.Y when control: Step(_redo, _undo); break;
            case Key.Left when Keyboard.FocusedElement is not (Slider or ListBoxItem): _player?.Play(false); Seek(Position - step); break;
            case Key.Right when Keyboard.FocusedElement is not (Slider or ListBoxItem): _player?.Play(false); Seek(Position + step); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- Saving ----

    private void SaveDraft()
    {
        _draftTimer.Stop();
        if (ReferenceEquals(_plan, _saved)) return;
        try
        {
            if (_plan.ToJson() == EditPlan.For(_clip.Length).ToJson()) EditDrafts.Delete(_path);
            else EditDrafts.Save(_path, _plan);
            _saved = _plan;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice.Text = "This edit can't be kept as a draft right now."; }
    }

    private void OnSave(object sender, RoutedEventArgs e) => Save(asNew: false);
    private void OnSaveNew(object sender, RoutedEventArgs e) => Save(asNew: true);

    private void Tell(string text, bool good = false)
    {
        Notice.Text = text;
        Notice.SetResourceReference(TextBlock.ForegroundProperty, good ? "Good" : "Warning");
    }

    private async void Save(bool asNew)
    {
        SaveDraft();
        var position = Position;
        var plan = _plan;
        if (asNew && Line.Range is var (from, to))
        {
            if (plan.Cut(from, to) is not { } part) { Tell("Everything between the start and the end was cut out."); return; }
            plan = part;
        }
        var (width, height) = plan.Size(_clip.Width, _clip.Height);
        var art = plan.Items.Where(i => i.Kind is EditItemKind.Text or EditItemKind.Image).Select(i => ItemArt.Render(i, width, height)).OfType<EditArt>().ToList();
        Notice.Text = "";
        Workspace.IsEnabled = false;
        SavingText.Text = "Saving";
        SavingBar.Value = 0;
        StopButton.Visibility = Visibility.Visible;
        Saving.Visibility = Visibility.Visible;
        StopPlayer(); // frees the graphics card and the file
        var stop = _saving = new CancellationTokenSource();
        var progress = new Progress<double>(p => { SavingBar.Value = p; SavingText.Text = $"Saving {p:P0}"; });
        var folder = Path.Combine(Path.GetDirectoryName(_path)!, ".editing");
        var output = Path.Combine(folder, $"{Guid.NewGuid():N}.mp4");
        string? problem = null;
        var saved = false;
        try
        {
            await Run(() =>
            {
                Directory.CreateDirectory(folder).Attributes |= FileAttributes.Hidden;
                EditExport.Save(_path, _clip, plan, art, output, _surface.AdapterId, progress, stop.Token);
                // The original is only touched once the new clip is known to be whole.
                var made = ClipDetails.Read(output);
                if (Math.Abs(made.Length - new EditTimeline(plan).Length) > EditPlan.Second / 2 || made.Width != width) throw new IOException("The edited clip didn't save correctly.");
            });
            SavingBar.Value = 1;
            StopButton.Visibility = Visibility.Collapsed;
            if (asNew)
            {
                PutBeside(output);
                Line.SetRange(null);
                saved = true;
                Added?.Invoke();
            }
            else
            {
                _closing.Cancel();
                await Run(_strip.Join);
                Replace(output);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Engine.Recording.MediaException)
        {
            problem = error is IOException { HResult: unchecked((int)0x80070070) } ? "There isn't enough free space on this drive." : $"The clip wasn't saved. {error.Message}";
        }
        finally
        {
            _saving = null;
            try { if (File.Exists(output)) File.Delete(output); if (Directory.Exists(folder)) Directory.Delete(folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (Result is not null) { Close(); return; }
        if (_closeAfter) { Close(); return; }
        Workspace.IsEnabled = true;
        Saving.Visibility = Visibility.Collapsed;
        Tell(problem ?? (saved ? "Saved as a new clip" : ""), saved);
        StartPlayer(position);
        ShowAll();
    }

    private static Task Run(Action work) => Worker.Run(work);

    /// <summary>Puts a new clip in the same game's folder. The original and its draft stay as they are.</summary>
    private void PutBeside(string output)
    {
        var folder = Path.GetDirectoryName(_path)!;
        var library = Path.GetDirectoryName(folder)!;
        string target;
        if (ClipFiles.HasOwnName(_path))
        {
            var name = Path.Combine(folder, Path.GetFileNameWithoutExtension(_path));
            var i = 2;
            do target = $"{name} ({i++}).mp4"; while (File.Exists(target));
        }
        else target = ClipFiles.NewPath(library, Path.GetFileName(folder), DateTime.Now);
        File.Move(output, target);
    }

    /// <summary>Puts the edited clip where the original was. Both exist until the original is in the Recycle Bin.</summary>
    private void Replace(string output)
    {
        var created = File.GetCreationTime(_path);
        var folder = Path.GetDirectoryName(_path)!;
        var library = Path.GetDirectoryName(folder)!;
        var original = new FileInfo(_path);
        bool favorite;
        try { favorite = ClipLibrary.Open(library).IsFavorite(original); }
        catch (IOException) { favorite = false; }
        var name = Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + " edited");
        var beside = name + ".mp4";
        for (var i = 2; File.Exists(beside); i++) beside = $"{name} {i}.mp4";
        File.Move(output, beside);
        File.SetCreationTime(beside, created);
        Result = beside;
        Quietly(() => ClipLibrary.AddEdited(library, beside, favorite));
        var removed = RecycleBin.Send(_path, new WindowInteropHelper(this).Handle);
        if (removed != DeleteResult.Done || File.Exists(_path))
        {
            Problem = removed == DeleteResult.InUse ? "The original clip is open in another program, so it was kept too." : "The original clip was kept too.";
            EditDrafts.Delete(_path);
            return;
        }
        EditDrafts.Delete(_path);
        var final = ClipFiles.IsSession(_path) ? ClipFiles.NewPath(library, Path.GetFileName(folder), created) : _path;
        Quietly(() => { ClipLibrary.Relocate(library, beside, final); Result = final; }); // if not, it is safe under its other name

        static void Quietly(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private void OnStopSaving(object sender, RoutedEventArgs e) => _saving?.Cancel();

    // ---- Closing ----

    private bool _closeAfter;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving is not null)
        {
            // Stops the save first, so nothing half finished is left behind. The draft stays.
            e.Cancel = _closeAfter = true;
            _saving.Cancel();
            return;
        }
        if (Result is null) SaveDraft();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _draftTimer.Stop();
        _closing.Cancel();
        StopPlayer();
        _strip.Join();
        _surface.Dispose();
    }

    private void StopPlayer()
    {
        _player?.Dispose();
        _player = null;
        Stage.Forget();
    }
}

/// <summary>A mute button and a slider.</summary>
internal sealed class VolumeRow : DockPanel
{
    private readonly DragSlider _slider;
    private readonly Button _mute;
    private readonly TextBlock _text;
    private double _before = 1;
    private bool _showing;

    public VolumeRow(string name, Action<double> changed, Action released)
    {
        _mute = new Button { Style = (Style)Application.Current.Resources["Quiet"], FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, Margin = new Thickness(-8, 0, 4, 0) };
        _text = new TextBlock { Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        _slider = new DragSlider { Style = (Style)Application.Current.Resources["LengthSlider"], Maximum = 2, SmallChange = 0.05, LargeChange = 0.25, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_mute, $"Mute {name}");
        System.Windows.Automation.AutomationProperties.SetName(_slider, name);
        SetDock(_mute, Dock.Left);
        SetDock(_text, Dock.Right);
        Children.Add(_mute);
        Children.Add(_text);
        Children.Add(_slider);
        _slider.ValueChanged += (_, _) => { if (!_showing) changed(Math.Abs(_slider.Value - 1) < 0.04 ? 1 : Math.Round(_slider.Value, 2)); };
        _slider.Released += released;
        _mute.Click += (_, _) =>
        {
            if (_slider.Value > 0) { _before = _slider.Value; changed(0); } else changed(_before);
            released();
        };
    }

    public void Show(double volume)
    {
        _showing = true;
        _slider.Value = volume;
        _showing = false;
        _text.Text = $"{volume:P0}".Replace(" ", "").Replace("\u00A0", "");
        _mute.Content = volume > 0 ? "\uE767" : "\uE74F";
        _mute.Foreground = (Brush)Application.Current.Resources[volume > 0 ? "Text" : "Warning"];
    }
}
