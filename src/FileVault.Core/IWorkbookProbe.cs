namespace FileVault.Core;

public enum LockState { Free, InUse, Missing, Unknown }

/// <summary>Tells whether Excel holds a workbook. Implemented in the Windows-only project.</summary>
public interface IWorkbookProbe
{
    /// <summary>Checks Excel's ~$ file. Safe at any time. Old .xls files never have one.</summary>
    LockState CheckOwnerFile(string workbook);

    /// <summary>
    /// Checks the workbook itself. This holds it for an instant and could collide with Excel opening it,
    /// so call it only when a close is suspected.
    /// </summary>
    LockState CheckWorkbook(string workbook);

    /// <summary>Full paths of the documents open in Office on this PC. Files open on other PCs are not listed.</summary>
    IReadOnlySet<string> OpenHere();
}

public sealed record SpeedSample(string Operation, long Bytes, TimeSpan Elapsed);

/// <summary>Measures how fast the share is. Implemented in the Windows-only project.</summary>
public interface ISpeedProbe
{
    string Name { get; }

    /// <summary>Returns no samples when the measurement was skipped.</summary>
    Task<IReadOnlyList<SpeedSample>> MeasureAsync(CancellationToken cancel);
}

/// <summary>Opens a file in its usual program. Implemented in the Windows-only project.</summary>
public interface IFileOpener
{
    void Open(string path);

    /// <summary>Opens the folder in File Explorer with the file selected.</summary>
    void ShowInFolder(string path);
}
