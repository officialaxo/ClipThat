using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClipThat.App.Editor;
using ClipThat.Core;
using Microsoft.Win32;

namespace ClipThat.App;

public partial class ClipsPage : UserControl
{
    private sealed record DriveRow(string Root, string Name, string Space, double Used)
    {
        public override string ToString() => $"{Name}, {Space}"; // read by screen readers
    }

    private const double TileWidth = 230, ScrollBarWidth = 10;

    public static readonly DependencyProperty SelectingProperty = DependencyProperty.Register(nameof(Selecting), typeof(bool), typeof(ClipsPage));
    public bool Selecting { get => (bool)GetValue(SelectingProperty); private set => SetValue(SelectingProperty, value); }

    private List<ClipRow> _clips = [];
    private List<ClipRow> _listed = []; // what the search and favorites leave, in the order on screen
    private ObservableCollection<object> _lines = [];
    private ClipRow? _anchor;
    private List<DeletedFile> _undo = [];
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private bool _moving;
    private Window? _window;
    private bool _reading, _readAgain;
    private readonly EngineClient _engine;
    private bool _confirming, _limitShown, _choosing, _setup;
    private EditorWindow? _editor;

    public ClipsPage(EngineClient engine)
    {
        InitializeComponent();
        _engine = engine;
        engine.StateChanged += () => { if (!_choosing) Refresh(); };
        Lines.ItemsSource = _lines;
        Setup.Back += () => ShowChooser(null, canCancel: true, setup: true);
        Setup.Finished += () => { SetupPage.MarkSeen(); EndSetup(); Refresh(); };
        // On the window, because a deleted clip takes the focus with it.
        Loaded += (_, _) => { if (_window is null) (_window = Window.GetWindow(this)!).PreviewKeyDown += OnKeys; };
        _undoTimer.Tick += (_, _) => EndUndo();
    }

    /// <summary>The library is only reachable once a working clip folder is set.</summary>
    public void Refresh()
    {
        if (_setup && Setup.Visibility == Visibility.Visible) return;
        var folder = _engine.State?.ClipFolder;
        if (folder is not null && Directory.Exists(folder))
        {
            if (!SetupPage.Seen)
            {
                if (!_setup) OpenSetup();
                return;
            }
            _choosing = false;
            Library.Visibility = Visibility.Visible;
            _setup = false;
            Chooser.Visibility = Visibility.Collapsed;
            _ = ReadClips(folder);
        }
        else if (!_choosing) ShowChooser(folder is null ? null : $"{folder} can't be found.", canCancel: false, setup: folder is null);
    }

    private async Task ReadClips(string folder)
    {
        if (_reading) { _readAgain = true; return; }
        _reading = true;
        do
        {
            _readAgain = false;
            var saving = _engine.State?.Saving ?? [];
            var found = await Task.Run(() => ClipList.Read(folder));
            var known = _clips.Where(c => c.Path.Length > 0).DistinctBy(c => c.Path).ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
            _clips = [.. saving.OrderByDescending(s => s.Id).Select(s => new ClipRow(s.Path ?? "", ClipFiles.SafeName(s.Game), s.Started, 0, "", s.Session, false, s))
                    .Select(c => _clips.FirstOrDefault(o => o.Clipping && o.LooksLike(c)) ?? c),
                .. found.Where(c => !saving.Any(s => c.Path.Equals(s.Path, StringComparison.OrdinalIgnoreCase)))
                    .Select(c => known.TryGetValue(c.Path, out var old) && old.LooksLike(c) ? old : Keep(c, old))];
            ShowClips();
        } while (_readAgain);
        _reading = false;
    }

    private static ClipRow Keep(ClipRow clip, ClipRow? old)
    {
        if (old is not null) (clip.Selected, clip.Renaming) = (old.Selected, false);
        return clip;
    }

