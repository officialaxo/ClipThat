using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipThat.Core;

namespace ClipThat.App;

public partial class GamesPage : UserControl
{
    private sealed record GameRow(string Key, string Name, ImageSource? Icon, bool Enabled, bool Running, string Own)
    {
        public double Fade => Enabled ? 1 : 0.45;
        public string SwitchName => $"Record {Name}";
        public string SettingsName => $"Settings for {Name}";
        public Visibility OwnVisibility => Own.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string RemoveName => $"Remove {Name}";
        public Visibility RunningVisibility => Running ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RemoveVisibility => Running ? Visibility.Collapsed : Visibility.Visible;
    }

    private readonly EngineClient _engine;

    public GamesPage(EngineClient engine)
    {
        InitializeComponent();
        _engine = engine;
        engine.StateChanged += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var state = _engine.State!;
        var rows = state.Games
            .Select(g => (Game: g, Running: state.RunningKeys.Contains(g.Key)))
            .OrderByDescending(r => r.Running).ThenByDescending(r => r.Game.LastPlayed ?? DateTime.MaxValue).ThenBy(r => r.Game.Name)
            .Select(r => new GameRow(r.Game.Key, r.Game.Name, ProgramIcon.For(r.Game.Path), r.Game.Enabled, r.Running, GameSettingsWindow.Summary(r.Game.Own)))
            .ToList();
        if (Games.ItemsSource is List<GameRow> shown && shown.SequenceEqual(rows)) return;
        Games.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static GameRow RowOf(object sender) => (GameRow)((FrameworkElement)sender).DataContext;

    // Also raised when a row is first shown, so only real changes are sent.
    private void OnToggle(object sender, RoutedEventArgs e)
    {
        var on = ((CheckBox)sender).IsChecked == true;
        if (RowOf(sender) is { } row && row.Enabled != on) _engine.Send(CommandKind.SetGameEnabled, row.Key, on);
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        if (_engine.State!.Games.Find(g => g.Key == RowOf(sender).Key) is not { } game) return;
        var window = new GameSettingsWindow(game, _engine.State.Recording) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() == true) _engine.Send(CommandKind.SetGameSettings, game.Key, game: window.Result);
    }

    private void OnRemove(object sender, RoutedEventArgs e) => _engine.Send(CommandKind.RemoveGame, RowOf(sender).Key);

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dialog = new AddGameWindow { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) _engine.Send(CommandKind.AddGame, dialog.SelectedPath);
    }
}
