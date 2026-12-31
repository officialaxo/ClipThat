using System.IO;
using System.Runtime.InteropServices;

namespace ClipThat.App;

internal enum DeleteResult { Done, Cancelled, InUse }

/// <param name="Kept">Where the file is inside the Recycle Bin. Null when Windows deleted it for good.</param>
internal sealed record DeletedFile(string Path, string? Kept);

internal static class RecycleBin
{
    public static DeleteResult Send(string path, nint window) => Send([path], window, out _);

    /// <summary>Moves files to the Recycle Bin. Windows asks first if one is too big to fit and would be gone for good.</summary>
    public static DeleteResult Send(IReadOnlyList<string> paths, nint window, out List<DeletedFile> deleted)
    {
        var sink = new Sink();
        // Windows stops at the first file it can't delete, so files that are open are left out, and the rest is tried again.
        bool cancelled;
        int before;
        do
        {
            var left = paths.Where(p => File.Exists(p) && !InUse(p)).ToList();
            before = left.Count;
            cancelled = before > 0 && Delete(left, window, sink);
        } while (!cancelled && paths.Count(p => File.Exists(p) && !InUse(p)) is > 0 and var after && after < before);
        deleted = [.. paths.Where(p => !File.Exists(p)).Select(p => new DeletedFile(p, sink.Kept.GetValueOrDefault(p)))];
        return deleted.Count == paths.Count ? DeleteResult.Done : cancelled && !paths.Any(InUse) ? DeleteResult.Cancelled : DeleteResult.InUse;
    }

    /// <summary>Returns true when the user said no.</summary>
    private static bool Delete(List<string> paths, nint window, Sink sink)
    {
        var cancelled = false;
        try
        {
            var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            try
            {
                operation.Advise(sink);
                operation.SetOperationFlags(0x40 | 0x10 | 0x4000 | 0x4 | 0x400);
                operation.SetOwnerWindow(window);
                var type = typeof(IShellItem).GUID;
                foreach (var path in paths)
                {
                    SHCreateItemFromParsingName(path, 0, ref type, out var item);
                    operation.DeleteItem(item, null);
                }
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out cancelled);
            }
            finally { Marshal.FinalReleaseComObject(operation); }
        }
        catch (COMException) { }
        return cancelled;
    }

    private static bool InUse(string path)
    {
        // Asks for the right to delete. A clip whose picture is being loaded is free again a moment later.
        for (var i = 0; File.Exists(path); i++)
        {
            using (var file = CreateFile(path, 0x10000, 7, 0, 3, 0, 0)) if (!file.IsInvalid) return false;
            if (i == 4) return true;
            Thread.Sleep(60);
        }
        return false;
    }

    /// <summary>Puts files back where they were. Returns how many could not be.</summary>
    public static int Restore(IEnumerable<DeletedFile> files)
    {
        var failed = 0;
        foreach (var (path, kept) in files)
        {
            try
            {
                if (kept is null || !File.Exists(kept)) { failed++; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Move(kept, path);
                // Each file in the Recycle Bin has a second one that describes it.
                if (Path.GetFileName(kept) is ['$', 'R', .. var rest]) File.Delete(Path.Combine(Path.GetDirectoryName(kept)!, "$I" + rest));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!File.Exists(path)) failed++; }
        }
        SHUpdateRecycleBinIcon();
        return failed;
    }

    /// <summary>Learns where each file ends up.</summary>
    private sealed class Sink : IFileOperationProgressSink
    {
        public readonly Dictionary<string, string> Kept = new(StringComparer.OrdinalIgnoreCase);

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? kept)
        {
            if (result >= 0 && kept is not null && PathOf(item) is { } from && PathOf(kept) is { } to) Kept[from] = to;
            return 0;
        }

        private static string? PathOf(IShellItem item)
        {
            if (item.GetDisplayName(0x80058000, out var text) < 0) return null;
            try { return Marshal.PtrToStringUni(text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, nint item, nint name) => 0;
        public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;
        public int PreMoveItem(uint flags, nint item, nint folder, nint name) => 0;
        public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => 0;
        public int PreCopyItem(uint flags, nint item, nint folder, nint name) => 0;
        public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => 0;
        public int PreDeleteItem(uint flags, nint item) => 0;
        public int PreNewItem(uint flags, nint folder, nint name) => 0;
        public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(nint context, ref Guid handler, ref Guid type, out nint result);
        void GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, out nint name);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise(IFileOperationProgressSink sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint text);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint window);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item, nint name, nint sink);
        void RenameItems(nint items, nint name);
        void MoveItem(nint item, nint folder, nint name, nint sink);
        void MoveItems(nint items, nint folder);
        void CopyItem(nint item, nint folder, nint name, nint sink);
        void CopyItems(nint items, nint folder);
        void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
        void DeleteItems(nint items);
        void NewItem(nint folder, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint name);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint name);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? kept);
        [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid type, out IShellItem item);
    [DllImport("kernel32", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("shell32")] private static extern int SHUpdateRecycleBinIcon();
}