    /// <summary>Lays the clips out in lines and changes only the lines that differ, so the page stays where it was scrolled to.</summary>
    private void ShowClips()
    {
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _clips.Where(c => c.Clipping ? words.Length == 0 && FavoritesOnly.IsChecked != true : (FavoritesOnly.IsChecked != true || c.Favorite) && c.Matches(words));
        var columns = Math.Max(1, (int)((Lines.ActualWidth - ScrollBarWidth) / TileWidth));
        List<object> lines = [];
        _listed = [];
        foreach (var game in shown.GroupBy(c => c.Game, StringComparer.OrdinalIgnoreCase))
        {
            var clips = game.ToList();
            var finished = clips.Count(c => !c.Clipping);
            lines.Add(new GameLine(game.Key, finished == 0 ? "" : $"{Count(finished)}, {StoragePlan.Size(clips.Sum(c => c.Size))}"));
            lines.AddRange(clips.Chunk(columns).Select(c => new ClipLine(c)));
            _listed.AddRange(clips.Where(c => !c.Clipping));
        }
        var visible = _listed.ToHashSet();
        foreach (var clip in _clips.Where(c => c.Selected && !visible.Contains(c))) clip.Selected = false; // nothing out of sight is ever deleted

        int same = 0, end = 0;
        while (same < lines.Count && same < _lines.Count && lines[same].Equals(_lines[same])) same++;
        while (end < lines.Count - same && end < _lines.Count - same && lines[^(end + 1)].Equals(_lines[^(end + 1)])) end++;
        if (lines.Count + _lines.Count - 2 * (same + end) > 100) Lines.ItemsSource = _lines = new(lines);
        else
        {
            for (var i = _lines.Count - end - 1; i >= same; i--) _lines.RemoveAt(i);
            for (var i = same; i < lines.Count - end; i++) _lines.Insert(i, lines[i]);
        }

        var total = _clips.Count(c => !c.Clipping);
        Total.Text = total == 0 ? "" : $"{Count(total)}, {StoragePlan.Size(_clips.Sum(c => c.Size))}";
        Empty.Text = _clips.Count == 0 ? "No clips yet" : words.Length > 0 ? "No clips found" : "No favorites yet";
        Empty.Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSelection();
    }

    private static string Count(int clips) => clips == 1 ? "1 clip" : $"{clips:N0} clips";

