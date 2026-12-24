using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>
/// Excel keeps a write handle on an open workbook, and on its ~$ file for .xlsx and .xlsm (not .xls).
/// Asking to read without allowing other writers therefore fails while Excel has the file.
/// </summary>
public sealed class ExcelWorkbookProbe : IWorkbookProbe
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    public LockState CheckOwnerFile(string workbook) =>
        Check(Path.Combine(Path.GetDirectoryName(workbook)!, "~$" + Path.GetFileName(workbook)));

    public LockState CheckWorkbook(string workbook) => Check(workbook);

    /// <summary>Office lists every open document in Windows' running object table, including old .xls files.</summary>
    public IReadOnlySet<string> OpenHere()
    {
        var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (GetRunningObjectTable(0, out var table) != 0) return open;
        table.EnumRunning(out var running);
        var one = new IMoniker[1];
        while (running.Next(1, one, 0) == 0)
        {
            try
            {
                if (CreateBindCtx(0, out var context) != 0) continue;
                one[0].GetDisplayName(context, null, out var name);
                if (Path.IsPathFullyQualified(name)) open.Add(name);
            }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException or NotImplementedException)
            {
                // Another program's entry that cannot be read.
            }
        }
        return open;
    }

    private static LockState Check(string path)
    {
        if (!File.Exists(path)) return LockState.Missing;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
            return LockState.Free;
        }
        catch (FileNotFoundException)
        {
            return LockState.Missing;
        }
        catch (IOException error) when (error.HResult is SharingViolation or LockViolation)
        {
            return LockState.InUse;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return LockState.Unknown;
        }
    }

    [DllImport("ole32.dll")]
    private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);

    [DllImport("ole32.dll")]
    private static extern int CreateBindCtx(int reserved, out IBindCtx context);
}
