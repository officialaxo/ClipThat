using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace ClipThat.Engine;

/// <summary>One hidden window and one thread. All engine state is touched only from here, and it sleeps when nothing happens.</summary>
internal sealed unsafe partial class MessageLoop
{
    private const uint WmDestroy = 0x0002, WmClose = 0x0010, WmEndSession = 0x0016, WmWork = 0x8001;
    public const uint WmTray = 0x8002;

    private static MessageLoop? s_current;
    private readonly ConcurrentQueue<Action> _work = new();

    public nint Window { get; }
    public Func<uint, nint, nint, bool>? OnMessage { get; set; }
    public Action? OnClosing { get; set; }

    public MessageLoop()
    {
        s_current = this;
        fixed (char* name = "ClipThatEngine")
        {
            var instance = GetModuleHandle(null);
            var definition = new WindowClass { Size = (uint)sizeof(WindowClass), Procedure = &Procedure, Instance = instance, Name = name };
            if (RegisterClassEx(&definition) == 0) throw new InvalidOperationException("Could not register the engine window.");
            Window = CreateWindowEx(0, name, name, 0, 0, 0, 0, 0, 0, 0, instance, 0);
            // Lets the window and Explorer still reach the engine when it runs as administrator.
            foreach (var allowed in new[] { WmClose, RegisterWindowMessage("TaskbarCreated") }) _ = ChangeWindowMessageFilterEx(Window, allowed, 1, 0);
            if (Window == 0) throw new InvalidOperationException("Could not create the engine window.");
        }
    }

    public void Post(Action action)
    {
        _work.Enqueue(action);
        PostMessage(Window, WmWork, 0, 0);
    }

    public void Run()
    {
        Message message;
        while (GetMessage(&message, 0, 0, 0) > 0)
        {
            TranslateMessage(&message);
            DispatchMessage(&message);
        }
    }

    public void Close() => DestroyWindow(Window);

    [UnmanagedCallersOnly]
    private static nint Procedure(nint window, uint message, nint w, nint l)
    {
        var loop = s_current;
        try
        {
            switch (message)
            {
                case WmWork:
                    while (loop!._work.TryDequeue(out var action)) action();
                    return 0;
                case WmClose:
                    DestroyWindow(window);
                    return 0;
                case WmEndSession when w != 0:
                    loop?.OnClosing?.Invoke();
                    return 0;
                case WmDestroy:
                    loop?.OnClosing?.Invoke();
                    PostQuitMessage(0);
                    return 0;
            }
            if (loop?.OnMessage?.Invoke(message, w, l) == true) return 0;
        }
        catch (Exception e)
        {
            // An exception must never cross into Windows code, which would end the process.
            Log.Write($"Error: {e}");
        }
        return DefWindowProc(window, message, w, l);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size, Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public char* Menu;
        public char* Name;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW")] private static partial nint GetModuleHandle(char* name);
    [LibraryImport("user32", EntryPoint = "RegisterClassExW")] private static partial ushort RegisterClassEx(WindowClass* definition);
    [LibraryImport("user32", EntryPoint = "CreateWindowExW")] private static partial nint CreateWindowEx(uint ex, char* className, char* title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32")] private static partial int ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint result);
    [LibraryImport("user32", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string name);
    [LibraryImport("user32")] private static partial int DestroyWindow(nint window);
    [LibraryImport("user32", EntryPoint = "DefWindowProcW")] private static partial nint DefWindowProc(nint window, uint message, nint w, nint l);
    [LibraryImport("user32", EntryPoint = "GetMessageW")] private static partial int GetMessage(Message* message, nint window, uint min, uint max);
    [LibraryImport("user32")] private static partial int TranslateMessage(Message* message);
    [LibraryImport("user32", EntryPoint = "DispatchMessageW")] private static partial nint DispatchMessage(Message* message);
    [LibraryImport("user32", EntryPoint = "PostMessageW")] private static partial int PostMessage(nint window, uint message, nint w, nint l);
    [LibraryImport("user32")] private static partial void PostQuitMessage(int code);
}
