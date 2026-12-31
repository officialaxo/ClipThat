using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClipThat.Engine.Recording;

/// <summary>A Windows media or graphics call failed.</summary>
internal sealed class MediaException(string what, int code) : Exception($"{what} (0x{code:X8})")
{
    public int Code => code;

    /// <summary>What went wrong, in words for the user.</summary>
    public string What => what;
}

/// <summary>Calls Windows interfaces directly by position in their method table, which keeps the engine free of extra libraries.</summary>
internal static unsafe class Com
{
    public static void* Method(nint instance, int index) => (*(void***)instance)[index];

    public static void Check(int result, string what)
    {
        if (result < 0) throw new MediaException(what, result);
    }

    public static int TryQuery(nint instance, Guid type, out nint result)
    {
        nint found = 0;
        var code = ((delegate* unmanaged<nint, Guid*, nint*, int>)Method(instance, 0))(instance, &type, &found);
        result = found;
        return code;
    }

    public static nint Query(nint instance, Guid type, string what)
    {
        Check(TryQuery(instance, type, out var result), what);
        return result;
    }

    public static void Release(ref nint instance)
    {
        var old = instance;
        instance = 0;
        if (old != 0) ((delegate* unmanaged<nint, uint>)Method(old, 2))(old);
    }

    public static void AddRef(nint instance) => ((delegate* unmanaged<nint, uint>)Method(instance, 1))(instance);
}

/// <summary>The Windows performance clock in 100 nanosecond units, shared by video and sound.</summary>
internal static class Clock
{
    public const long Second = 10_000_000, Millisecond = 10_000;
    public static long Now => Stopwatch.Frequency == Second
        ? Stopwatch.GetTimestamp()
        : (long)((Int128)Stopwatch.GetTimestamp() * Second / Stopwatch.Frequency);
}
