using FileVault.Core;

namespace FileVault.Tests;

public class CloseDetectorTests
{
    private static readonly FileStamp A = new(1, DateTime.UnixEpoch);
    private static readonly FileStamp B = new(2, DateTime.UnixEpoch);
    private readonly CloseDetector _detector = new(A, TimeSpan.FromSeconds(4));
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    private bool See(FileStamp? stamp, LockState owner = LockState.Missing, LockState workbook = LockState.Free)
    {
        _now += TimeSpan.FromSeconds(2);
        return _detector.Observe(stamp, () => owner, () => workbook, _now);
    }

    private bool SeeRepeatedly(FileStamp stamp, LockState owner = LockState.Missing) =>
        Enumerable.Range(0, 5).Any(_ => See(stamp, owner));

    [Fact]
    public void An_untouched_workbook_is_never_locked_to_check_it()
    {
        for (var i = 0; i < 5; i++)
            Assert.False(_detector.Observe(A, () => LockState.Missing, () => throw new Exception("checked"), _now));
    }

    [Fact]
    public void Reports_one_close_after_it_stays_free()
    {
        Assert.False(See(A, LockState.InUse));
        Assert.True(_detector.IsOpen);
        Assert.False(See(A));
        Assert.False(See(A));
        Assert.True(See(A));
        Assert.False(_detector.IsOpen);
        Assert.False(SeeRepeatedly(A));
    }

    [Fact]
    public void A_file_swap_during_a_save_is_not_a_close()
    {
        See(A, LockState.InUse);
        Assert.False(See(null));
        Assert.False(See(B));
        Assert.False(See(B, LockState.InUse));
        Assert.False(See(B));
        Assert.False(See(B));
        Assert.True(See(B));
    }

    [Fact]
    public void A_leftover_owner_file_does_not_block_the_close()
    {
        See(A, LockState.InUse);
        Assert.True(SeeRepeatedly(B, LockState.Free));
    }

    [Fact]
    public void An_unreadable_file_is_never_taken_as_closed()
    {
        See(A, LockState.InUse);
        for (var i = 0; i < 5; i++) Assert.False(See(A, LockState.Unknown));
        for (var i = 0; i < 5; i++) Assert.False(See(A, LockState.Missing, LockState.Unknown));
    }

    [Fact]
    public void An_xls_without_an_owner_file_is_noticed_when_it_changes()
    {
        Assert.False(See(B));
        Assert.False(See(B, workbook: LockState.InUse));
        Assert.True(_detector.IsOpen);
        Assert.True(SeeRepeatedly(B));
    }
}
