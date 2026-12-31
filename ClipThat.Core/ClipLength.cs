using System.Globalization;
using System.Text.RegularExpressions;

namespace ClipThat.Core;

public static partial class ClipLength
{
    public static string Name(int seconds) =>
        seconds < 60 ? $"{seconds} sec" : seconds % 60 == 0 ? $"{seconds / 60} min" : $"{seconds / 60} min {seconds % 60} sec";

    /// <summary>Reads what people type, such as "45", "90 sec", "1:30", "2 min" or "1m 30s". Lengths out of range become the nearest allowed one.</summary>
    public static bool TryParse(string? text, out int seconds)
    {
        seconds = 0;
        var match = Pattern().Match(text ?? "");
        if (!match.Success) return false;
        double Part(string name) => match.Groups[name] is { Success: true, Value: var v } ? double.Parse(v.Replace(',', '.'), CultureInfo.InvariantCulture) : 0;

        var plain = Part("plain");
        // No clip is as short as 10 seconds, so a small number on its own means minutes.
        if (plain is >= 1 and <= RecordingSettings.Longest / 60) plain *= 60;
        var total = plain + (Part("m") + Part("cm")) * 60 + Part("s") + Part("cs");
        if (total <= 0) return false;
        seconds = (int)Math.Round(Math.Clamp(total, RecordingSettings.Shortest, RecordingSettings.Longest));
        return true;
    }

    [GeneratedRegex(@"^\s*(?:(?<plain>\d{1,6}(?:[.,]\d+)?)|(?<cm>\d{1,3}):(?<cs>[0-5]?\d)|(?=\d)(?:(?<m>\d{1,6}(?:[.,]\d+)?)\s*m(?:in(?:ute)?s?)?)?\s*(?:(?<s>\d{1,6}(?:[.,]\d+)?)\s*s(?:ec(?:ond)?s?)?)?)\.?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
