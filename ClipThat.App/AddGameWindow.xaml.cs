using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipThat.Core;
using ClipThat.Engine.Recording;
using Microsoft.Win32;

namespace ClipThat.App;

public partial class AddGameWindow : AppWindow
{
    private sealed record ProgramRow(string Path, string Name, ImageSource? Icon)
    {
        public override string ToString() => Name; // read by screen readers
    }

    public string? SelectedPath { get; private set; }

    public AddGameWindow()
    {
        InitializeComponent();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Programs.ItemsSource = WindowProbe.OpenWindows()
            .Where(w => w.ProcessId != Environment.ProcessId && !PathRules.IsInside(w.Path, windows))
            .DistinctBy(w => w.Path.ToLowerInvariant())
            .Select(w => new ProgramRow(w.Path, GameClassifier.NameFor(w.Path), ProgramIcon.For(w.Path)))
            .OrderBy(p => p.Name)
            .ToList();
    }

    /// <summary>For choosing an app to record sound from. Apps that have played sound come first.</summary>
    public AddGameWindow(SoundApps added) : this()
    {
        Title = "Add app";
        Heading.Text = "Open apps";
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var own = System.IO.Path.GetDirectoryName(Environment.ProcessPath)!;
        Programs.ItemsSource = SoundPrograms.List()
            .Where(p => !PathRules.IsInside(p, windows) && !PathRules.IsInside(p, own))
            .Select(p => new ProgramRow(p, GameClassifier.NameFor(p), ProgramIcon.For(p))).OrderBy(p => p.Name)
            .Concat((List<ProgramRow>)Programs.ItemsSource)
            .DistinctBy(p => System.IO.Path.GetFileName(p.Path).ToLowerInvariant())
            .Where(p => !added.Any(a => a.Program.Equals(System.IO.Path.GetFileName(p.Path), StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) => AddButton.IsEnabled = Programs.SelectedItem is not null;

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        SelectedPath = ((ProgramRow)Programs.SelectedItem).Path;
        DialogResult = true;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) != true) return;
        SelectedPath = dialog.FileName;
        DialogResult = true;
    }
}
