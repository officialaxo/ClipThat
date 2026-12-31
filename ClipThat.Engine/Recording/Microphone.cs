using System.Runtime.InteropServices;
using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>Records the microphone, all the time or as a key allows.</summary>
internal sealed unsafe partial class Microphone : SoundCapture
{
    private const string CaptureDevices = "{2eef81be-33fa-4800-9670-1cd474972c3f}";
    private const long ReleaseTime = 200 * Clock.Millisecond; // keeps the end of the last word

    private readonly string? _device;
    private readonly TalkMode _mode;
    private readonly int _talkKey;
    private static volatile bool s_muted;
    private readonly Action<string?> _report;
    private readonly SoundOutput? _listener;
    private short[] _buffer = new short[4096];
    private long _heldAt = long.MinValue / 2;
    private bool _open, _wasDown = true;

    /// <summary>For PressToMute. Shared, so nobody is unmuted when the recording starts over in the middle of a game.</summary>
    public static bool Muted { get => s_muted; set => s_muted = value; }
    public static Action<bool>? MuteChanged { get; set; }

    /// <param name="listener">Hears everything, even while clips do not.</param>
    public Microphone(string? device, TalkMode mode, int talkKey, long start, SoundOutput output, Action<string?> report, SoundOutput? listener) : base("Microphone", start, output)
    {
        (_device, _mode, _talkKey, _report, _listener) = (device, mode, talkKey, report, listener);
        _open = mode != TalkMode.PushToTalk && !(mode == TalkMode.PressToMute && Muted);
        Begin();
    }

    // The plain device type follows the Windows default, even when it changes.
    protected override void Open() => Open(_device is null ? CaptureDevices : $@"\\?\SWD#MMDEVAPI#{_device}#{CaptureDevices}");

    protected override void Opened() { Log.Write("Microphone started"); _report(null); }

    protected override void Failed(MediaException e)
    {
        base.Failed(e);
        _report(e.Code == unchecked((int)0x80070005) ? "Windows is blocking the microphone" : "The microphone isn't connected");
    }

    protected override ReadOnlySpan<short> Prepare(ReadOnlySpan<short> samples)
    {
        _listener?.Invoke(samples);
        if (_mode == TalkMode.Always) return samples;
        var now = Clock.Now;
        var down = GetAsyncKeyState(_talkKey) < 0;
        if (down) _heldAt = now;
        if (_mode == TalkMode.PressToMute && down && !_wasDown)
        {
            Muted = !Muted;
            MuteChanged?.Invoke(Muted);
        }
        _wasDown = down;
        var open = _mode switch { TalkMode.PushToTalk => now - _heldAt < ReleaseTime, TalkMode.HoldToMute => !down, _ => !Muted };
        if (open && _open) return samples;
        if (_buffer.Length < samples.Length) _buffer = new short[samples.Length];
        var result = _buffer.AsSpan(0, samples.Length);
        if (open == _open) result.Clear();
        else for (var i = 0; i < samples.Length; i++) // fades, because a sudden cut clicks
        {
            var part = (float)i / samples.Length;
            result[i] = (short)(samples[i] * (open ? part : 1 - part));
        }
        _open = open;
        return result;
    }

    [LibraryImport("user32")] private static partial short GetAsyncKeyState(int key);
}