    private void OnResized(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) ShowClips(); }
    private void OnFilter(object sender, RoutedEventArgs e) => ShowClips();
    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowClips();
    }

    // ---- Selecting ----

    private List<ClipRow> Chosen => [.. _listed.Where(c => c.Selected)];

    private void ShowSelection()
    {
        var chosen = Chosen;
        Selecting = chosen.Count > 0;
        SelectionText.Text = $"{chosen.Count:N0} selected";
        FavoriteButton.Content = chosen.All(c => c.Favorite) ? "Unfavorite" : "Favorite";
        SelectionBar.Visibility = Selecting ? Visibility.Visible : Visibility.Collapsed;
        Header.Visibility = Selecting ? Visibility.Hidden : Visibility.Visible; // hidden keeps the search box's focus in place
    }

    private void Toggle(ClipRow clip)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _anchor is not null && _listed.IndexOf(_anchor) is >= 0 and var from && _listed.IndexOf(clip) is >= 0 and var to)
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) _listed[i].Selected = true;
        else
        {
            clip.Selected = !clip.Selected;
            _anchor = clip;
        }
        ShowSelection();
    }

    private void Unselect()
    {
        foreach (var clip in _clips) if (clip.Selected) clip.Selected = false;
        ShowSelection();
    }

    private void OnSelect(object sender, RoutedEventArgs e) => Toggle(ClipOf(sender));
    private void OnUnselect(object sender, RoutedEventArgs e) => Unselect();

    private static ClipRow ClipOf(object sender) => (ClipRow)((FrameworkElement)sender).DataContext;

    /// <summary>The clip that was clicked, or all selected ones when it is one of them or a button for them.</summary>
    private List<ClipRow> TargetsOf(object sender) => (sender as FrameworkElement)?.DataContext is ClipRow { Selected: false } clip ? [clip] : Chosen;

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        var targets = TargetsOf(menu);
        var link = targets is [var one] ? ClipLink.Find(one.Path) : null;
        bool[] shown = [targets.Count == 1 && link is null, link is not null, targets.Count == 1, true, targets.Count == 1];
        for (var i = 0; i < shown.Length; i++) ((MenuItem)menu.Items[i]).Visibility = shown[i] ? Visibility.Visible : Visibility.Collapsed;
        if (link is not null) ((MenuItem)menu.Items[1]).Header = $"Copy link ({link.Left})";
        ((MenuItem)menu.Items[5]).Header = targets.All(c => c.Favorite) ? "Remove from favorites" : "Add to favorites";
    }

    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (!Library.IsVisible) return;
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        if (control && e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox box)
        {
            if (box == SearchBox && e.Key == Key.Escape) { SearchBox.Clear(); e.Handled = true; }
            return;
        }
        var focused = (Keyboard.FocusedElement as FrameworkElement)?.DataContext as ClipRow;
        var targets = Selecting ? Chosen : focused is { Clipping: false } ? [focused] : [];
        e.Handled = true;
        if (control && e.Key == Key.A) { foreach (var clip in _listed) clip.Selected = true; ShowSelection(); }
        else if (control && e.Key == Key.C && targets.Count > 0) Copy(targets);
        else if (control && e.Key == Key.Z && _undo.Count > 0) Undo();
        else if (e.Key == Key.Escape && Selecting) Unselect();
        else if (e.Key == Key.Delete && targets.Count > 0) Delete(targets);
        else if (e.Key == Key.F2 && targets.Count == 1) Rename(targets[0]);
        else e.Handled = false;
    }

    // ---- Favorites, names and folders ----

    private string Folder => _engine.State!.ClipFolder!;

    private bool InEditor(IEnumerable<ClipRow> clips)
    {
        if (_editor is null || !clips.Any(c => c.Path.Equals(_editor.ClipPath, StringComparison.OrdinalIgnoreCase))) return false;
        ShowNotice("That clip is open in the editor.");
        return true;
    }

    private void OnStar(object sender, RoutedEventArgs e) => Favor([ClipOf(sender)]);
    private void OnFavorite(object sender, RoutedEventArgs e) => Favor(TargetsOf(sender));

    private void Favor(List<ClipRow> clips)
    {
        try
        {
            ClipLibrary.SetFavorite(Folder, clips.Select(c => c.Path), !clips.All(c => c.Favorite));
            ShowNotice(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowNotice("Favorites couldn't be saved."); }
        Changed();
    }

    /// <summary>What the storage limit may remove can be different now.</summary>
    private void Changed()
    {
        Refresh();
        if (_engine.State?.StorageLimit > 0) _engine.Send(CommandKind.CheckStorage);
    }

    private void OnRename(object sender, RoutedEventArgs e) { if (TargetsOf(sender) is [var clip]) Rename(clip); }

    private void Rename(ClipRow clip)
    {
        if (InEditor([clip])) return;
        ShowNotice(null);
        clip.Renaming = true;
    }

    private void OnNameBox(object sender, DependencyPropertyChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (!box.IsVisible || box.DataContext is not ClipRow { Renaming: true } clip) return;
        box.Text = Path.GetFileNameWithoutExtension(clip.Path);
        // After the menu that started this has given the focus back.
        Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Input);
    }

    private void OnNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        FinishName((TextBox)sender, keep: e.Key == Key.Enter);
    }

    private void OnNameLeft(object sender, KeyboardFocusChangedEventArgs e) => FinishName((TextBox)sender, keep: true);

    private void FinishName(TextBox box, bool keep)
    {
        if (box.DataContext is not ClipRow { Renaming: true } clip) return;
        clip.Renaming = false;
        if (!keep || box.Text.Trim().Length == 0 || ClipLibrary.Renamed(clip.Path, box.Text) is not { } path) return;
        try
        {
            ClipLibrary.Relocate(Folder, clip.Path, path);
            Thumbnail.Rename(clip.Path, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowNotice("That clip is open in another program, so it wasn't renamed."); }
        Refresh();
    }

    private async void OnMove(object sender, RoutedEventArgs e)
    {
        var clips = TargetsOf(sender);
        if (_moving || clips.Count == 0 || InEditor(clips)) return;
        var folder = Folder;
        var games = _clips.Select(c => c.Game).Concat(_engine.State!.Games.Select(g => ClipFiles.SafeName(g.Name)));
        if (clips.Select(c => c.Game).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [var only]) games = games.Where(g => !g.Equals(only, StringComparison.OrdinalIgnoreCase));
        var window = new MoveWindow(folder, games) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true) return;
        var target = window.Target!;
        if (target.Equals(folder, StringComparison.OrdinalIgnoreCase)) { ShowNotice("Choose a game or a folder outside your clip folder."); return; }

        _moving = true;
        ShowNotice("Moving");
        var left = await Task.Run(() =>
        {
            var failed = 0;
            foreach (var clip in clips.Where(c => !Path.GetDirectoryName(c.Path)!.Equals(target, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var path = ClipLibrary.MovedTo(clip.Path, target);
                    ClipLibrary.Relocate(folder, clip.Path, path);
                    Thumbnail.Rename(clip.Path, path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed++; }
            }
            return failed;
        });
        _moving = false;
        ShowNotice(left == 0 ? null : $"{Count(left)} couldn't be moved. The clip may be open, or the drive may be full.");
        Unselect();
        Changed();
    }

    // ---- Deleting ----

    private void OnDelete(object sender, RoutedEventArgs e) => Delete(TargetsOf(sender));

    private void Delete(List<ClipRow> clips)
    {
        if (_moving || clips.Count == 0 || InEditor(clips)) return;
        EndUndo();
        var result = RecycleBin.Send([.. clips.Select(c => c.Path)], new WindowInteropHelper(Window.GetWindow(this)!).Handle, out var deleted);
        ShowNotice(result != DeleteResult.InUse ? null : clips.Count == 1 ? "That clip is open, so it wasn't deleted." : clips.Count - deleted.Count == 1 ? "1 clip is open, so it wasn't deleted." : $"{Count(clips.Count - deleted.Count)} are open, so they weren't deleted.");
        foreach (var gone in deleted.Where(d => d.Kept is null)) EditDrafts.Delete(gone.Path);
        _undo = [.. deleted.Where(d => d.Kept is not null)];
        if (_undo.Count > 0)
        {
            UndoText.Text = $"{Count(_undo.Count)} moved to the Recycle Bin";
            UndoBar.Visibility = Visibility.Visible;
            _undoTimer.Start();
        }
        Changed();
    }

    private void OnUndo(object sender, RoutedEventArgs e) => Undo();

    private void Undo()
    {
        var files = _undo;
        _undo = [];
        EndUndo();
        var failed = RecycleBin.Restore(files);
        ShowNotice(failed == 0 ? null : $"{Count(failed)} couldn't be brought back. Look in the Recycle Bin.");
        Refresh();
    }

    /// <summary>Unfinished edits stay until a delete can no longer be undone here.</summary>
    private void EndUndo()
    {
        _undoTimer.Stop();
        foreach (var file in _undo) EditDrafts.Delete(file.Path);
        _undo = [];
        UndoBar.Visibility = Visibility.Collapsed;
    }

    // ---- Links ----

    private CancellationTokenSource? _linking;
    private (string Clip, int Hours)? _linkFor; // waiting for the user to agree

    private async void OnLink(object sender, RoutedEventArgs e)
    {
        if (TargetsOf(sender) is not [var clip]) return;
        if (_linking is not null) { ShowNotice("Another clip is still being prepared."); return; }
        ShowNotice(null);
        var hours = int.Parse((string)((MenuItem)sender).Tag);
        if (ClipLink.Agreed) { await MakeLink(clip.Path, hours); return; }
        _linkFor = (clip.Path, hours);
        ShowLinkBar("This uploads the clip to Litterbox, a free file host. Anyone with the link can watch it until it expires. It can't be deleted sooner.", cancel: true, agree: true);
    }

    private async void OnCopyLink(object sender, RoutedEventArgs e)
    {
        if (TargetsOf(sender) is not [var clip] || ClipLink.Find(clip.Path) is not { } link) return;
        if (_linking is not null) { ShowNotice("Another clip is still being prepared."); return; }
        ShowNotice(null);
        CopyLink(link.Address);
        if (!await ClipLink.IsGone(link.Address)) return;
        ClipLink.Forget(link.Address);
        ShowNotice("That link has stopped working. Make a new one.");
    }

    private async void OnLinkAgree(object sender, RoutedEventArgs e) { if (_linkFor is var (clip, hours)) await MakeLink(clip, hours); }

    private void OnLinkCancel(object sender, RoutedEventArgs e)
    {
        _linkFor = null;
        LinkBar.Visibility = Visibility.Collapsed;
        _linking?.Cancel();
    }

    private async Task MakeLink(string clip, int hours)
    {
        _linkFor = null;
        if (await Prepare("The link wasn't made.", (adapter, progress, cancel) => ClipLink.Create(clip, hours, adapter, progress, cancel)) is { } link) CopyLink(link);
    }

    /// <summary>Runs something that takes a while, with its progress and a way to cancel it. Returns null when nothing came of it.</summary>
    private async Task<string?> Prepare(string failed, Func<long, IProgress<(string Step, double Done)>, CancellationToken, Task<string>> work)
    {
        var stop = _linking = new CancellationTokenSource();
        ShowLinkBar("Preparing", cancel: true, progress: 0);
        var progress = new Progress<(string Step, double Done)>(p => { if (_linking == stop && !stop.IsCancellationRequested) ShowLinkBar($"{p.Step}, {Math.Floor(p.Done * 100)}%", cancel: true, progress: p.Done); });
        string? made = null;
        try
        {
            long adapter;
            using (var surface = new Engine.Editing.PreviewSurface(new WindowInteropHelper(Window.GetWindow(this)!).Handle)) adapter = surface.AdapterId;
            made = await work(adapter, progress, stop.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is ClipLink.Problem or IOException or UnauthorizedAccessException or Engine.Recording.MediaException) { ShowNotice($"{failed} {error.Message}"); }
        catch (Exception) { ShowNotice($"{failed} This clip couldn't be read."); } // nothing about sharing may close the app
        _linking = null;
        LinkBar.Visibility = Visibility.Collapsed;
        return made;
    }

    private void CopyLink(string link)
    {
        try { Clipboard.SetDataObject(link, copy: true); }
        catch (System.Runtime.InteropServices.COMException) { ShowNotice("Another program is using the clipboard. Right-click the clip and choose Copy link."); return; }
        ShowDone("Link copied");
    }

    private async void ShowDone(string text)
    {
        ShowLinkBar(text);
        await Task.Delay(5000);
        if (LinkText.Text == text) LinkBar.Visibility = Visibility.Collapsed;
    }

    // ---- Copying and dragging ----

    private void OnCopy(object sender, RoutedEventArgs e) => Copy(TargetsOf(sender));

    private void Copy(List<ClipRow> clips)
    {
        ShowNotice(null);
        if (_linking is not null) { ShowNotice("Another clip is still being prepared."); return; }
        if (CopyFiles(clips.Select(c => c.Path))) ShowDone(clips.Count == 1 ? "Clip copied" : $"{Count(clips.Count)} copied");
    }

    private async void OnCopyForDiscord(object sender, RoutedEventArgs e)
    {
        if (TargetsOf(sender) is not [var clip]) return;
        if (_linking is not null) { ShowNotice("Another clip is still being prepared."); return; }
        ShowNotice(null);
        _linkFor = null;
        if (await Prepare("The copy wasn't made.", (adapter, progress, cancel) => SmallCopy.ForDiscord(clip.Path, adapter, progress, cancel)) is { } copy && CopyFiles([copy]))
            ShowDone("Copied. Paste it in Discord.");
    }

    private bool CopyFiles(IEnumerable<string> files)
    {
        try { Clipboard.SetDataObject(new DataObject(DataFormats.FileDrop, files.ToArray()), copy: true); return true; }
        catch (System.Runtime.InteropServices.COMException) { ShowNotice("Another program is using the clipboard. Try again."); return false; }
    }

    private (ClipRow Clip, Point From)? _drag; // the mouse button went down here

    private void OnTileDown(object sender, MouseButtonEventArgs e) => _drag = (ClipOf(sender), e.GetPosition(this));

    private void OnTileMove(object sender, MouseEventArgs e)
    {
        if (_drag is not var (clip, from) || ClipOf(sender) != clip) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _drag = null; return; }
        var moved = e.GetPosition(this) - from;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _drag = null;
        string[] files = [.. (clip.Selected ? Chosen : [clip]).Select(c => c.Path).Where(File.Exists)];
        if (files.Length == 0) return;
        ((UIElement)sender).ReleaseMouseCapture(); // so letting go doesn't also open the clip
        // Only ever a copy, so the clip can't leave the library by accident.
        try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); }
        catch (System.Runtime.InteropServices.COMException) { ShowNotice("That program didn't take the clip."); }
    }

    private void ShowLinkBar(string text, bool cancel = false, bool agree = false, double? progress = null)
    {
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        LinkText.Text = text;
        (LinkCancel.Visibility, LinkAgree.Visibility, LinkProgress.Visibility) = (If(cancel), If(agree), If(progress is not null));
        LinkProgress.Value = progress ?? 0;
        LinkBar.Visibility = Visibility.Visible;
    }

    private void ShowNotice(string? text)
    {
        ClipNotice.Text = text;
        ClipNotice.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        var path = ClipOf(sender).Path;
        ShowNotice(null);
        if (_editor is not null)
        {
            if (_editor.ClipPath == path) { _editor.Activate(); return; }
            _editor.Close();
            if (_editor is not null) { _editor.Activate(); return; } // still finishing something
        }
        try
        {
            var editor = _editor = new EditorWindow(path);
            editor.OpenOver(Window.GetWindow(this)!);
            editor.Added += Changed;
            editor.Closed += (_, _) =>
            {
                _editor = null;
                if (editor.Result is null) return;
                ShowNotice(editor.Problem);
                Thumbnail.Forget(editor.Result);
                _clips.RemoveAll(c => c.Path.Equals(editor.Result, StringComparison.OrdinalIgnoreCase)); // so its picture is drawn again
                Changed();
            };
            editor.Show();
        }
        catch (Exception error) when (error is Engine.Recording.MediaException or IOException or UnauthorizedAccessException)
        {
            _editor = null;
            ShowNotice("This clip can't be edited.");
        }
    }

    private async void OnPicture(object sender, RoutedEventArgs e)
    {
        var target = (Border)sender;
        if (target.DataContext is ClipRow { Saving: { Session: true, Path: null } session }) { await ShowSession(target, session.Started); return; }
        if (target.DataContext is not ClipRow { Path.Length: > 0 } clip) return;
        var request = Thumbnail.For(clip.Path);
        target.Tag = request;
        if (await request.Picture is { } picture) target.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
    }

    private void OnPictureGone(object sender, RoutedEventArgs e) { if (((Border)sender).Tag is Thumbnail.Request request) request.Drop(); }

    /// <summary>Follows the game's picture for as long as the card is on screen.</summary>
    private static async Task ShowSession(Border target, DateTime started)
    {
        var turn = target.Tag = new object(); // showing the page again starts this again
        var shown = DateTime.MinValue;
        while (target.IsLoaded && target.Tag == turn)
        {
            if (target.IsVisible && await Task.Run(() => Read(shown)) is var (picture, taken) && picture is not null)
            {
                target.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
                shown = taken;
            }
            await Task.Delay(1000);
        }

        (ImageSource?, DateTime) Read(DateTime last)
        {
            try
            {
                var taken = File.GetLastWriteTime(AppPaths.PreviewFile);
                if (taken <= last || taken < started) return default;
                var picture = new System.Windows.Media.Imaging.BitmapImage();
                picture.BeginInit();
                picture.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                picture.StreamSource = new MemoryStream(File.ReadAllBytes(AppPaths.PreviewFile));
                picture.EndInit();
                picture.Freeze();
                return (picture, taken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return default; }
        }
    }

    private void OnPlay(object sender, RoutedEventArgs e)
    {
        var clip = ClipOf(sender);
        if (Selecting || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) Toggle(clip);
        else Open(clip.Path);
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Open(_engine.State!.ClipFolder!);

    private void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Refresh(); }
    }

    public void ChooseFolder() => ShowChooser(null, canCancel: true, setup: false);

    /// <summary>The same steps a new user gets.</summary>
    public void OpenSetup() => ShowChooser(null, canCancel: _engine.State?.ClipFolder is not null, setup: true);

    private void EndSetup()
    {
        _choosing = _setup = false;
        Setup.Visibility = Visibility.Collapsed;
    }

    private void ShowChooser(string? missing, bool canCancel, bool setup)
    {
        EndSetup();
        _setup = setup;
        ChooserStep.Visibility = setup ? Visibility.Visible : Visibility.Collapsed;
        _choosing = true;
        Missing.Text = missing;
        Missing.Visibility = missing is null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Content = setup ? "Skip" : "Cancel";
        CancelButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        Drives.ItemsSource = ReadDrives();
        PathBox.Text = canCancel ? _engine.State?.ClipFolder ?? "" : "";
        ResetNotice();
        Library.Visibility = Visibility.Collapsed;
        Chooser.Visibility = Visibility.Visible;
    }

    private static List<DriveRow> ReadDrives()
    {
        var rows = new List<DriveRow>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            try
            {
                if (!drive.IsReady || drive.TotalSize == 0) continue;
                var letter = drive.Name.TrimEnd('\\');
                var name = drive.VolumeLabel is { Length: > 0 } label ? $"{label} ({letter})" : letter;
                if (ClipFolder.IsOnWindowsDrive(drive.Name) && !name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) name += " - Windows";
                rows.Add(new DriveRow(drive.Name, name, $"{Size(drive.AvailableFreeSpace)} free of {Size(drive.TotalSize)}",
                    1 - (double)drive.TotalFreeSpace / drive.TotalSize));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return rows;
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.0} TB",
        >= 1L << 30 => $"{bytes / (1L << 30)} GB",
        _ => $"{bytes / (1L << 20)} MB",
    };

    private void OnDrive(object sender, SelectionChangedEventArgs e)
    {
        if (Drives.SelectedItem is DriveRow drive) PathBox.Text = Path.Combine(drive.Root, "ClipThat");
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (Directory.Exists(PathBox.Text)) dialog.InitialDirectory = PathBox.Text;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) PathBox.Text = dialog.FolderName;
    }

    private void OnPathChanged(object sender, TextChangedEventArgs e)
    {
        ResetNotice();
        SaveButton.IsEnabled = PathBox.Text.Trim().Length > 0;
        if (Drives.SelectedItem is DriveRow drive && !PathBox.Text.StartsWith(drive.Root, StringComparison.OrdinalIgnoreCase))
            Drives.SelectedItem = null;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var entered = PathBox.Text.Trim();
        if (!_confirming && Path.IsPathFullyQualified(entered) && ClipFolder.IsOnWindowsDrive(entered) && entered != _engine.State?.ClipFolder)
        {
            var free = Size(new DriveInfo(ClipFolder.WindowsDrive).AvailableFreeSpace);
            Notice.Text = $"This is your Windows drive, with {free} free. Clips can fill it up.";
            Notice.Visibility = Visibility.Visible;
            SaveButton.Content = "Use Windows drive";
            _confirming = true;
            return;
        }

        var problem = ClipFolder.Prepare(entered, out var folder);
        if (problem != FolderProblem.None)
        {
            ResetNotice();
            Notice.Text = problem switch
            {
                FolderProblem.Invalid => "Enter a full folder path, such as D:\\Clips.",
                FolderProblem.Protected => "Windows and Program Files folders can't be used.",
                FolderProblem.DriveMissing => "That drive isn't connected.",
                _ => "ClipThat can't save to this folder.",
            };
            Notice.Visibility = Visibility.Visible;
            return;
        }
        if (!_limitShown && _engine.State is { StorageLimit: > 0 and var limit } && folder != _engine.State.ClipFolder)
        {
            string? warning = null;
            try { if (StoragePlan.For(folder, limit) is { Remove.Count: > 0 } plan) warning = $"Your storage limit will delete {plan.Remove.Count} full sessions here for good."; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (warning is not null)
            {
                Notice.Text = warning;
                Notice.Visibility = Visibility.Visible;
                SaveButton.Content = "Use this folder";
                _confirming = _limitShown = true;
                return;
            }
        }
        var same = folder == _engine.State?.ClipFolder;
        if (!same) _engine.Send(CommandKind.SetClipFolder, folder);
        if (_setup)
        {
            Chooser.Visibility = Visibility.Collapsed;
            Setup.Start(_engine);
            Setup.Visibility = Visibility.Visible;
            return;
        }
        _choosing = false;
        if (same) Refresh(); // otherwise the engine answers with the new folder
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_setup) SetupPage.MarkSeen();
        EndSetup();
        Refresh();
    }

    private void ResetNotice()
    {
        _confirming = _limitShown = false;
        Notice.Visibility = Visibility.Collapsed;
        SaveButton.Content = _setup ? "Next" : "Save clips here";
    }
}
