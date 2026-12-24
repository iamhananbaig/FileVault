using FileVault.Core;

namespace FileVault.Tests;

public class VersionerTests
{
    private readonly TestVault _vault = new();

    private Task<VersionResult> Store(string book) => _vault.Versioner.StoreAsync(book, default);

    [Fact]
    public async Task Numbers_each_change_and_keeps_earlier_versions()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        Assert.Equal((true, 1), Short(await Store(book)));
        _vault.Write("Book1.xlsx", "150!");
        Assert.Equal((true, 2), Short(await Store(book)));
        Assert.Equal(["100", "150!"], _vault.History(book).Select(File.ReadAllText));
    }

    [Fact]
    public async Task No_version_without_a_change_even_with_a_new_modified_time()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        await Store(book);
        Assert.Equal((false, 1), Short(await Store(book)));
        File.SetLastWriteTimeUtc(book, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal((false, 1), Short(await Store(book)));
        Assert.Single(_vault.History(book));
    }

    [Fact]
    public async Task A_change_during_the_copy_starts_it_again()
    {
        var book = _vault.Write("Book1.xlsx", "old");
        var copies = 0;
        _vault.Versioner.AfterCopy = _ => { if (++copies == 1) _vault.Write("Book1.xlsx", "newer"); };
        Assert.Equal((true, 1), Short(await Store(book)));
        Assert.Equal(2, copies);
        Assert.Equal("newer", File.ReadAllText(Assert.Single(_vault.History(book))));
    }

    [Fact]
    public async Task A_damaged_copy_is_made_again()
    {
        var book = _vault.Write("Book1.xlsx", "good");
        var copies = 0;
        _vault.Versioner.AfterCopy = partial => { if (++copies == 1) File.WriteAllText(partial, "bad!"); };
        await Store(book);
        Assert.Equal("good", File.ReadAllText(Assert.Single(_vault.History(book))));
    }

    [Fact]
    public async Task A_copy_that_never_matches_is_not_a_version()
    {
        var book = _vault.Write("Book1.xlsx", "good");
        _vault.Versioner.AfterCopy = partial => File.WriteAllText(partial, "bad!");
        await Assert.ThrowsAsync<IOException>(() => Store(book));
        Assert.Empty(_vault.History(book));
        Assert.Null(_vault.Journal.Latest(book));
    }

    [Fact]
    public async Task Adopts_a_version_stored_just_before_the_app_stopped()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        Directory.CreateDirectory(_vault.Paths.HistoryFolder(book));
        File.Copy(book, _vault.Paths.HistoryFile(book, 1));
        Assert.Equal((true, 1), Short(await Store(book)));
        Assert.Single(_vault.History(book));
    }

    [Fact]
    public async Task Never_reuses_a_number_the_record_has_lost()
    {
        var book = _vault.Write("Book1.xlsx", "now");
        Directory.CreateDirectory(_vault.Paths.HistoryFolder(book));
        File.WriteAllText(_vault.Paths.HistoryFile(book, 7), "earlier");
        Assert.Equal((true, 8), Short(await Store(book)));
    }

    [Fact]
    public async Task The_record_survives_a_line_cut_short()
    {
        var book = _vault.Write("Book1.xlsx", "100");
        await Store(book);
        File.AppendAllText(_vault.Paths.Journal, "{\"File\":\"Book1.xl");
        var reloaded = new VersionJournal(_vault.Paths, _vault.Writer);
        Assert.Equal(1, reloaded.DamagedLines);
        reloaded.Add(reloaded.Latest(book)! with { Number = 2 });
        Assert.Equal(2, new VersionJournal(_vault.Paths, _vault.Writer).Latest(book)!.Number);
    }

    private static (bool, int) Short(VersionResult result) => (result.Created, result.Number);
}
