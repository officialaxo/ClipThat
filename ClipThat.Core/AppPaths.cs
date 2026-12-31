using System.Security.Cryptography;
using System.Text;

namespace ClipThat.Core;

public static class AppPaths
{
    /// <summary>CLIPTHAT_DATA redirects everything, so tests never touch real settings.</summary>
    public static string DataFolder { get; } =
        Environment.GetEnvironmentVariable("CLIPTHAT_DATA") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipThat");

    public static string SettingsFile => Path.Combine(DataFolder, "settings.json");
    public static string PreviewFile => Path.Combine(DataFolder, "session.bmp");
    public static string LogFile => Path.Combine(DataFolder, "engine.log");

    /// <summary>Separates pipe and mutex names per user and data folder.</summary>
    public static string InstanceId { get; } = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserDomainName}|{Environment.UserName}|{DataFolder.ToLowerInvariant()}")))[..16];

    /// <summary>Differs for every build, so the window can tell when the engine is from another version.</summary>
    public static string Build { get; } = typeof(AppPaths).Module.ModuleVersionId.ToString("N");

    public static string PipeName => $"ClipThat.Engine.{InstanceId}";
    public static string EngineMutex => $@"Local\ClipThat.Engine.{InstanceId}";
    public static string AppMutex => $@"Local\ClipThat.App.{InstanceId}";
    public static string AppShowEvent => $@"Local\ClipThat.App.Show.{InstanceId}";
    public static string EngineExe => Path.Combine(AppContext.BaseDirectory, "ClipThat.Engine.exe");
    public static string AppExe => Path.Combine(AppContext.BaseDirectory, "ClipThat.exe");
}
