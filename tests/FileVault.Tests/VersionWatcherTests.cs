using FileVault.Core;

namespace FileVault.Tests;

/// <summary>Runs the watcher against files held open the same way Excel holds them.</summary>
public class VersionWatcherTests
{
    private readonly TestVault _vault = new();

    private static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

    private static string Owner(string book) => Path.Combine(Path.GetDirectoryName(book)!, "~$" + Path.GetFileName(book));

    [Fact]
    public async Task Works_with_a_leftover_owner_file()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        File.WriteAllText(Owner(book), "left by a crash");
        await using var running = _vault.Watch();
        await TestVault.Until(() => running.Item.Files is [{ State: WatchState.Closed, Version: 0 or 1 }], "the file");
        using (Hold(Owner(book)))
        {
            await TestVault.Until(() => running.Item.Files[0].State == WatchState.OpenElsewhere, "open");
            _vault.Write("Book1.xlsx", "150!");
            await TestVault.Quiet();
            Assert.Single(_vault.History(book));
        }
        await TestVault.Until(() => _vault.History(book).Length == 2, "version 2");
    }

    [Fact]
    public async Task A_version_waits_while_the_server_is_down()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        _vault.Write("Book1.xlsx", "150!");
        _vault.Registry.Before = _ => throw new ApiException(0, "down");
        await using var running = _vault.Watch();
        await TestVault.Until(() => running.Item.Files is [{ State: WatchState.Retrying }], "a retry");
        _vault.Registry.Before = null;
        await TestVault.Until(() => _vault.History(book).Length == 2, "version 2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_made_while_stopped_becomes_a_version_and_asks_only_if_it_was_open_here(bool openHere)
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        await using (var first = _vault.Watch())
        {
            await TestVault.Until(() => first.Item.Files is [{ State: WatchState.Closed, Version: 1 }], "the file");
            if (openHere)
            {
                _vault.Probe.Open(book);
                await TestVault.Until(() => first.Item.Files[0].State == WatchState.Open, "open");
            }
        }
        _vault.Probe.Close(book); // The power cut.
        _vault.Write("Book1.xlsx", "90");
        await using var second = _vault.Watch();
        var asked = new List<StoredVersion>();
        second.Item.Stored += asked.Add;
        await TestVault.Until(() => _vault.History(book).Length == 2, "version 2");
        await TestVault.Until(() => second.Item.Files[0].State == WatchState.Closed, "closed");
        Assert.Equal(openHere ? [2] : [], asked.Select(a => a.Number));
    }

    [Fact]
    public async Task Reports_a_missing_file_and_its_return()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        await using var running = _vault.Watch();
        await TestVault.Until(() => running.Item.Files is [{ State: WatchState.Closed, Version: 1 }], "the file");
        File.Move(book, book + ".away");
        await TestVault.Until(() => _vault.Registry.Missing.GetValueOrDefault("Book1.xlsx"), "the report");
        File.Move(book + ".away", book);
        await TestVault.Until(() => !_vault.Registry.Missing["Book1.xlsx"], "the return");
    }

    [Fact]
    public async Task A_pdf_changed_outside_gets_a_version_too()
    {
        var file = _vault.Filed("Letter.pdf", "100");
        await using var running = _vault.Watch();
        await TestVault.Until(() => running.Item.Files is [{ State: WatchState.Closed, Version: 1 }], "the file");
        _vault.Write("Letter.pdf", "150!");
        await TestVault.Until(() => _vault.History(file).Length == 2, "version 2");
    }

    [Fact]
    public async Task A_loose_file_is_shown_as_not_filed_and_app_folders_are_ignored()
    {
        _vault.Write("Loose.xlsx", "100");
        _vault.Download("Book1.xlsx", "100");
        await using var running = _vault.Watch();
        await TestVault.Until(() => running.Item.Files is [{ Name: "Loose.xlsx", State: WatchState.NotFiled }], "not filed");
        await TestVault.Quiet();
        Assert.Equal(WatchState.NotFiled, running.Item.Files.Single().State);
    }

    [Fact]
    public void Log_lines_wait_while_the_file_is_open_elsewhere()
    {
        _vault.Logs.Note("first");
        using (Hold(_vault.Paths.ActivityLog)) _vault.Logs.Note("second");
        _vault.Logs.Note("third");
        Assert.Equal(3, File.ReadAllLines(_vault.Paths.ActivityLog).Length);
    }
}
