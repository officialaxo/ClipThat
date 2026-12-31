using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ClipThat.App.Editor;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>The rows under Sound and voice that choose what goes into clips and how loud it is there.</summary>
public sealed class SoundRows : StackPanel
{
    private const double SliderWidth = 270, ButtonsWidth = 100;

    private readonly List<(VolumeRow Row, Func<RecordingSettings, int> Volume)> _volumes = [];
    private RecordingSettings _shown = new();
    private string? _built;
    private bool _moving;

    /// <summary>Raised with the new settings once the user is done with a change.</summary>
    public event Action<RecordingSettings>? Changed;

    public void Show(RecordingSettings settings)
    {
        if (_moving) return; // the user is dragging a volume
        _shown = settings;
        var wanted = string.Join("|", settings.Apps.Select(a => $"{a.Program}/{a.Name}/{a.Path}/{a.Enabled}")) + settings.Microphone;
        if (wanted != _built) Build();
        _built = wanted;
        ShowVolumes();
    }

    private void ShowVolumes()
    {
        foreach (var (row, volume) in _volumes) row.Show(volume(_shown) / 100.0);
    }

    private void Build()
    {
        Children.Clear();
        _volumes.Clear();
        Add("Game", null, "\uE7FC", s => s.GameVolume, (s, v) => s with { GameVolume = v }, true, null, null);
        Add("Microphone", null, "\uE720", s => s.MicrophoneVolume, (s, v) => s with { MicrophoneVolume = v }, _shown.Microphone,
            on => _shown with { Microphone = on }, null);
        foreach (var app in _shown.Apps)
        {
            var program = app.Program;
            SoundApps Replace(RecordingSettings s, Func<SoundApp, SoundApp> change) => new(s.Apps.Select(a => a.Program == program ? change(a) : a));
            Add(app.Name, IconFor(app), "\uE767", s => s.Apps.FirstOrDefault(a => a.Program == program)?.Volume ?? 100,
                (s, v) => s with { Apps = Replace(s, a => a with { Volume = v }) }, app.Enabled,
                on => _shown with { Apps = Replace(_shown, a => a with { Enabled = on }) },
                () => _shown with { Apps = new(_shown.Apps.Where(a => a.Program != program)) });
        }
        var add = new Button { Content = "Add app", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsEnabled = _shown.Apps.Count < SoundApps.Most };
        add.SetResourceReference(BackgroundProperty, "Line");
        add.Click += (_, _) => AddApp();
        Children.Add(new Border { Style = (Style)FindResource("SettingRow"), Child = add });
    }

    private void Add(string name, ImageSource? icon, string glyph, Func<RecordingSettings, int> volume, Func<RecordingSettings, int, RecordingSettings> change,
        bool on, Func<bool, RecordingSettings>? toggle, Func<RecordingSettings>? remove)
    {
        var row = new DockPanel();
        var buttons = new DockPanel { Width = ButtonsWidth, LastChildFill = false };
        DockPanel.SetDock(buttons, Dock.Right);
        if (toggle is not null)
        {
            var box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = on };
            AutomationProperties.SetName(box, $"Record {name}");
            DockPanel.SetDock(box, Dock.Right);
            box.Click += (_, _) => Apply(toggle(box.IsChecked == true));
            buttons.Children.Add(box);
        }
        if (remove is not null)
        {
            var bin = new Button { Style = (Style)FindResource("Quiet"), Content = "\uE74D", FontFamily = new FontFamily("Segoe MDL2 Assets"), Margin = new Thickness(0, -6, 4, -6) };
            AutomationProperties.SetName(bin, $"Remove {name}");
            DockPanel.SetDock(bin, Dock.Right);
            bin.Click += (_, _) => Apply(remove());
            buttons.Children.Add(bin);
        }
        row.Children.Add(buttons);

        VolumeRow? slider = null;
        slider = new VolumeRow($"{name} volume", v =>
        {
            _moving = true;
            _shown = change(_shown, (int)Math.Round(v * 100));
            slider!.Show(v);
        }, () =>
        {
            if (!_moving) return;
            _moving = false;
            Changed?.Invoke(_shown);
        }) { Width = SliderWidth, VerticalAlignment = VerticalAlignment.Center, Visibility = on ? Visibility.Visible : Visibility.Hidden };
        DockPanel.SetDock(slider, Dock.Right);
        row.Children.Add(slider);
        _volumes.Add((slider, volume));

        FrameworkElement picture = icon is not null ? new Image { Source = icon, Width = 24, Height = 24 }
            : new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Width = 24, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        picture.Margin = new Thickness(0, 0, 12, 0);
        picture.Opacity = on ? 1 : 0.45;
        row.Children.Add(picture);
        row.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("SettingName"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0), Opacity = on ? 1 : 0.45 });
        Children.Add(new Border { Style = (Style)FindResource(Children.Count == 0 ? "FirstRow" : "SettingRow"), Child = row });
    }

    private void Apply(RecordingSettings settings)
    {
        Show(settings);
        Changed?.Invoke(settings);
    }

    /// <summary>Apps such as Discord move to a new folder with every update, so look for the running one when the old file is gone.</summary>
    private static ImageSource? IconFor(SoundApp app)
    {
        var path = app.Path;
        if (!File.Exists(path)) path = WindowProbe.OpenWindows().FirstOrDefault(w => Path.GetFileName(w.Path).Equals(app.Program, StringComparison.OrdinalIgnoreCase))?.Path ?? path;
        return ProgramIcon.For(path);
    }

    private void AddApp()
    {
        var dialog = new AddGameWindow(_shown.Apps) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.SelectedPath is not { } path) return;
        var program = Path.GetFileName(path);
        var others = _shown.Apps.Where(a => !a.Program.Equals(program, StringComparison.OrdinalIgnoreCase));
        Apply(_shown with { Apps = new([.. others, new SoundApp(program, GameClassifier.NameFor(path), path)]) });
    }
}
