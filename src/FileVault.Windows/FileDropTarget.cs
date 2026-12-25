using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>
/// Accepts files dropped on a window (F6): files from Explorer, and attachments from Outlook. Outlook does
/// not hand over a file on disk. It gives a list of names, and the content of each one as a stream.
/// </summary>
public sealed class FileDropTarget(Action<IReadOnlyList<DroppedFile>> dropped, Action<string> failed) : IDropTarget
{
    private const int Copy = 1;
    private const int None = 0;
    private const short FilePaths = 15; // CF_HDROP
    private const int DescriptorSize = 592;
    private const int NameOffset = 72;
    private const int BiggestAttachment = 200 * 1024 * 1024;
    private static readonly short Descriptors = (short)RegisterClipboardFormat("FileGroupDescriptorW");
    private static readonly short Contents = (short)RegisterClipboardFormat("FileContents");

    /// <summary>Takes over drops on the window. Call it on the window's own thread.</summary>
    public void Attach(nint window)
    {
        RevokeDragDrop(window); // The screen library registers its own, and a window can have only one.
        Marshal.ThrowExceptionForHR(RegisterDragDrop(window, this));
    }

    public int DragEnter(IDataObject data, int keys, long point, ref int effect)
    {
        _accepts = Has(data, FilePaths, TYMED.TYMED_HGLOBAL) || Has(data, Descriptors, TYMED.TYMED_HGLOBAL);
        effect = _accepts ? Copy : None;
        return 0;
    }

    private bool _accepts;

    public int DragOver(int keys, long point, ref int effect)
    {
        effect = _accepts ? Copy : None;
        return 0;
    }

    public int DragLeave() => 0;

    /// <summary>Always a copy, so the program it came from keeps its own.</summary>
    public int Drop(IDataObject data, int keys, long point, ref int effect)
    {
        effect = None;
        try
        {
            var files = Read(data);
            if (files.Count == 0) return 0;
            effect = Copy;
            dropped(files);
        }
        catch (Exception error) when (error is COMException or IOException or InvalidDataException or OutOfMemoryException)
        {
            failed($"The dropped item could not be read. Save it to Downloads instead. {error.Message}");
        }
        return 0;
    }

    /// <summary>Attachments are read at once, because the data is gone when the drop ends.</summary>
    internal static IReadOnlyList<DroppedFile> Read(IDataObject data)
    {
        if (Has(data, FilePaths, TYMED.TYMED_HGLOBAL))
            return ReadPaths(data).Select(path => new DroppedFile(Path.GetFileName(path), path, target =>
            {
                using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                source.CopyTo(target);
            })).ToList();

        var files = new List<DroppedFile>();
        if (!Has(data, Descriptors, TYMED.TYMED_HGLOBAL)) return files;
        var names = ReadNames(data);
        for (var i = 0; i < names.Count; i++)
        {
            // An email itself, or a picture, is refused by name later. Do not read it first.
            var content = VaultPaths.IsDocument(names[i]) ? ReadContent(data, i) : [];
            files.Add(new DroppedFile(names[i], null, target => target.Write(content)));
        }
        return files;
    }

    private static List<string> ReadNames(IDataObject data)
    {
        var bytes = GetGlobal(data, Descriptors, -1);
        var count = BitConverter.ToInt32(bytes, 0);
        if (count < 0 || (long)count * DescriptorSize + 4 > bytes.Length) throw new InvalidDataException("The list of files is damaged.");
        return Enumerable.Range(0, count).Select(i =>
            Encoding.Unicode.GetString(bytes, 4 + i * DescriptorSize + NameOffset, 520).Split('\0')[0]).ToList();
    }

    private static List<string> ReadPaths(IDataObject data)
    {
        var bytes = GetGlobal(data, FilePaths, -1);
        var start = BitConverter.ToInt32(bytes, 0);
        var wide = BitConverter.ToInt32(bytes, 16) != 0;
        return (wide ? Encoding.Unicode : Encoding.Default).GetString(bytes, start, bytes.Length - start)
            .Split("\0\0")[0].Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static byte[] ReadContent(IDataObject data, int index)
    {
        var format = Format(Contents, TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL, index);
        data.GetData(ref format, out var medium);
        try
        {
            return medium.tymed switch
            {
                TYMED.TYMED_HGLOBAL => ReadGlobal(medium.unionmember),
                TYMED.TYMED_ISTREAM => ReadStream(medium.unionmember),
                _ => throw new InvalidDataException("The attachment came in a form Fincubed Vault does not know."),
            };
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static byte[] ReadStream(nint pointer)
    {
        var stream = (IStream)Marshal.GetObjectForIUnknown(pointer);
        var readPointer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            using var all = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                stream.Read(buffer, buffer.Length, readPointer);
                var read = Marshal.ReadInt32(readPointer);
                if (read == 0) return all.ToArray();
                all.Write(buffer, 0, read);
                if (all.Length > BiggestAttachment) throw new InvalidDataException("The attachment is over 200 MB.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(readPointer);
            if (Marshal.IsComObject(stream)) Marshal.ReleaseComObject(stream);
        }
    }

    private static byte[] GetGlobal(IDataObject data, short id, int index)
    {
        var format = Format(id, TYMED.TYMED_HGLOBAL, index);
        data.GetData(ref format, out var medium);
        try { return ReadGlobal(medium.unionmember); }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static byte[] ReadGlobal(nint handle)
    {
        var bytes = new byte[(int)GlobalSize(handle)];
        var pointer = GlobalLock(handle);
        if (pointer == 0) throw new InvalidDataException("The dropped data is not available.");
        try { Marshal.Copy(pointer, bytes, 0, bytes.Length); }
        finally { GlobalUnlock(handle); }
        return bytes;
    }

    private static bool Has(IDataObject data, short id, TYMED kind)
    {
        var format = Format(id, kind, -1);
        return data.QueryGetData(ref format) == 0;
    }

    private static FORMATETC Format(short id, TYMED kind, int index) =>
        new() { cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index, tymed = kind };

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(nint window, IDropTarget target);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(nint window);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")]
    internal static extern uint RegisterClipboardFormat(string name);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint handle);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(nint handle);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint handle);
}

[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDropTarget
{
    [PreserveSig] int DragEnter(IDataObject data, int keys, long point, ref int effect);
    [PreserveSig] int DragOver(int keys, long point, ref int effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop(IDataObject data, int keys, long point, ref int effect);
}
