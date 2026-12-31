using System.Windows;
using System.Windows.Input;

namespace ClipThat.App;

/// <summary>A window with ClipThat's own title bar. Snapping, resizing and shortcuts still come from Windows.</summary>
public class AppWindow : Window
{
    public AppWindow()
    {
        SetResourceReference(StyleProperty, "AppWindow");
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) =>
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }));
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(this)));
    }
}
