using System.Runtime.InteropServices;

namespace ClipThat.Engine;

internal sealed unsafe partial class TrayIcon : IDisposable
{
    private readonly nint _window;
    private readonly nint _icon;
    private readonly uint _taskbarCreated;
    private string _tooltip = "ClipThat";

    public Action? Open { get; init; }
    public Action? Quit { get; init; }

    public TrayIcon(nint window)
    {
        _window = window;
        _icon = LoadImage(GetModuleHandle(0), 32512, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        Notify(0);
    }

    public void SetTooltip(string text)
    {
        if (text == _tooltip) return;
        _tooltip = text;
        Notify(1);
    }

    public bool Handle(uint message, nint l)
    {
        if (message == _taskbarCreated) { Notify(0); return true; } // Explorer restarted
        if (message != MessageLoop.WmTray) return false;
        switch ((uint)l & 0xFFFF)
        {
            case 0x0202: Open?.Invoke(); break;  // left click
            case 0x0205: ShowMenu(); break;      // right click
        }
        return true;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, 1, "Open ClipThat");
        AppendMenu(menu, 0, 2, "Quit");
        SetMenuDefaultItem(menu, 1, 0);
        GetCursorPos(out var point);
        SetForegroundWindow(_window); // lets the menu close when the user clicks elsewhere
        var choice = TrackPopupMenu(menu, 0x0100 | 0x0002, point.X, point.Y, 0, _window, 0);
        DestroyMenu(menu);
        if (choice == 1) Open?.Invoke();
        if (choice == 2) Quit?.Invoke();
    }

    private void Notify(uint action)
    {
        var data = new IconData { Size = (uint)sizeof(IconData), Window = _window, Id = 1, Flags = 1 | 2 | 4, Callback = MessageLoop.WmTray, Icon = _icon };
        var text = _tooltip.AsSpan(0, Math.Min(_tooltip.Length, 127));
        text.CopyTo(new Span<char>(data.Tip, 128));
        ShellNotifyIcon(action, &data);
    }

    public void Dispose() => Notify(2);

    [StructLayout(LayoutKind.Sequential)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

    [LibraryImport("shell32", EntryPoint = "Shell_NotifyIconW")] private static partial int ShellNotifyIcon(uint action, IconData* data);
    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW")] private static partial nint GetModuleHandle(nint name);
    [LibraryImport("user32", EntryPoint = "LoadImageW")] private static partial nint LoadImage(nint instance, nint name, uint type, int w, int h, uint flags);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string name);
    [LibraryImport("user32")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)] private static partial int AppendMenu(nint menu, uint flags, nint id, string text);
    [LibraryImport("user32")] private static partial int SetMenuDefaultItem(nint menu, uint item, uint byPosition);
    [LibraryImport("user32")] private static partial int GetCursorPos(out Point point);
    [LibraryImport("user32")] private static partial int SetForegroundWindow(nint window);
    [LibraryImport("user32")] private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [LibraryImport("user32")] private static partial int DestroyMenu(nint menu);
}
