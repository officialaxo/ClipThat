using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ClipThat.Core;

namespace ClipThat.App;

public partial class SettingsPage : UserControl
{
    internal static readonly int[] Suggested = [15, 30, 60, 120, 180, 300, 600];

    private sealed record Choice(object? Value, string Name) { public override string ToString() => Name; }

    private readonly EngineClient _engine;
    private readonly DispatcherTimer _lengthChanged = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private RecordingSettings _recording = new(); // includes changes the engine has not confirmed yet
    private bool _updating;
    private int? _pendingLimit; // waiting for the user to agree to what it deletes
    private Button? _listening; // the key button waiting for a key
    public event Action? ChangeFolder;
    public event Action? OpenSetup;

    public SettingsPage(EngineClient engine)
    {
        InitializeComponent();
        _engine = engine;
        Modes.ItemsSource = new Choice[] { new(RecordingMode.QuickClip, "Quick Clip"), new(RecordingMode.FullSession, "Full session") };
        LengthBox.ItemsSource = Suggested.Select(ClipLength.Name).ToList();
        TalkModes.ItemsSource = new Choice[] { new(TalkMode.Always, "Always"), new(TalkMode.PushToTalk, "Push to talk"), new(TalkMode.HoldToMute, "Hold to mute"), new(TalkMode.PressToMute, "Press to mute") };
        _updating = true; // setting the range moves the slider, which is not the user changing the length
        (LengthSlider.Minimum, LengthSlider.Maximum) = (RecordingSettings.Shortest, RecordingSettings.Longest);
        _updating = false;
        // Applied once the slider rests, not at every step along the way.
        _lengthChanged.Tick += (_, _) =>
        {
            _lengthChanged.Stop();
            Send(_recording with { Seconds = SliderLength });
        };
        Resolutions.ItemsSource = new Choice[] { new(ClipResolution.P720, "720p"), new(ClipResolution.P1080, "1080p"), new(ClipResolution.P1440, "1440p"), new(ClipResolution.Game, "Same as game") };
        Rates.ItemsSource = new Choice[] { new(30, "30 FPS"), new(60, "60 FPS") };
        Qualities.ItemsSource = new Choice[] { new(ClipQuality.Low, "Low"), new(ClipQuality.Medium, "Medium"), new(ClipQuality.High, "High") };
        Presets.ItemsSource = new Choice[] { new((ClipResolution.P720, 30, ClipQuality.Low), "Light"), new((ClipResolution.P1080, 60, ClipQuality.High), "Standard") };
        LimitBox.ItemsSource = new[] { 0, 25, 50, 100, 250, 500, 1024 }.Select(StoragePlan.Name).ToList();
        AboutModes.ItemsSource = new Choice[] { new(AboutMode.Once, "Show once"), new(AboutMode.Always, "Always"), new(AboutMode.Hidden, "Hidden") };
        ClippingPart.IsExpanded = true;
        Sounds.Changed += Send;
        Picker.Chosen += ShowSummaries;
        MoreKeys.Made += button => { button.Click += OnKeyButton; button.PreviewKeyDown += OnKey; button.LostKeyboardFocus += OnKeyCancelled; };
        MoreKeys.Added += button => OnKeyButton(button, new RoutedEventArgs());
        MoreKeys.Changed += keys => { Send(_recording with { ExtraKeys = keys }); MoreKeys.Show(keys, _listening); };
        engine.StateChanged += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var state = _engine.State!;
        var recording = state.Recording;
        _recording = recording;
        _updating = true;
        Select(Modes, recording.Mode);
        if (!_lengthChanged.IsEnabled && !LengthSlider.IsMouseCaptured) LengthSlider.Value = recording.Seconds;
        if (!_lengthChanged.IsEnabled && !LengthSlider.IsMouseCaptured && !LengthBox.IsKeyboardFocusWithin) ShowLength(recording.Seconds);
        Sounds.Show(recording);
        VoiceSwitch.IsChecked = recording.Voice;
        MicOptions.Visibility = recording.Microphone || recording.Voice ? Visibility.Visible : Visibility.Collapsed;
        TalkRow.Visibility = recording.Microphone ? Visibility.Visible : Visibility.Collapsed;
        if ((recording.Microphone || recording.Voice) && !MicBox.IsDropDownOpen) ShowMicrophones();
        Select(TalkModes, recording.Talk);
        TalkButton.Visibility = recording.Talk != TalkMode.Always ? Visibility.Visible : Visibility.Collapsed;
        Select(Presets, (recording.Resolution, recording.Fps, recording.Quality)); // none when it is neither
        Select(Resolutions, recording.Resolution);
        Select(Rates, recording.Fps);
        Select(Qualities, recording.Quality);
        Select(AboutModes, AboutChoice.Mode);
        if (_pendingLimit is null && !LimitBox.IsKeyboardFocusWithin) ShowLimit(state.StorageLimit);
        _updating = false;

        var (width, height) = recording.OutputSize(3840, 2160);
        var full = recording.Mode == RecordingMode.FullSession;
        var megabytes = recording.Bitrate(width, height) / 8.0 * (full ? 3600 : recording.Seconds) / 1_000_000;
        ClipSize.Text = (megabytes >= 1000 ? $"Up to {megabytes / 1000:0.0} GB" : $"Up to {megabytes:0} MB") + (full ? " per hour" : " per clip");
        if (_listening != KeyButton) KeyButton.Content = KeyNames.For(recording.Key, recording.Modifiers);
        MoreKeys.Show(recording.ExtraKeys, _listening);
        BookmarkRow.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        BookmarkClear.Visibility = recording.BookmarkKey != 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_listening != BookmarkButton) BookmarkButton.Content = ClipKeyRows.NameOf(recording.BookmarkKey, recording.BookmarkModifiers);
        if (_listening != TalkButton) TalkButton.Content = KeyNames.For(recording.TalkKey, 0);
        Folder.Text = state.ClipFolder ?? "Not set";
        StartSwitch.IsChecked = state.StartWithWindows;
        UpdateRow.Visibility = Updates.Possible ? Visibility.Visible : Visibility.Collapsed; // a copy without the installer has nothing to update it with
        UpdateSwitch.IsChecked = state.CheckUpdates;
        ShowSummaries();

