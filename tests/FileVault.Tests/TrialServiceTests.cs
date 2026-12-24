using FileVault.Core;

namespace FileVault.Tests;

/// <summary>Runs the whole service against files held open the same way Excel holds them.</summary>
public class TrialServiceTests
{
    private readonly TestVault _vault = new();

    private static FileStream Hold(string path, FileMode mode = FileMode.Open) =>
        new(path, mode, FileAccess.ReadWrite, FileShare.Read);

    private static string Owner(string book) => Path.Combine(Path.GetDirectoryName(book)!, "~$" + Path.GetFileName(book));

    [Fact]
    public async Task A_copy_failure_is_retried_and_the_app_folders_are_ignored()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        var blocker = _vault.Paths.HistoryFile(book, 1) + GuardedWriter.PartialSuffix;
        Directory.CreateDirectory(_vault.Paths.HistoryFolder(book));
        using (var held = new FileStream(blocker, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var running = _vault.StartService();
            try
            {
                await TestVault.Until(() => running.Files is [{ State: WatchState.Retrying }], "a retry");
                held.Dispose();
                await TestVault.Until(() => _vault.History(book).Length == 1, "version 1");
                await TestVault.Quiet();
                Assert.Single(running.Files);
            }
            finally { await running.DisposeAsync(); }
        }
    }

    [Fact]
    public async Task Works_with_a_leftover_owner_file()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        File.WriteAllText(Owner(book), "left by a crash");
        await using var service = _vault.StartService();
        await TestVault.Until(() => _vault.History(book).Length == 1, "version 1");
        using (var held = Hold(Owner(book)))
        {
            await TestVault.Until(() => service.Files[0].State == WatchState.Open, "open");
            _vault.Write("Book1.xlsx", "150!");
            await TestVault.Quiet();
            Assert.Single(_vault.History(book));
        }
        await TestVault.Until(() => _vault.History(book).Length == 2, "version 2");
    }

    [Fact]
    public async Task A_second_copy_of_the_trial_waits_for_the_first()
    {
        await using var first = _vault.StartService();
        await TestVault.Until(() => first.Status.StartsWith("Watching"), "the first to start");
        await using var second = _vault.StartService();
        await TestVault.Until(() => second.Status.StartsWith("Cannot start"), "the second to wait");
    }

    [Fact]
    public async Task A_change_made_while_stopped_is_logged_but_not_versioned()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        await using (_vault.StartService())
            await TestVault.Until(() => _vault.History(book).Length == 1, "version 1");
        _vault.Write("Book1.xlsx", "150!");
        await using var service = _vault.StartService();
        await TestVault.Until(() => service.Logs?.Activity.Recent.Any(l => l.Contains("while the trial was not running")) == true, "the note");
        await TestVault.Quiet();
        Assert.Single(_vault.History(book));
    }

    [Fact]
    public void Log_lines_wait_while_the_file_is_open_elsewhere()
    {
        var logs = new TrialLogs(_vault.Paths, _vault.Writer, TimeProvider.System);
        logs.Note("first");
        using (Hold(_vault.Paths.ActivityLog)) logs.Note("second");
        logs.Note("third");
        Assert.Equal(3, File.ReadAllLines(_vault.Paths.ActivityLog).Length);
    }
}
