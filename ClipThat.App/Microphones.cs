using System.Runtime.InteropServices;

namespace ClipThat.App;

internal static class Microphones
{
    /// <summary>The id and name of every microphone connected right now.</summary>
    public static List<(string Id, string Name)> List()
    {
        var found = new List<(string, string)>();
        try
        {
            var devices = (IDevices)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            devices.EnumAudioEndpoints(1, 1, out var list);
            list.GetCount(out var count);
            for (var i = 0u; i < count; i++)
            {
                list.Item(i, out var device);
                device.GetId(out var id);
                device.OpenPropertyStore(0, out var properties);
                var key = new Key { Type = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 }; // friendly name
                properties.GetValue(ref key, out var value);
                found.Add((id, Marshal.PtrToStringUni(value.Pointer) ?? "Microphone"));
                PropVariantClear(ref value);
            }
        }
        catch (COMException) { } // the Windows sound service isn't running
        return found;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Key { public Guid Type; public int Id; }
    [StructLayout(LayoutKind.Sequential)] private struct Value { public long Kind; public nint Pointer, Extra; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices { void EnumAudioEndpoints(int flow, int state, out IDeviceList list); }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceList { void GetCount(out uint count); void Item(uint index, out IDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(ref Guid type, int context, nint options, out nint result);
        void OpenPropertyStore(int access, out IProperties properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProperties { void GetCount(out uint count); void GetAt(uint index, out Key key); void GetValue(ref Key key, out Value value); }

    [DllImport("ole32")] private static extern int PropVariantClear(ref Value value);
}