        static void Select(ListBox list, object value) => list.SelectedItem = list.Items.Cast<Choice>().FirstOrDefault(c => Equals(c.Value, value));
    }

    /// <summary>What a closed section is set to.</summary>
    private void ShowSummaries()
    {
        static string Name(ListBox list) => list.SelectedItem?.ToString() ?? "";
        static void Summary(Expander part, string? text) => System.Windows.Automation.AutomationProperties.SetHelpText(part, text ?? "");
        Summary(ClippingPart, $"{Name(Modes)}, {KeyNames.For(_recording.Key, _recording.Modifiers)}, {ClipLength.Name(_recording.Seconds)}");
        Summary(VideoPart, $"{Name(Resolutions)}, {Name(Rates)}, {Name(Qualities)}");
        List<string> sounds = ["Game", .. _recording.Microphone ? ["Microphone"] : Array.Empty<string>(), .. _recording.Apps.Where(a => a.Enabled).Select(a => a.Name)];
        Summary(SoundPart, string.Join(", ", sounds));
        Summary(ThemesPart, Themes.Theme.Current.Name);
        Summary(GeneralPart, _engine.State!.ClipFolder);
    }

    private void ShowLength(int seconds)
    {
        LengthBox.SelectedIndex = -1; // so picking the same suggestion again still counts
        LengthBox.Text = ClipLength.Name(seconds);
    }

    private void OnLengthKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) ShowLength(_recording.Seconds);
        if (LengthBox.IsDropDownOpen) LengthBox.IsDropDownOpen = false; // applies it
        else ApplyLength();
    }

    private void OnLengthEntered(object? sender, EventArgs e) => ApplyLength();
    /// <summary>A click on the value selects it for typing, which WPF does, and also opens the suggestions.</summary>
    private void OnLengthFocus(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!LengthBox.IsKeyboardFocusWithin) ApplyLength();
        else if (Mouse.LeftButton == MouseButtonState.Pressed) Dispatcher.BeginInvoke(() => LengthBox.IsDropDownOpen = true, DispatcherPriority.Input);
    }

    private void ApplyLength()
    {
        var understood = ClipLength.TryParse(LengthBox.Text, out var seconds);
        LengthNotice.Visibility = understood ? Visibility.Collapsed : Visibility.Visible;
        if (!understood) seconds = _recording.Seconds;
        ShowLength(seconds);
        if (seconds == _recording.Seconds) return;
        _lengthChanged.Stop();
        _updating = true;
        LengthSlider.Value = seconds;
        _updating = false;
        Send(_recording with { Seconds = seconds });
    }

    /// <summary>Scrolling over a closed list moves the page instead of changing the setting.</summary>
    private void OnBoxWheel(object sender, MouseWheelEventArgs e) => PassWheel(sender, e);

    internal static void PassWheel(object sender, MouseWheelEventArgs e)
    {
        if (((ComboBox)sender).IsDropDownOpen) return;
        e.Handled = true;
        ((UIElement)((FrameworkElement)sender).Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    // ---- Storage limit ----

    private void ShowLimit(int limit)
    {
        LimitBox.SelectedIndex = -1;
        LimitBox.Text = StoragePlan.Name(limit);
    }

    private void OnLimitKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) ShowLimit(_engine.State!.StorageLimit);
        if (LimitBox.IsDropDownOpen) LimitBox.IsDropDownOpen = false; // applies it
        else ApplyLimit();
    }

    private void OnLimitEntered(object? sender, EventArgs e) => ApplyLimit();

    private void OnLimitFocus(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!LimitBox.IsKeyboardFocusWithin) ApplyLimit();
        else if (Mouse.LeftButton == MouseButtonState.Pressed) Dispatcher.BeginInvoke(() => LimitBox.IsDropDownOpen = true, DispatcherPriority.Input);
    }

    /// <summary>A limit that would delete something right away is only set once the user has agreed.</summary>
    private async void ApplyLimit()
    {
        var state = _engine.State!;
        if (!StoragePlan.TryParse(LimitBox.Text, out var limit))
        {
            EndPending();
            ShowLimit(state.StorageLimit);
            LimitNotice.Text = "Type a size like 100 GB or 1 TB.";
            LimitNotice.Visibility = Visibility.Visible;
            return;
        }
        ShowLimit(limit);
        if (limit == _pendingLimit) return;
        EndPending();
        if (limit == state.StorageLimit) return;
        if (limit == 0) { SetLimit(0); return; }

        _pendingLimit = limit;
        string? warning = null;
        if (state.ClipFolder is { } folder)
        {
            try
            {
                var plan = await Task.Run(() => StoragePlan.For(folder, limit));
                if (plan.Remove.Count > 0) warning = $"This deletes {(plan.Remove.Count == 1 ? "1 full session" : $"{plan.Remove.Count} full sessions")} ({StoragePlan.Size(plan.Removed)}) for good.";
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { } // the engine removes nothing either while this lasts
        }
        if (_pendingLimit != limit) return; // changed while checking
        if (warning is null) { SetLimit(limit); return; }
        LimitNotice.Text = warning;
        LimitNotice.Visibility = LimitButton.Visibility = Visibility.Visible;
    }

    private void OnLimitConfirmed(object sender, RoutedEventArgs e) { if (_pendingLimit is { } limit) SetLimit(limit); }

    private void SetLimit(int limit)
    {
        EndPending();
        _engine.Send(CommandKind.SetStorageLimit, limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void EndPending()
    {
        _pendingLimit = null;
        LimitNotice.Visibility = LimitButton.Visibility = Visibility.Collapsed;
    }

    private void OnAbout(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && AboutModes.SelectedItem is Choice choice) AboutChoice.Choose((AboutMode)choice.Value!);
    }

    private void ShowMicrophones()
    {
        var microphones = new List<Choice> { new(null, "Windows default") };
        microphones.AddRange(Microphones.List().Select(m => new Choice(m.Id, m.Name)));
        if (_recording.MicrophoneDevice is { } chosen && microphones.All(m => !Equals(m.Value, chosen))) microphones.Add(new(chosen, "Not connected"));
        var updating = _updating;
        _updating = true;
        MicBox.ItemsSource = microphones;
        MicBox.SelectedItem = microphones.First(m => Equals(m.Value, _recording.MicrophoneDevice));
        _updating = updating;
    }

    private void OnMicList(object? sender, EventArgs e) => ShowMicrophones();

    private void OnMicChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && MicBox.SelectedItem is Choice choice) Send(_recording with { MicrophoneDevice = (string?)choice.Value });
    }

    private void OnVoice(object sender, RoutedEventArgs e)
    {
        var on = VoiceSwitch.IsChecked == true;
        if (_recording.Voice != on) Send(_recording with { Voice = on });
    }

    /// <summary>The handle moves freely, and the length is the nearest 15 seconds.</summary>
    private int SliderLength => (int)(Math.Round(LengthSlider.Value / LengthSlider.TickFrequency) * LengthSlider.TickFrequency);

    private void OnLength(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        LengthNotice.Visibility = Visibility.Collapsed;
        ShowLength(SliderLength);
        if (LengthSlider.IsMouseCaptured) return; // applied on release
        _lengthChanged.Stop();
        _lengthChanged.Start();
    }

    // The slider follows the mouse from anywhere along its length, not only from the handle.
    private void OnSliderDown(object sender, MouseButtonEventArgs e)
    {
        LengthSlider.Focus();
        _lengthChanged.Stop();
        LengthSlider.CaptureMouse();
        FollowMouse(e);
        e.Handled = true;
    }

    private void OnSliderMove(object sender, MouseEventArgs e) { if (LengthSlider.IsMouseCaptured) FollowMouse(e); }
    private void OnSliderUp(object sender, MouseButtonEventArgs e) => LengthSlider.ReleaseMouseCapture();

    private void OnSliderReleased(object sender, MouseEventArgs e)
    {
        var seconds = SliderLength;
        _updating = true;
        LengthSlider.Value = seconds; // settle on the chosen length
        _updating = false;
        if (seconds != _recording.Seconds) Send(_recording with { Seconds = seconds });
    }

    private void FollowMouse(MouseEventArgs e)
    {
        const double handle = 16;
        var part = Math.Clamp((e.GetPosition(LengthSlider).X - handle / 2) / (LengthSlider.ActualWidth - handle), 0, 1);
        LengthSlider.Value = LengthSlider.Minimum + part * (LengthSlider.Maximum - LengthSlider.Minimum);
    }

    private void OnUpdates(object sender, RoutedEventArgs e)
    {
        if (UpdateSwitch.IsChecked != _engine.State!.CheckUpdates) _engine.Send(CommandKind.SetCheckUpdates, value: UpdateSwitch.IsChecked == true);
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        UpdateCheck.IsEnabled = false;
        try
        {
            await Updates.Check();
            _engine.Send(CommandKind.UpdatesChecked);
            UpdateInfo.Text = Updates.Ready() is { } update ? $"ClipThat {update.Version} is ready." : $"You have the latest version, {Updates.Current}.";
        }
        catch (Exception problem) when (problem is System.Net.Http.HttpRequestException or OperationCanceledException or System.IO.IOException or UnauthorizedAccessException) { UpdateInfo.Text = "GitHub didn't answer. Try again later."; }
        UpdateCheck.IsEnabled = true;
    }

    private void OnPreset(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Presets.SelectedItem is not Choice { Value: (ClipResolution resolution, int fps, ClipQuality quality) }) return;
        Send(_recording with { Resolution = resolution, Fps = fps, Quality = quality });
    }

    private void OnChoice(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || new[] { Modes, Resolutions, Rates, Qualities, TalkModes }.Any(l => l.SelectedItem is null)) return;
        Send(_recording with
        {
            Mode = (RecordingMode)((Choice)Modes.SelectedItem).Value!,
            Resolution = (ClipResolution)((Choice)Resolutions.SelectedItem).Value!,
            Fps = (int)((Choice)Rates.SelectedItem).Value!,
            Quality = (ClipQuality)((Choice)Qualities.SelectedItem).Value!,
            Talk = (TalkMode)((Choice)TalkModes.SelectedItem).Value!,
        });
    }

    private void Send(RecordingSettings settings)
    {
        _recording = settings;
        _engine.Send(CommandKind.SetRecording, recording: settings);
    }

    private void OnKeyButton(object sender, RoutedEventArgs e)
    {
        StopListening();
        _listening = (Button)sender;
        _listening.Content = "Press a key";
        _listening.Focus();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_listening is null) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_listening == TalkButton)
        {
            if (key == Key.Escape) StopListening();
            else SetTalkKey(KeyInterop.VirtualKeyFromKey(key));
            return;
        }
        if (key == Key.Escape) { StopListening(); return; }
        if (ReadKey(e) is not var (code, modifiers)) return;
        var extra = MoreKeys.IndexOf(_listening);
        var problem = !KeyNames.Allowed(code, modifiers) ? "Add Ctrl or Alt to use that key." : TakenBy(code, modifiers, _listening);
        if (problem is not null)
        {
            var notice = extra >= 0 ? MoreKeys.NoticeOf(extra) : _listening == BookmarkButton ? BookmarkNotice : KeyNotice;
            notice.Text = problem;
            notice.Visibility = Visibility.Visible;
            return;
        }
        if (extra >= 0)
        {
            var keys = new ClipKeys(_recording.ExtraKeys);
            keys[extra] = keys[extra] with { Key = code, Modifiers = modifiers };
            Send(_recording with { ExtraKeys = keys });
        }
        else Send(_listening == BookmarkButton ? _recording with { BookmarkKey = code, BookmarkModifiers = modifiers } : _recording with { Key = code, Modifiers = modifiers });
        StopListening();
    }

    /// <summary>The key with what is held next to it, or null while only Ctrl, Alt or Shift is down.</summary>
    internal static (int Code, KeyModifiers Modifiers)? ReadKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return null;
        var held = Keyboard.Modifiers;
        return (KeyInterop.VirtualKeyFromKey(key), (held.HasFlag(ModifierKeys.Alt) ? KeyModifiers.Alt : 0) | (held.HasFlag(ModifierKeys.Control) ? KeyModifiers.Ctrl : 0) | (held.HasFlag(ModifierKeys.Shift) ? KeyModifiers.Shift : 0));
    }

    /// <summary>Why a key can't be the main clip key, or null when it can.</summary>
    internal static string? ProblemWith(RecordingSettings recording, int key, KeyModifiers modifiers) =>
        !KeyNames.Allowed(key, modifiers) ? "Add Ctrl or Alt to use that key."
        : recording.ExtraKeys.Any(k => (k.Key, k.Modifiers) == (key, modifiers)) ? "That is already another clip key."
        : (key, modifiers) == (recording.BookmarkKey, recording.BookmarkModifiers) ? "That is already your bookmark key."
        : recording.Microphone && recording.Talk != TalkMode.Always && modifiers == 0 && key == recording.TalkKey ? "That is already your microphone key." : null;

    /// <summary>Says what a key is already used for. Two uses of one key would leave one of them doing nothing.</summary>
    private string? TakenBy(int key, KeyModifiers modifiers, Button? except)
    {
        var extra = MoreKeys.IndexOf(except);
        if (except != KeyButton && (key, modifiers) == (_recording.Key, _recording.Modifiers)) return "That is already your clip key.";
        if (_recording.ExtraKeys.Where((k, i) => i != extra && (k.Key, k.Modifiers) == (key, modifiers)).Any()) return "That is already another clip key.";
        if (except != BookmarkButton && (key, modifiers) == (_recording.BookmarkKey, _recording.BookmarkModifiers)) return "That is already your bookmark key.";
        if (except != TalkButton && _recording.Microphone && _recording.Talk != TalkMode.Always && modifiers == 0 && key == _recording.TalkKey) return "That is already your microphone key.";
        return null;
    }

    private void OnBookmarkClear(object sender, RoutedEventArgs e) => Send(_recording with { BookmarkKey = 0, BookmarkModifiers = 0 });

    // Extra mouse buttons are popular for talking. The left and right ones are not offered.
    private void OnTalkMouse(object sender, MouseButtonEventArgs e)
    {
        var button = e.ChangedButton switch { MouseButton.Middle => 0x04, MouseButton.XButton1 => 0x05, MouseButton.XButton2 => 0x06, _ => 0 };
        if (_listening != TalkButton || button == 0) return;
        e.Handled = true;
        SetTalkKey(button);
    }

    private void SetTalkKey(int key)
    {
        if ((KeyNames.CanTalk(key) ? TakenBy(key, 0, TalkButton) : "That key can't be used.") is { } problem)
        {
            TalkNotice.Text = problem;
            TalkNotice.Visibility = Visibility.Visible;
            return;
        }
        Send(_recording with { TalkKey = key });
        StopListening();
    }

    private void OnKeyCancelled(object sender, KeyboardFocusChangedEventArgs e) => StopListening();

    private void StopListening()
    {
        KeyNotice.Visibility = TalkNotice.Visibility = BookmarkNotice.Visibility = Visibility.Collapsed;
        if (MoreKeys.IndexOf(_listening) is >= 0 and var extra) MoreKeys.NoticeOf(extra).Visibility = Visibility.Collapsed;
        if (_listening is null) return;
        _listening = null;
        Refresh();
    }

    private void OnSetup(object sender, RoutedEventArgs e) => OpenSetup?.Invoke();
    private void OnChangeFolder(object sender, RoutedEventArgs e) => ChangeFolder?.Invoke();

    private void OnStart(object sender, RoutedEventArgs e)
    {
        var on = StartSwitch.IsChecked == true;
        if (_engine.State!.StartWithWindows != on) _engine.Send(CommandKind.SetStartWithWindows, value: on);
    }
}
