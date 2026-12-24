namespace FileVault.Core;

/// <summary>
/// Decides when one workbook has been closed. It must look free, with an unchanged stamp, for the whole
/// settle time, because Excel swaps files for a moment on every save.
/// </summary>
public sealed class CloseDetector(FileStamp? settled, TimeSpan settleTime)
{
    private FileStamp? _settled = settled;
    private FileStamp? _last;
    private DateTimeOffset? _freeSince;
    private bool _sawOpen;

    public bool IsOpen { get; private set; }

    /// <summary>True when there is nothing to follow up, so the file can be looked at less often.</summary>
    public bool IsQuiet { get; private set; }

    /// <summary>Records the content that has been dealt with, so only a later change matters.</summary>
    public void Settle(FileStamp stamp) => _settled = stamp;

    /// <summary>Returns true once each time the workbook is closed, or was changed and left free.</summary>
    public bool Observe(FileStamp? stamp, Func<LockState> ownerFile, Func<LockState> workbook, DateTimeOffset now)
    {
        IsQuiet = false;
        if (stamp is null) return NotFree(); // Possibly the middle of a save.

        switch (ownerFile())
        {
            case LockState.InUse:
                _sawOpen = IsOpen = true;
                _last = stamp;
                return NotFree();
            case LockState.Unknown:
                return NotFree();
        }

        if (!_sawOpen && stamp == _settled)
        {
            IsQuiet = true;
            return NotFree();
        }

        if (stamp != _last)
        {
            _last = stamp;
            return NotFree();
        }

        switch (workbook())
        {
            case LockState.InUse:
                _sawOpen = IsOpen = true;
                return NotFree();
            case not LockState.Free:
                return NotFree();
        }

        _freeSince ??= now;
        if (now - _freeSince < settleTime) return false;

        _freeSince = null;
        _sawOpen = IsOpen = false;
        return true;
    }

    private bool NotFree()
    {
        _freeSince = null;
        return false;
    }
}
