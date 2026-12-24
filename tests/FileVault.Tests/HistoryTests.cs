using FileVault.Core;

namespace FileVault.Tests;

public abstract class HistoryTestBase
{
    protected const string Book = "Book1.xlsx";
    protected readonly TestVault _vault = new();
    protected readonly List<StoredVersion> _asked = [];

    protected string Main => Path.Combine(_vault.Paths.Vault, Book);

    /// <summary>Stores versions "one", "two" and so on.</summary>
    protected async Task Store(params string[] contents)
    {
        _vault.Filed(Book, contents[0]);
        foreach (var content in contents.Skip(1))
        {
            _vault.Write(Book, content);
            await _vault.Versioner.StoreAsync(Main, default);
        }
    }

    protected string[] Contents() => _vault.History(Main).Select(File.ReadAllText).ToArray();

    protected Running<HistoryService> Run()
    {
        var history = _vault.NewHistory();
        history.Stored += _asked.Add;
        return new Running<HistoryService>(history, history.RunAsync);
    }

    protected async Task<StoredVersion> Asked()
    {
        await TestVault.Until(() => _asked.Count > 0, "the changelog question");
        return Assert.Single(_asked);
    }

    protected static Task Is(HistoryService history, DraftState state) =>
        TestVault.Until(() => history.Drafts is [{ } draft] && draft.State == state, $"the draft to be {state}");

    /// <summary>Opens, optionally changes and closes the draft, as someone would in Excel.</summary>
    protected async Task Edit(string? content)
    {
        var path = _vault.Opener.Opened[^1];
        _vault.Probe.Open(path);
        await Task.Delay(400);
        if (content is not null) File.WriteAllText(path, content);
        _vault.Probe.Close(path);
    }

}

public class RestoreHistoryTests : HistoryTestBase
{
    [Fact]
    public async Task Restoring_2_when_3_is_latest_makes_4_and_keeps_3()
    {
        await Store("one", "two", "three");
        Assert.Equal(4, await _vault.NewHistory().RestoreAsync(Book, _vault.Registry.Version(Book, 2), default));
        Assert.Equal("two", File.ReadAllText(Main));
        Assert.Equal(["one", "two", "three", "two"], Contents());
        Assert.Equal((VersionOutcome.Unchanged, 4), ((await _vault.Versioner.StoreAsync(Main, default)) is var r ? (r.Outcome, r.Number) : default));
    }

    [Fact]
    public async Task Restoring_first_stores_changes_that_have_no_version()
    {
        await Store("one", "two");
        _vault.Write(Book, "not versioned yet");
        Assert.Equal(4, await _vault.NewHistory().RestoreAsync(Book, _vault.Registry.Version(Book, 1), default));
        Assert.Equal(["one", "two", "not versioned yet", "one"], Contents());
        Assert.Equal("one", File.ReadAllText(Main));
    }

    [Fact]
    public async Task Never_replaces_an_edit_made_during_the_restore()
    {
        await Store("one", "two");
        // The same size and moment as the stored content, so only the content itself shows the difference.
        _vault.Registry.Before = step => { if (step == "restore") File.WriteAllText(Main, "TWO"); };
        await _vault.NewHistory().RestoreAsync(Book, _vault.Registry.Version(Book, 1), default);
        Assert.Equal("TWO", File.ReadAllText(Main));
    }

