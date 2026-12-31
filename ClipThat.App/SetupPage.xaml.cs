using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>The steps of the first setup after the clip folder. Each choice counts right away, so skipping keeps what is there.</summary>
public partial class SetupPage : UserControl
{
    private sealed record ModeRow(RecordingMode Value, string Name, string Words) { public override string ToString() => $"{Name}. {Words}"; } // read by screen readers
    private sealed record Microphone(string? Id, string Name) { public override string ToString() => Name; }

    private static readonly string SeenFile = Path.Combine(AppPaths.DataFolder, "setup.txt");

    /// <summary>The setup opens by itself until it has been finished or skipped once, also for someone who used ClipThat before it existed.</summary>
    public static bool Seen { get; private set; } = File.Exists(SeenFile);

    public static void MarkSeen()
    {
        Seen = true;
        try { File.WriteAllText(SeenFile, "seen"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it shows once more next time
    }

    private EngineClient? _engine;
    private RecordingSettings _recording = new();
    private bool _updating, _listening, _last;

    public event Action? Back;
    public event Action? Finished;

    public SetupPage() => InitializeComponent();

    public void Start(EngineClient engine)
    {
        _engine = engine;
        _recording = engine.State!.Recording;
        _updating = true;
        Modes.ItemsSource = new ModeRow[]
        {
            new(RecordingMode.QuickClip, "Quick Clip", $"The clip key saves the last {ClipLength.Name(_recording.Seconds)}."),
            new(RecordingMode.FullSession, "Full session", "The whole game is saved, from start to end. The clip key still saves Quick Clips."),
        };
        Modes.SelectedItem = Modes.Items.Cast<ModeRow>().First(m => m.Value == _recording.Mode);
        VoiceSwitch.IsChecked = _recording.Microphone;
        _updating = false;
        ShowKey();
        ShowMicrophones();
        Show(last: false);
    }

    private void Show(bool last)
    {
        _last = last;
        Step.Text = last ? "3 of 3" : "2 of 3";
        ModeStep.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
        VoiceStep.Visibility = last ? Visibility.Visible : Visibility.Collapsed;
        SkipButton.Visibility = ModeStep.Visibility;
        NextButton.Content = last ? "Done" : "Next";
    }

    private void OnNext(object sender, RoutedEventArgs e) { if (_last) Finished?.Invoke(); else Show(last: true); }
    private void OnBack(object sender, RoutedEventArgs e) { if (_last) Show(last: false); else Back?.Invoke(); }
    private void OnSkip(object sender, RoutedEventArgs e) => Finished?.Invoke();

    private void Send(RecordingSettings settings)
    {
        _recording = settings;
        _engine!.Send(CommandKind.SetRecording, recording: settings);
    }

    private void OnMode(object sender, SelectionChangedEventArgs e) { if (!_updating && Modes.SelectedItem is ModeRow mode) Send(_recording with { Mode = mode.Value }); }

    // ---- Clip key ----

    private void ShowKey()
    {
        _listening = false;
        KeyNotice.Visibility = Visibility.Collapsed;
        KeyButton.Content = KeyNames.For(_recording.Key, _recording.Modifiers);
    }

    private void OnKeyButton(object sender, RoutedEventArgs e)
    {
        KeyButton.Content = "Press a key";
        KeyButton.Focus();
        _listening = true;
    }

    private void OnKeyCancelled(object sender, KeyboardFocusChangedEventArgs e) => ShowKey();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!_listening) return;
        e.Handled = true;
        if (SettingsPage.ReadKey(e) is not var (code, modifiers)) return;
        if (code == KeyInterop.VirtualKeyFromKey(Key.Escape)) { ShowKey(); return; }
        if (SettingsPage.ProblemWith(_recording, code, modifiers) is { } problem)
        {
            KeyNotice.Text = problem;
            KeyNotice.Visibility = Visibility.Visible;
            return;
        }
        Send(_recording with { Key = code, Modifiers = modifiers });
        ShowKey();
    }

    // ---- Microphone ----

    private void ShowMicrophones()
    {
        MicRow.Visibility = _recording.Microphone ? Visibility.Visible : Visibility.Collapsed;
        if (!_recording.Microphone) return;
        List<Microphone> found = [new(null, "Windows default"), .. Microphones.List().Select(m => new Microphone(m.Id, m.Name))];
        if (found.All(m => m.Id != _recording.MicrophoneDevice)) found.Add(new(_recording.MicrophoneDevice, "Not connected"));
        _updating = true;
        MicBox.ItemsSource = found;
        MicBox.SelectedItem = found.First(m => m.Id == _recording.MicrophoneDevice);
        _updating = false;
    }

    private void OnMicList(object? sender, EventArgs e) => ShowMicrophones();
    private void OnMic(object sender, SelectionChangedEventArgs e) { if (!_updating && MicBox.SelectedItem is Microphone chosen) Send(_recording with { MicrophoneDevice = chosen.Id }); }

    private void OnVoice(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        Send(_recording with { Microphone = VoiceSwitch.IsChecked == true });
        ShowMicrophones();
    }
}
