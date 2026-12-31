using ClipThat.Core;

namespace ClipThat.Engine;

internal static class Log
{
    private const long MaxSize = 512 * 1024;
    private static readonly Lock Gate = new();

    public static void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataFolder);
                if (new FileInfo(AppPaths.LogFile) is { Exists: true, Length: > MaxSize })
                    File.Move(AppPaths.LogFile, AppPaths.LogFile + ".old", overwrite: true);
                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
