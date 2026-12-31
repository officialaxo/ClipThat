using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using ClipThat.Core;

namespace ClipThat.App;

public partial class MainWindow : AppWindow
{
    private readonly EngineClient _engine = new();
    private ClipsPage? _clips;
    private GamesPage? _games;
    private SettingsPage? _settings;
    private AboutPage? _about;
    private bool _updating;
    private string? _updateProblem;

    public MainWindow()
    {
        InitializeComponent();
        _engine.StateChanged += OnState;
        _engine.QuitRequested += () => Application.Current.Shutdown();
        _engine.Unavailable += () => StatusText.Text = "Detection isn't running";
        ShowAbout();
        AboutChoice.Changed += ShowAbout;
        Loaded += (_, _) => _engine.Start();
    }

    private void OnState()
    {
        if (_clips is null)
        {
            (_clips, _games, _settings) = (new(_engine), new(_engine), new(_engine));
            _settings.ChangeFolder += () => { ClipsTab.IsChecked = true; _clips.ChooseFolder(); };
            _settings.OpenSetup += () => { ClipsTab.IsChecked = true; _clips.OpenSetup(); };
            if (GamesTab.IsChecked != true && SettingsTab.IsChecked != true && AboutTab.IsChecked != true) ClipsTab.IsChecked = true;
            ShowPage();
        }
        var game = _engine.State!.Current;
        StatusText.Text = game?.Name ?? "No game running";
        Problem.Text = _engine.State.Problem;
        Problem.Visibility = _engine.State.Problem is null ? Visibility.Collapsed : Visibility.Visible;
        AdminPanel.Visibility = _engine.State.AdminGame ? Visibility.Visible : Visibility.Collapsed;
        ShowUpdate();
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, game is null ? "Bar" : "Good");
    }

    private void ShowUpdate()
    {
        var state = _engine.State!;
        UpdatePanel.Visibility = state.Update is null ? Visibility.Collapsed : Visibility.Visible;
        if (_updating) return;
        UpdateButton.Content = _updateProblem is null ? "Update" : "Try again";
        UpdateButton.IsEnabled = state.Current is null;
        UpdateText.Text = state.Current is not null ? $"ClipThat {state.Update} is ready. You can install it after your game." : _updateProblem ?? $"ClipThat {state.Update} is ready. It closes for a moment and opens again.";
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_updating || Updates.Ready() is not { } update) return;
        (_updating, _updateProblem, UpdateButton.IsEnabled) = (true, null, false);
        UpdateText.Text = $"Downloading ClipThat {update.Version}";
        try
        {
            await using var installer = await Updates.Download(update, new Progress<double>(done => UpdateButton.Content = $"{done:P0}"));
            if (_engine.State?.Current is not null) return; // a game was opened in the meantime
            if (Application.Current.Windows.OfType<Editor.EditorWindow>().Any()) { _updateProblem = "Close the editor, then try again."; return; }
            UpdateText.Text = $"Installing ClipThat {update.Version}";
            using var setup = Process.Start(new ProcessStartInfo(installer.Name, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false });
            await setup!.WaitForExitAsync(); // it closes this window, unless something goes wrong
            _updateProblem = "The update wasn't installed.";
        }
        catch (Exception problem) when (problem is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _updateProblem = problem is HttpRequestException or OperationCanceledException ? "GitHub can't be reached. Check your internet connection." : "The update couldn't be downloaded.";
        }
        catch (InvalidDataException) { _updateProblem = "The download was damaged, so it wasn't installed."; }
        finally { _updating = false; ShowUpdate(); }
    }

    private async void OnAdministrator(object sender, RoutedEventArgs e)
    {
        AdminButton.IsEnabled = false;
        await _engine.RestartAsAdministrator();
        AdminButton.IsEnabled = true;
    }

    private void OnTab(object sender, RoutedEventArgs e) => ShowPage();

    private void ShowAbout() => AboutTab.Visibility = AboutChoice.Visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPage()
    {
        if (AboutTab.IsChecked == true) { Page.Content = _about ??= new(); AboutChoice.MarkRead(); }
        if (_clips is null) return;
        if (ClipsTab.IsChecked == true) { _clips.Refresh(); Page.Content = _clips; }
        if (GamesTab.IsChecked == true) Page.Content = _games;
        if (SettingsTab.IsChecked == true) Page.Content = _settings;
    }

    public void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }
}
