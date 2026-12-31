using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ClipThat.App;

public partial class MoveWindow : AppWindow
{
    private readonly string _folder;

    public string? Target { get; private set; }

    public MoveWindow(string clipFolder, IEnumerable<string> games)
    {
        InitializeComponent();
        _folder = clipFolder;
        GameList.ItemsSource = games.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) => MoveButton.IsEnabled = GameList.SelectedItem is not null;
    private void OnDouble(object sender, MouseButtonEventArgs e) { if (GameList.SelectedItem is not null) OnMove(sender, e); }

    private void OnMove(object sender, RoutedEventArgs e)
    {
        Target = Path.Combine(_folder, (string)GameList.SelectedItem);
        DialogResult = true;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) != true) return;
        Target = Path.TrimEndingDirectorySeparator(dialog.FolderName);
        DialogResult = true;
    }
}
