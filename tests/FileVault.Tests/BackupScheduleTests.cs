using FileVault.Core;

namespace FileVault.Tests;

public class BackupScheduleTests
{
    private static DateTime At(string text) => DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-12-24 21:59", "2026-12-23 22:00")]
    [InlineData("2026-12-24 22:00", "2026-12-24 22:00")]
    [InlineData("2026-12-25 08:30", "2026-12-24 22:00")]
    public void Finds_the_last_due_time(string now, string due) =>
        Assert.Equal(At(due), BackupSchedule.LastDue(At(now), new TimeOnly(22, 0)));

    [Theory]
    [InlineData("2026-12-23 22:00", "2026-12-24 21:00", false)] // Wednesday to Thursday
    [InlineData("2026-12-23 22:00", "2026-12-25 08:00", true)]
    [InlineData("2026-12-25 22:00", "2026-12-28 21:00", false)] // Friday to Monday
    [InlineData("2026-12-25 22:00", "2026-12-29 08:00", true)]
    public void Warns_after_more_than_one_working_day(string last, string now, bool late) =>
        Assert.Equal(late, BackupSchedule.IsLate(At(last), At(now)));

    [Fact]
    public void Warns_when_there_was_never_a_backup() => Assert.True(BackupSchedule.IsLate(null, DateTime.Now));
}
