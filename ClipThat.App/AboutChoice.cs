using System.IO;
using ClipThat.Core;

namespace ClipThat.App;

public enum AboutMode { Once, Always, Hidden }

/// <summary>Whether About is in the sidebar. Once means until ClipThat is next opened after reading it.</summary>
public static class AboutChoice
{
    private static readonly string FileName = Path.Combine(AppPaths.DataFolder, "about.txt");
    private static bool _read, _wasRead;

    public static AboutMode Mode { get; private set; }
    public static bool Visible => Mode == AboutMode.Always || Mode == AboutMode.Once && !_wasRead;
    public static event Action? Changed;

    static AboutChoice()
    {
        try
        {
            if (!File.Exists(FileName)) return;
            var text = File.ReadAllText(FileName).Trim();
            _read = _wasRead = text == "read";
            Mode = text switch { "always" => AboutMode.Always, "hidden" => AboutMode.Hidden, _ => AboutMode.Once };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void Choose(AboutMode mode)
    {
        if (mode == Mode) return;
        Mode = mode;
        _read = _wasRead = false;
        Save();
        Changed?.Invoke();
    }

    public static void MarkRead()
    {
        if (Mode != AboutMode.Once || _read) return;
        _read = true;
        Save();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataFolder);
            File.WriteAllText(FileName, Mode switch { AboutMode.Always => "always", AboutMode.Hidden => "hidden", _ => _read ? "read" : "once" });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
