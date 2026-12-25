using System.Diagnostics;
using FileVault.Core;
using FileVault.Windows;

namespace FileVault.Tests;

public class FilingTests
{
    private readonly TestVault _vault = new();

    private string Main => Path.Combine(_vault.Paths.Vault, "TAX", "Reply", "2026", "Notice.xlsx");

    private static void Add(FilingQueue queue, string path) => queue.Add(path, 1, new DateOnly(2026, 12, 23), "Notice");

    [Fact]
    public async Task Files_two_checked_copies_then_moves_the_original()
    {
        var original = _vault.Download("Book1.xlsx", "100");
        await using var running = _vault.RunQueue();
        Add(running.Item, original);
        await TestVault.Until(() => running.Item.Items[0].State == FilingState.Filed, "filed");
        Assert.Equal("100", File.ReadAllText(Main));
        Assert.Equal("100", File.ReadAllText(Assert.Single(_vault.History(Main))));
        Assert.False(File.Exists(original));
        Assert.Equal("100", File.ReadAllText(Path.Combine(_vault.Paths.Recovery, "Book1.xlsx")));
        Assert.NotNull(_vault.Registry.Confirmed("TAX/Reply/2026/Notice.xlsx", 1));
    }

    [Fact]
    public void Adding_a_large_file_returns_at_once()
    {
        var path = Path.Combine(_vault.Paths.Downloads, "Large.xlsx");
        using (var file = File.Create(path)) file.SetLength(200_000_000);
        var timer = Stopwatch.StartNew();
        Add(_vault.NewQueue(), path);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1), $"Took {timer.Elapsed}");
    }

    [Theory]
    [InlineData("reserve")]
    [InlineData("confirm")]
    public async Task Carries_on_after_a_restart_at_any_server_step(string brokenStep)
    {
        var original = _vault.Download("Book1.xlsx", "100");
        _vault.Registry.Before = step => { if (step == brokenStep) throw new ApiException(0, "down"); };
        await using (var first = _vault.RunQueue())
        {
            Add(first.Item, original);
            await TestVault.Until(() => first.Item.Items[0].Message == "down", "the failure");
            Assert.Equal(1, first.Item.Unfinished);
            Assert.True(File.Exists(original));
        }

        // If the main file is in place already, someone may have edited it since.
        var edited = File.Exists(Main);
        if (edited) File.WriteAllText(Main, "edited");
        _vault.Registry.Before = null;
        await using var second = _vault.RunQueue();
        await TestVault.Until(() => second.Item.Items[0].State == FilingState.Filed, "filed");
        Assert.Equal(edited ? "edited" : "100", File.ReadAllText(Main));
        Assert.Equal("100", File.ReadAllText(Assert.Single(_vault.History(Main))));
        Assert.Equal(1, _vault.Registry.Reservations);
    }

    [Fact]
    public async Task Carries_on_when_the_original_is_deleted_after_it_was_queued()
    {
        var original = _vault.Download("Book1.xlsx", "100");
        _vault.Registry.Before = step => { if (step == "reserve") throw new ApiException(0, "down"); };
        await using var running = _vault.RunQueue();
        Add(running.Item, original);
        await TestVault.Until(() => running.Item.Items[0].Message == "down", "the failure");
        File.Delete(original);
        _vault.Registry.Before = null;
        await TestVault.Until(() => running.Item.Items[0].State == FilingState.Filed, "filed");
        Assert.Equal("100", File.ReadAllText(Main));
    }

    [Fact]
    public async Task Never_replaces_a_file_already_at_that_place()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Main)!);
        File.WriteAllText(Main, "someone else's");
        var original = _vault.Download("Book1.xlsx", "100");
        await using var running = _vault.RunQueue();
        Add(running.Item, original);
        await TestVault.Until(() => running.Item.Items[0].State == FilingState.Failed, "failed");
        Assert.Equal("someone else's", File.ReadAllText(Main));
        Assert.True(File.Exists(original));
    }

    [Fact]
    public async Task An_original_edited_after_filing_stays_where_it_is()
    {
        var original = _vault.Download("Book1.xlsx", "100");
        _vault.Registry.Before = step => { if (step == "confirm") File.WriteAllText(original, "edited"); };
        await using var running = _vault.RunQueue();
        Add(running.Item, original);
        await TestVault.Until(() => running.Item.Items[0].State == FilingState.Filed, "filed");
        Assert.Equal("edited", File.ReadAllText(original));
        Assert.Contains("left where it is", running.Item.Items[0].Message);
    }

    [Fact]
    public async Task Asks_once_per_finished_download()
    {
        var old = _vault.Download("Old.xlsx", "here before the first run");
        var found = new List<string>();
        DownloadWatcher Create()
        {
            var watcher = new DownloadWatcher(_vault.Paths, _vault.Writer, new ExcelWorkbookProbe(), TestVault.Fast.Poll, TimeProvider.System);
            watcher.Found += path => { lock (found) found.Add(Path.GetFileName(path)); };
            return watcher;
        }

        var first = Create();
        await using (new Running<DownloadWatcher>(first, first.RunAsync))
        {
            await Task.Delay(500);
            _vault.Download("half.xlsx.crdownload", "x");
            _vault.Download("~$Book.xlsx", "x");
            _vault.Download("notes.txt", "x");
            using (var slow = new FileStream(Path.Combine(_vault.Paths.Downloads, "Slow.pdf"), FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                slow.Write([1, 2, 3]);
                slow.Flush();
                await Task.Delay(1000);
                Assert.Empty(found);
            }
            await TestVault.Until(() => found.Count == 1, "the finished download");
            first.Mark(Path.Combine(_vault.Paths.Downloads, "Slow.pdf"), SeenState.Later);
            await Task.Delay(1000);
            Assert.Equal(["Slow.pdf"], found);
            Assert.Equal(["Slow.pdf"], first.Unfiled.Select(Path.GetFileName));
        }

        _vault.Download("While-off.docx", "arrived while Fincubed Vault was closed");
        var second = Create();
        await using (new Running<DownloadWatcher>(second, second.RunAsync))
        {
            await TestVault.Until(() => found.Count == 2, "the file that arrived while closed");
            await Task.Delay(1000);
            Assert.Equal(["Slow.pdf", "While-off.docx"], found);
        }
        Assert.True(File.Exists(old));
    }
}
