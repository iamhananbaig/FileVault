using FileVault.Core;

namespace FileVault.Tests;

public class VersionerTests
{
    private readonly TestVault _vault = new();

    private async Task<(VersionOutcome, int)> Store(string book)
    {
        var result = await _vault.Versioner.StoreAsync(book, default);
        return (result.Outcome, result.Number);
    }

    [Fact]
    public async Task Numbers_each_change_and_keeps_earlier_versions()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        Assert.Equal((VersionOutcome.Unchanged, 1), await Store(book));
        _vault.Write("Book1.xlsx", "150!");
        Assert.Equal((VersionOutcome.Stored, 2), await Store(book));
        Assert.Equal(["100", "150!"], _vault.History(book).Select(File.ReadAllText));
        Assert.NotNull(_vault.Registry.Confirmed("Book1.xlsx", 2));
    }

    [Fact]
    public async Task No_version_without_a_change_even_with_a_new_modified_time()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        await Store(book);
        File.SetLastWriteTimeUtc(book, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal((VersionOutcome.Unchanged, 1), await Store(book));
        Assert.Equal(1, _vault.Registry.Reservations);
    }

    [Fact]
    public async Task A_quick_second_change_of_the_same_size_is_not_missed()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        _vault.Write("Book1.xlsx", "150");
        await Store(book);
        _vault.Write("Book1.xlsx", "160"); // On the test drive, this often has the same modified time.
        Assert.Equal((VersionOutcome.Stored, 3), await Store(book));
    }

    [Fact]
    public async Task A_file_that_was_never_filed_gets_no_version()
    {
        var book = _vault.Write("Loose.xlsx", "100");
        Assert.Equal((VersionOutcome.NotFiled, 0), await Store(book));
        Assert.Empty(_vault.History(book));
    }

    [Fact]
    public async Task Content_already_stored_by_another_pc_is_not_stored_again()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        await Store(book);
        _vault.Write("Book1.xlsx", "150!");
        var elsewhere = await _vault.Registry.ReserveVersionAsync(1, 1, "", null, true, default);
        await _vault.Registry.ConfirmAsync(elsewhere.Id, await FileCopier.HashAsync(book, default), 4, default);
        Assert.Equal((VersionOutcome.Unchanged, 2), await Store(book));
    }

    [Fact]
    public async Task A_change_during_the_copy_starts_it_again()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        _vault.Write("Book1.xlsx", "old!");
        var copies = 0;
        _vault.Versioner.AfterCopy = _ => { if (++copies == 1) _vault.Write("Book1.xlsx", "newer"); };
        Assert.Equal((VersionOutcome.Stored, 2), await Store(book));
        Assert.Equal(2, copies);
        Assert.Equal("newer", File.ReadAllText(_vault.History(book)[1]));
    }

    [Fact]
    public async Task A_damaged_copy_is_made_again()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        _vault.Write("Book1.xlsx", "good");
        var copies = 0;
        _vault.Versioner.AfterCopy = partial => { if (++copies == 1) File.WriteAllText(partial, "bad!"); };
        await Store(book);
        Assert.Equal("good", File.ReadAllText(_vault.History(book)[1]));
    }

    [Fact]
    public async Task A_copy_that_never_matches_is_not_a_version()
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        _vault.Write("Book1.xlsx", "good");
        _vault.Versioner.AfterCopy = partial => File.WriteAllText(partial, "bad!");
        await Assert.ThrowsAsync<IOException>(() => Store(book));
        Assert.Single(_vault.History(book));
        Assert.Null(_vault.Registry.Confirmed("Book1.xlsx", 2));
    }

    [Theory]
    [InlineData("150!", 2)]
    [InlineData("edited again", 3)]
    public async Task A_copy_stored_but_not_confirmed_is_kept_and_counted(string contentAtRetry, int expected)
    {
        var book = _vault.Filed("Book1.xlsx", "100");
        _vault.Write("Book1.xlsx", "150!");
        _vault.Registry.Before = step => { if (step == "confirm") throw new ApiException(0, "down"); };
        await Assert.ThrowsAsync<ApiException>(() => Store(book));

        _vault.Registry.Before = null;
        _vault.Write("Book1.xlsx", contentAtRetry);
        Assert.Equal((VersionOutcome.Stored, expected), await Store(book));
        Assert.Equal(expected, _vault.History(book).Length);
        Assert.Equal("150!", File.ReadAllText(_vault.History(book)[1]));
        Assert.All(Enumerable.Range(1, expected), n => Assert.NotNull(_vault.Registry.Confirmed("Book1.xlsx", n)));
    }

    [Fact]
    public void The_record_survives_a_line_cut_short()
    {
        var book = Path.Combine(_vault.Paths.Vault, "Book1.xlsx");
        _vault.Journal.Add(book, 1, "a", default);
        File.AppendAllText(_vault.Paths.Journal, "{\"File\":\"Book1.xl");
        var reloaded = new VersionJournal(_vault.Paths, _vault.Writer, TimeProvider.System);
        Assert.Equal(1, reloaded.DamagedLines);
        reloaded.Add(book, 2, "b", default);
        Assert.Equal(2, new VersionJournal(_vault.Paths, _vault.Writer, TimeProvider.System).Latest(book)!.Number);
    }
}
