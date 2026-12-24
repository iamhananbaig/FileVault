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
}
