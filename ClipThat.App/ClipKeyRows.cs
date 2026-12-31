using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>The extra clip keys, each with its own length, and the button that adds one.</summary>
public sealed class ClipKeyRows : StackPanel
{
    private sealed record Row(Button Key, ComboBox Length, TextBlock Notice);

    private const string BadLength = "Type a length like 45 sec or 2 min.";
    private readonly List<Row> _rows = [];
    private ClipKeys _keys = [];
    private bool _built;

    public event Action<ClipKeys>? Changed;
    /// <summary>A key button that was just made, so the page can give it the same behavior as its own.</summary>
    public event Action<Button>? Made;
    /// <summary>A new key was added and still needs a key.</summary>
    public event Action<Button>? Added;

    public int IndexOf(Button? button) => _rows.FindIndex(r => r.Key == button);
    public TextBlock NoticeOf(int index) => _rows[index].Notice;

    /// <param name="listening">The button that is waiting for a key, whose words stay as they are.</param>
    public void Show(ClipKeys keys, Button? listening)
    {
        _keys = keys;
        if (!_built || _rows.Count != keys.Count) Build();
        for (var i = 0; i < keys.Count; i++)
        {
            if (_rows[i].Key != listening) _rows[i].Key.Content = NameOf(keys[i].Key, keys[i].Modifiers);
            if (!_rows[i].Length.IsKeyboardFocusWithin) ShowLength(i);
        }
    }

    public static string NameOf(int key, KeyModifiers modifiers) => key == 0 ? "Choose key" : KeyNames.For(key, modifiers);

    private void Build()
    {
        _built = true;
        Children.Clear();
        _rows.Clear();
        for (var i = 0; i < _keys.Count; i++) AddRow(i);
        if (_keys.Count >= ClipKeys.Most) return;
        var add = new Button { Content = "Add clip key", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        add.SetResourceReference(Control.BackgroundProperty, "Line");
        add.Click += (_, _) =>
        {
            Changed?.Invoke(new ClipKeys([.. _keys, new ClipKey(0, KeyModifiers.None, 120)]));
            Added?.Invoke(_rows[^1].Key);
        };
        Children.Add(new Border { Style = (Style)FindResource("SettingRow"), Child = add });
    }

    private void AddRow(int index)
    {
        var name = $"Clip key {index + 2}";
        var remove = new Button { Style = (Style)FindResource("Quiet"), Content = "\uE711", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Margin = new Thickness(6, 0, -8, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(remove, $"Remove {name}");
        remove.Click += (_, _) => { var keys = new ClipKeys(_keys); keys.RemoveAt(index); Changed?.Invoke(keys); };

        var length = new ComboBox { Width = 150, Margin = new Thickness(8, 0, 0, 0), IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true, ItemsSource = SettingsPage.Suggested.Select(ClipLength.Name).ToList() };
        AutomationProperties.SetName(length, $"{name} length");
        length.PreviewMouseWheel += SettingsPage.PassWheel;
        length.DropDownClosed += (_, _) => Apply(index);
        length.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (!length.IsKeyboardFocusWithin) Apply(index);
            else if (Mouse.LeftButton == MouseButtonState.Pressed) Dispatcher.BeginInvoke(() => length.IsDropDownOpen = true, DispatcherPriority.Input);
        };
        length.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Escape) ShowLength(index);
            if (length.IsDropDownOpen) length.IsDropDownOpen = false; // applies it
            else Apply(index);
        };

        var key = new Button { MinWidth = 110, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        key.SetResourceReference(Control.BackgroundProperty, "Line");
        AutomationProperties.SetName(key, name);
        Made?.Invoke(key);

        var notice = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed };
        notice.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Style = (Style)FindResource("SettingName"), Text = name }, notice } };
        var row = new DockPanel();
        foreach (var part in new UIElement[] { remove, length, key }) { DockPanel.SetDock(part, Dock.Right); row.Children.Add(part); }
        row.Children.Add(words);
        Children.Add(new Border { Style = (Style)FindResource("SettingRow"), Child = row });
        _rows.Add(new Row(key, length, notice));
    }

    private void ShowLength(int index)
    {
        _rows[index].Length.SelectedIndex = -1; // so picking the same suggestion again still counts
        _rows[index].Length.Text = ClipLength.Name(_keys[index].Seconds);
    }

    private void Apply(int index)
    {
        if (index >= _rows.Count || index >= _keys.Count) return; // just removed
        var (_, length, notice) = _rows[index];
        var understood = ClipLength.TryParse(length.Text, out var seconds);
        if (!understood) { notice.Text = BadLength; notice.Visibility = Visibility.Visible; ShowLength(index); return; }
        if (notice.Text == BadLength) notice.Visibility = Visibility.Collapsed;
        if (seconds == _keys[index].Seconds) { ShowLength(index); return; }
        var keys = new ClipKeys(_keys);
        keys[index] = keys[index] with { Seconds = seconds };
        _keys = keys;
        ShowLength(index);
        Changed?.Invoke(keys);
    }
}
