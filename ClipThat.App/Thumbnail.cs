using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipThat.App;

/// <summary>Clip pictures from Windows' own thumbnail cache, loaded one at a time in the background. What is on screen now goes first.</summary>
internal static class Thumbnail
{
    /// <summary>Drop it when the clip has scrolled away, so nothing is loaded for it any more.</summary>
    public sealed class Request(string path)
    {
        internal readonly TaskCompletionSource<ImageSource?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Dropped;
        internal string Path { get; } = path;
        public Task<ImageSource?> Picture => Done.Task;
        public void Drop() => Dropped = true;
    }

    private const int Kept = 150; // about a quarter of a MB each
    private static readonly Stack<Request> Waiting = [];
    private static readonly LinkedList<(string Path, ImageSource? Picture)> Recent = [];
    private static readonly Dictionary<string, LinkedListNode<(string Path, ImageSource? Picture)>> Cache = new(StringComparer.OrdinalIgnoreCase);

    static Thumbnail()
    {
        var thread = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void Work()
    {
        while (true)
        {
            Request request;
            lock (Waiting)
            {
                while (Waiting.Count == 0) Monitor.Wait(Waiting);
                request = Waiting.Pop();
            }
            if (request.Dropped) { request.Done.SetResult(null); continue; }
            if (Find(request.Path, out var picture)) { request.Done.SetResult(picture); continue; }
            picture = Load(request.Path);
            Keep(request.Path, picture);
            request.Done.SetResult(picture);
        }
    }

    public static Request For(string path)
    {
        var request = new Request(path);
        if (Find(path, out var picture)) request.Done.SetResult(picture);
        else lock (Waiting) { Waiting.Push(request); Monitor.Pulse(Waiting); }
        return request;
    }

    private static bool Find(string path, out ImageSource? picture)
    {
        lock (Cache)
        {
            picture = null;
            if (!Cache.TryGetValue(path, out var node)) return false;
            Recent.Remove(node);
            Recent.AddFirst(node);
            picture = node.Value.Picture;
            return true;
        }
    }

    private static void Keep(string path, ImageSource? picture)
    {
        lock (Cache)
        {
            Forget(path);
            Cache[path] = Recent.AddFirst((path, picture));
            if (Recent.Count > Kept) Forget(Recent.Last!.Value.Path);
        }
    }

    /// <summary>For when a clip has been replaced by an edited one.</summary>
    public static void Forget(string path)
    {
        lock (Cache) if (Cache.Remove(path, out var node)) Recent.Remove(node);
    }

    /// <summary>For when a clip has another name, but still shows the same.</summary>
    public static void Rename(string from, string to)
    {
        if (Find(from, out var picture)) Keep(to, picture);
        Forget(from);
    }

    private static ImageSource? Load(string path)
    {
        try
        {
            var type = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, 0, ref type, out var item);
            try
            {
                if (item.GetImage(new Size { Width = 336, Height = 189 }, 0x8, out var bitmap) < 0) return null; // the picture only, never a file icon
                try
                {
                    var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    image.Freeze();
                    return image;
                }
                finally { DeleteObject(bitmap); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (Exception e) when (e is COMException or System.IO.IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(Size size, int flags, out nint bitmap); }

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid type, out IShellItemImageFactory item);
    [DllImport("gdi32")] private static extern int DeleteObject(nint handle);
}
