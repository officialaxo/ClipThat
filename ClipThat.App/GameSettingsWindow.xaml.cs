using System.Windows;
using System.Windows.Controls;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>What one game does differently from the Settings page.</summary>
public partial class GameSettingsWindow : AppWindow
{
    private sealed record Choice(object? Value, string Name) { public override string ToString() => Name; }

    private static readonly Choice[] Modes = [new(RecordingMode.QuickClip, "Quick Clip"), new(RecordingMode.FullSession, "Full session")];
    private static readonly Choice[] Resolutions = [new(ClipResolution.P720, "720p"), new(ClipResolution.P1080, "1080p"), new(ClipResolution.P1440, "1440p"), new(ClipResolution.Game, "Same as game")];
    private static readonly Choice[] Rates = [new(30, "30 FPS"), new(60, "60 FPS")];
    private static readonly Choice[] Qualities = [new(ClipQuality.Low, "Low"), new(ClipQuality.Medium, "Medium"), new(ClipQuality.High, "High")];
    private static readonly Choice[] Voice = [new(true, "On"), new(false, "Off")];

    private readonly string _usualLength;

    /// <summary>The choices, or null when the game now follows the usual settings in everything.</summary>
    public GameSettings? Result { get; private set; }

    public GameSettingsWindow(GameEntry game, RecordingSettings usual)
    {
        InitializeComponent();
        Heading.Text = game.Name;
        var own = game.Own ?? new();
        Fill(ModeBox, Modes, own.Mode, usual.Mode);
        Fill(ResolutionBox, Resolutions, own.Resolution, usual.Resolution);
        Fill(RateBox, Rates, own.Fps, usual.Fps);
        Fill(QualityBox, Qualities, own.Quality, usual.Quality);
        Fill(MicBox, Voice, own.Microphone, usual.Microphone);
        _usualLength = $"Usual ({ClipLength.Name(usual.Seconds)})";
        LengthBox.ItemsSource = SettingsPage.Suggested.Select(ClipLength.Name).Prepend(_usualLength).ToList();
        LengthBox.Text = own.Seconds is { } seconds ? ClipLength.Name(seconds) : _usualLength;
        ResetButton.Visibility = game.Own is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string NameOf(Choice[] choices, object value) => choices.First(c => c.Value!.Equals(value)).Name;

    private static void Fill(ComboBox box, Choice[] choices, object? own, object usual)
    {
        box.ItemsSource = choices.Prepend(new(null, $"Usual ({NameOf(choices, usual)})")).ToList();
        box.SelectedItem = box.Items.Cast<Choice>().First(c => Equals(c.Value, own));
    }

    private static object? Chosen(ComboBox box) => ((Choice)box.SelectedItem).Value;

    /// <summary>What a game does differently, in one line.</summary>
    public static string Summary(GameSettings? own)
    {
        if (own is null) return "";
        List<string> parts = [];
        if (own.Mode is { } mode) parts.Add(NameOf(Modes, mode));
        if (own.Seconds is { } seconds) parts.Add(ClipLength.Name(seconds));
        if (own.Resolution is { } resolution) parts.Add(NameOf(Resolutions, resolution));
        if (own.Fps is { } fps) parts.Add($"{fps} FPS");
        if (own.Quality is { } quality) parts.Add($"{NameOf(Qualities, quality)} quality");
        if (own.Microphone is { } voice) parts.Add(voice ? "Voice on" : "Voice off");
        return string.Join(", ", parts);
    }

    private void OnReset(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        int? seconds = null;
        if (LengthBox.Text.Trim() is { Length: > 0 } text && text != _usualLength)
        {
            if (!ClipLength.TryParse(text, out var typed)) { Notice.Visibility = Visibility.Visible; return; }
            seconds = typed;
        }
        Result = new GameSettings((RecordingMode?)Chosen(ModeBox), seconds, (ClipResolution?)Chosen(ResolutionBox), (int?)Chosen(RateBox), (ClipQuality?)Chosen(QualityBox), (bool?)Chosen(MicBox)).OrNothing();
        DialogResult = true;
    }
}
