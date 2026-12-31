using System.Runtime.InteropServices;

namespace ClipThat.Engine.Recording;

/// <summary>The parts of Windows Media Foundation used for encoding.</summary>
internal static unsafe partial class Media
{
    public static readonly Guid
        MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"),
        FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
        Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"),
        Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93"),
        Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"), Range = new("c21b8ee5-b956-4071-8daf-325edf5cab11"),
        SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3"),
        Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), SampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        SampleBits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), AvgBytes = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"),
        BlockAlign = new("322de230-9eeb-43bd-ab7a-ff412251541d"), AacPayload = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188"),
        AsyncUnlock = new("e5666d6b-3422-4eb6-a421-da7db1f8e207"), AdapterLuid = new("1d39518c-e220-4da8-a07f-ba172552d6b1"),
        Video = Format("vids"), Audio = Format("auds"), Nv12 = Format("NV12"), H264 = Format("H264"),
        Pcm = Format(1), Aac = Format(0x1610),
        Transform = new("bf94c121-5b05-4e6f-8000-ba598961414d");

    private static Guid Format(uint code) => new(code, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71);
    private static Guid Format(string code) => Format((uint)(code[0] | code[1] << 8 | code[2] << 16 | code[3] << 24));

    private static readonly Lazy<bool> Started = new(() =>
    {
        Com.Check(MFStartup(0x00020070, 0), "Windows media features aren't installed");
        return true;
    });
    public static void Start() => _ = Started.Value;

    public static nint NewType(params (Guid Key, object Value)[] values)
    {
        nint type = 0;
        Com.Check(MFCreateMediaType(&type), "Media format");
        foreach (var (key, value) in values)
            switch (value)
            {
                case uint number: Set(type, key, number); break;
                case ulong pair: ((delegate* unmanaged<nint, Guid*, ulong, int>)Com.Method(type, 22))(type, &key, pair); break;
                case Guid id: ((delegate* unmanaged<nint, Guid*, Guid*, int>)Com.Method(type, 24))(type, &key, &id); break;
            }
        return type;
    }

    public static ulong Pair(int high, int low) => (ulong)(uint)high << 32 | (uint)low;

    public static void Set(nint attributes, Guid key, uint value) =>
        ((delegate* unmanaged<nint, Guid*, uint, int>)Com.Method(attributes, 21))(attributes, &key, value);

    public static byte[]? Blob(nint attributes, Guid key)
    {
        uint size;
        if (((delegate* unmanaged<nint, Guid*, uint*, int>)Com.Method(attributes, 14))(attributes, &key, &size) < 0) return null;
        var data = new byte[size];
        fixed (byte* p = data)
            return ((delegate* unmanaged<nint, Guid*, byte*, uint, uint*, int>)Com.Method(attributes, 15))(attributes, &key, p, size, null) < 0 ? null : data;
    }

    public static int Message(nint transform, uint message, nint value = 0) =>
        ((delegate* unmanaged<nint, uint, nint, int>)Com.Method(transform, 23))(transform, message, value);
    public static int SetInput(nint transform, nint type) =>
        ((delegate* unmanaged<nint, uint, nint, uint, int>)Com.Method(transform, 15))(transform, 0, type, 0);
    public static int SetOutput(nint transform, nint type) =>
        ((delegate* unmanaged<nint, uint, nint, uint, int>)Com.Method(transform, 16))(transform, 0, type, 0);
    public static int Input(nint transform, nint sample) =>
        ((delegate* unmanaged<nint, uint, nint, uint, int>)Com.Method(transform, 24))(transform, 0, sample, 0);

    /// <summary>Takes one finished packet. The caller owns the returned sample. Pass a sample when the encoder does not supply its own.</summary>
    public static int Output(nint transform, ref nint sample)
    {
        var data = new OutputData { Sample = sample };
        uint status;
        var code = ((delegate* unmanaged<nint, uint, uint, OutputData*, uint*, int>)Com.Method(transform, 25))(transform, 0, 1, &data, &status);
        Com.Release(ref data.Events);
        sample = data.Sample;
        return code;
    }

    public static nint NewSample(nint buffer, long time, long duration)
    {
        nint sample = 0;
        Com.Check(MFCreateSample(&sample), "Media sample");
        ((delegate* unmanaged<nint, nint, int>)Com.Method(sample, 42))(sample, buffer);
        ((delegate* unmanaged<nint, long, int>)Com.Method(sample, 36))(sample, time);
        ((delegate* unmanaged<nint, long, int>)Com.Method(sample, 38))(sample, duration);
        return sample;
    }

    public static long Time(nint sample)
    {
        long time;
        ((delegate* unmanaged<nint, long*, int>)Com.Method(sample, 35))(sample, &time);
        return time;
    }

    public static nint NewBuffer(int size)
    {
        nint buffer = 0;
        Com.Check(MFCreateMemoryBuffer((uint)size, &buffer), "Media buffer");
        return buffer;
    }

    public static nint TextureBuffer(nint texture, int bytes)
    {
        nint buffer = 0;
        var type = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        Com.Check(MFCreateDXGISurfaceBuffer(&type, texture, 0, 0, &buffer), "Media picture");
        ((delegate* unmanaged<nint, uint, int>)Com.Method(buffer, 6))(buffer, (uint)bytes);
        return buffer;
    }

    public static void Fill(nint buffer, ReadOnlySpan<byte> data)
    {
        byte* p;
        Com.Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Com.Method(buffer, 3))(buffer, &p, null, null), "Media buffer");
        data.CopyTo(new Span<byte>(p, data.Length));
        ((delegate* unmanaged<nint, int>)Com.Method(buffer, 4))(buffer);
        ((delegate* unmanaged<nint, uint, int>)Com.Method(buffer, 6))(buffer, (uint)data.Length);
    }

    public delegate void DataHandler(ReadOnlySpan<byte> data);

    public static void Read(nint sample, DataHandler handler)
    {
        nint buffer = 0;
        Com.Check(((delegate* unmanaged<nint, nint*, int>)Com.Method(sample, 41))(sample, &buffer), "Media data");
        try
        {
            byte* p;
            uint length;
            Com.Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Com.Method(buffer, 3))(buffer, &p, null, &length), "Media data");
            handler(new ReadOnlySpan<byte>(p, (int)length));
            ((delegate* unmanaged<nint, int>)Com.Method(buffer, 4))(buffer);
        }
        finally { Com.Release(ref buffer); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct OutputData { public uint Stream; public nint Sample; public uint Status; public nint Events; }

    [LibraryImport("mfplat")] private static partial int MFStartup(uint version, uint flags);
    [LibraryImport("mfplat")] private static partial int MFCreateMediaType(nint* type);
    [LibraryImport("mfplat")] private static partial int MFCreateSample(nint* sample);
    [LibraryImport("mfplat")] private static partial int MFCreateMemoryBuffer(uint size, nint* buffer);
    [LibraryImport("mfplat")] private static partial int MFCreateDXGISurfaceBuffer(Guid* type, nint surface, uint index, int bottomUp, nint* buffer);
    [LibraryImport("mfplat")] public static partial int MFCreateAttributes(nint* attributes, uint size);
    [LibraryImport("mfplat")] public static partial int MFCreateDXGIDeviceManager(uint* token, nint* manager);
    [LibraryImport("mfplat")] public static partial int MFTEnum2(Guid category, uint flags, Guid* input, Guid* output, nint attributes, nint** found, uint* count);
}
