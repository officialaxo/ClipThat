using System.Windows;
using ClipThat.Core;

namespace ClipThat.App;

public partial class App : Application
{
    private Mutex? _single;
    private EventWaitHandle? _show;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, AppPaths.AppShowEvent);
        _single = new Mutex(true, AppPaths.AppMutex, out var first);
        if (!first && OldVersion.CloseWindow())
        {
            _single.Dispose();
            _single = new Mutex(true, AppPaths.AppMutex, out first);
        }
        if (!first)
        {
            _show.Set();
            Shutdown();
            return;
        }

        Themes.Theme.Load();
        SmallCopy.Clean(TimeSpan.FromDays(1));
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.BringForward), null, Timeout.Infinite, executeOnlyOnce: false);
    }
}