    [Fact]
    public async Task Refuses_to_restore_while_the_file_is_open()
    {
        await Store("one", "two");
        using (new FileStream(Main, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            await Assert.ThrowsAsync<FileInUseException>(() => _vault.NewHistory().RestoreAsync(Book, _vault.Registry.Version(Book, 1), default));
        Assert.Equal("two", File.ReadAllText(Main));
        Assert.Equal(2, _vault.Registry.Reservations);
    }

    [Fact]
    public async Task Refuses_a_history_copy_that_was_changed()
    {
        await Store("one", "two");
        File.WriteAllText(_vault.History(Main)[0], "tampered");
        var history = _vault.NewHistory();
        var version = _vault.Registry.Version(Book, 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => history.RestoreAsync(Book, version, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => history.StartDraftAsync(Book, version, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => history.OpenCopyAsync(Book, version, default));
        Assert.Equal("two", File.ReadAllText(Main));
    }

    [Fact]
    public async Task Brings_back_a_missing_file()
    {
        await Store("one", "two");
        File.Delete(Main);
        Assert.Equal(3, await _vault.NewHistory().RestoreAsync(Book, _vault.Registry.Version(Book, 2), default));
        Assert.Equal("two", File.ReadAllText(Main));
    }

    [Fact]
    public async Task Opens_the_main_file_or_its_folder_and_says_when_it_is_missing()
    {
        await Store("one", "two");
        var history = _vault.NewHistory();
        history.OpenMain(Book, folder: false);
        history.OpenMain(Book, folder: true);
        Assert.Equal([Main], _vault.Opener.Opened);
        Assert.Equal([Main], _vault.Opener.Folders);
        File.Move(Main, Main + ".away");
        Assert.Throws<FileNotFoundException>(() => history.OpenMain(Book, folder: false));
    }

    [Fact]
    public async Task Opens_a_read_only_copy_and_never_the_stored_version()
    {
        await Store("one", "two");
        var history = _vault.NewHistory();
        for (var i = 0; i < 2; i++) await history.OpenCopyAsync(Book, _vault.Registry.Version(Book, 1), default);
        Assert.Equal(_vault.Opener.Opened[0], _vault.Opener.Opened[1]);
        Assert.EndsWith("Book1 (version 1).xlsx", _vault.Opener.Opened[0]);
        Assert.StartsWith(_vault.Paths.Opened, _vault.Opener.Opened[0]);
        Assert.True(File.GetAttributes(_vault.Opener.Opened[0]).HasFlag(FileAttributes.ReadOnly));
    }

    [Theory]
    [InlineData("confirm", false)]
    [InlineData("confirm", true)]
    public async Task A_restore_cut_short_is_completed_after_a_restart(string brokenStep, bool editedAfterwards)
    {
        await Store("one", "two");
        _vault.Registry.Before = step => { if (step == brokenStep) throw new ApiException(0, "power cut"); };
        await Assert.ThrowsAsync<ApiException>(() => _vault.NewHistory().RestoreAsync(Book, _vault.Registry.Version(Book, 1), default));
        if (editedAfterwards) File.WriteAllText(Main, "edited afterwards");
        _vault.Registry.Before = null;

        await using var running = Run();
        await TestVault.Until(() => _vault.Registry.Confirmed(Book, 3) is not null, "the restore to finish");
        Assert.Equal(editedAfterwards ? "edited afterwards" : "one", File.ReadAllText(Main));
        Assert.Equal(["one", "two", "one"], Contents());
        await TestVault.Until(() => _vault.Versioner.StoreAsync(Main, default).Result.Number == (editedAfterwards ? 4 : 3), "the next check");
    }
}

public class DraftHistoryTests : HistoryTestBase
{
    [Fact]
    public async Task Editing_from_3_of_5_makes_6_and_asks_what_changed()
    {
        await Store("one", "two", "three", "four", "five");
        await using var running = Run();
        await running.Item.StartDraftAsync(Book, _vault.Registry.Version(Book, 3), default);
        Assert.Equal("three", File.ReadAllText(_vault.Opener.Opened[0]));
        await Edit("three, edited");
        Assert.Equal("five", File.ReadAllText(Main));
        await TestVault.Until(() => running.Item.Drafts.Count == 0, "the draft to finish");
        Assert.Equal("three, edited", File.ReadAllText(Main));
        Assert.Equal(["one", "two", "three", "four", "five", "three, edited"], Contents());
        Assert.Equal(3, _vault.Registry.Version(Book, 6).BasedOn);
        Assert.Equal(6, (await Asked()).Number);
    }

    [Fact]
    public async Task Closing_a_draft_without_a_change_adds_nothing()
    {
        await Store("one", "two");
        await using var running = Run();
        await running.Item.StartDraftAsync(Book, _vault.Registry.Version(Book, 1), default);
        await Edit(null);
        await TestVault.Until(() => running.Item.Drafts.Count == 0, "the draft to end");
        Assert.Equal(["one", "two"], Contents());
        Assert.Equal("two", File.ReadAllText(Main));
        Assert.Single(_vault.Registry.Discarded);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Asks_before_replacing_a_main_file_that_changed_meanwhile()
    {
        await Store("one", "two");
        await using var running = Run();
        await running.Item.StartDraftAsync(Book, _vault.Registry.Version(Book, 1), default);
        _vault.Write(Book, "changed meanwhile");
        await Edit("draft");
        await Is(running.Item, DraftState.NeedsAnswer);
        Assert.Equal("changed meanwhile", File.ReadAllText(Main));

        await running.Item.FinishAsync(running.Item.Drafts[0].Key, mayReplace: true, default);
        await TestVault.Until(() => running.Item.Drafts.Count == 0, "the draft to finish");
        Assert.Equal(["one", "two", "changed meanwhile", "draft"], Contents());
        Assert.Equal("draft", File.ReadAllText(Main));
    }

    [Fact]
    public async Task A_draft_waits_while_the_main_file_is_open()
    {
        await Store("one", "two");
        await using var running = Run();
        await running.Item.StartDraftAsync(Book, _vault.Registry.Version(Book, 1), default);
        using (new FileStream(Main, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            await Edit("draft");
            await Is(running.Item, DraftState.Finishing);
            await TestVault.Quiet();
            Assert.Contains("open in Excel", running.Item.Drafts[0].Message);
            Assert.Equal(2, _vault.History(Main).Length);
        }
        await TestVault.Until(() => running.Item.Drafts.Count == 0, "the draft to finish");
        Assert.Equal("draft", File.ReadAllText(Main));
    }

    [Fact]
    public async Task A_saved_draft_is_offered_again_after_a_restart()
    {
        await Store("one", "two");
        await using (var first = Run())
        {
            await first.Item.StartDraftAsync(Book, _vault.Registry.Version(Book, 1), default);
            File.WriteAllText(_vault.Opener.Opened[0], "saved before the power cut");
        }
        await using var second = Run();
        await Is(second.Item, DraftState.Offered);
        await TestVault.Quiet();
        Assert.Equal("two", File.ReadAllText(Main));
        await second.Item.FinishAsync(second.Item.Drafts[0].Key, false, default);
        await TestVault.Until(() => second.Item.Drafts.Count == 0, "the draft to finish");
        Assert.Equal("saved before the power cut", File.ReadAllText(Main));
        Assert.Equal(3, (await Asked()).Number);
    }

    [Fact]
    public async Task A_draft_cut_short_while_being_stored_is_completed_once()
    {
        await Store("one", "two");
        await using (var first = Run())
        {
            await first.Item.StartDraftAsync(Book, _vault.Registry.Version(Book, 1), default);
            _vault.Registry.Before = step => { if (step == "confirm") throw new ApiException(0, "power cut"); };
            await Edit("draft");
            await TestVault.Until(() => first.Item.Drafts is [{ Message: "power cut" }], "the failure");
        }
        _vault.Registry.Before = null;
        await using var second = Run();
        await TestVault.Until(() => second.Item.Drafts.Count == 0, "the draft to finish");
        Assert.Equal(["one", "two", "draft"], Contents());
        Assert.Equal(3, _vault.Registry.Reservations);
        await Asked();
    }
}
