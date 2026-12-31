using System.Text.Json;

namespace ClipThat.Core;

public static class SettingsStore
{
    public static Settings Load(string file)
    {
        if (!File.Exists(file)) return new Settings();
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllBytes(file), SettingsJson.Default.Settings) ?? new Settings();
            settings.Games = settings.Games?.Where(g => g is { Key: not null, Name: not null, Path: not null }).ToList() ?? [];
            settings.Recording = (settings.Recording ?? new RecordingSettings()).Validated();
            settings.StorageLimit = settings.StorageLimit <= 0 ? 0 : Math.Max(settings.StorageLimit, StoragePlan.Smallest);
            return settings;
        }
        catch (JsonException)
        {
            // Keep the damaged file for recovery instead of overwriting it.
            File.Move(file, file + ".damaged", overwrite: true);
            return new Settings();
        }
    }

    /// <summary>Writes to a temporary file first, so a crash or power loss cannot leave half a file.</summary>
    public static void Save(string file, Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(stream, settings, SettingsJson.Default.Settings);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, file, overwrite: true);
    }
}
