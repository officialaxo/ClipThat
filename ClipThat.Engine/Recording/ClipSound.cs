using System.Runtime.InteropServices;

namespace ClipThat.Engine.Recording;

/// <summary>ClipThat's own sounds: a real clapperboard when a clip is saved, and a low tone when it couldn't be. Never part of a clip, since only the game's sound is recorded.</summary>
internal static unsafe partial class ClipSound
{
    private static readonly byte[] SavedSound = Load("clap.wav");
    private static readonly byte[] FailedSound = Make((330, 0), (247, 0.14));

    public static void Saved() => Play(SavedSound);
    public static void Failed() => Play(FailedSound);

    // Set while testing.
    private static readonly bool Quiet = Environment.GetEnvironmentVariable("CLIPTHAT_QUIET") == "1";

    private static void Play(byte[] wave) { if (!Quiet) fixed (byte* p = wave) PlaySound(p, 0, 4 | 1 | 2); }

    private static byte[] Load(string name)
    {
        using var file = typeof(ClipSound).Assembly.GetManifestResourceStream(name)!;
        var wave = GC.AllocateArray<byte>((int)file.Length, pinned: true); // plays in the background, so it must stay in place
        file.ReadExactly(wave);
        return wave;
    }

    private static byte[] Make(params (double Pitch, double At)[] notes)
    {
        const int rate = 44100, samples = rate * 45 / 100;
        var wave = GC.AllocateArray<byte>(44 + samples * 2, pinned: true);
        using var w = new BinaryWriter(new MemoryStream(wave));
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(samples * 2);
        for (var i = 0; i < samples; i++)
        {
            double value = 0;
            foreach (var (pitch, at) in notes)
            {
                var t = (double)i / rate - at;
                if (t < 0) continue;
                value += Math.Sin(2 * Math.PI * pitch * t) * Math.Min(1, t * 200) * Math.Exp(-t * 14);
            }
            var fade = Math.Min(1, (samples - i) / 1000.0);
            w.Write((short)(value * fade * 7000));
        }
        return wave;
    }

    [LibraryImport("winmm", EntryPoint = "PlaySoundW")] private static partial int PlaySound(byte* sound, nint module, uint flags);
}
