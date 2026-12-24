using FileVault.Core;

namespace FileVault.Tests;

public class GuardedWriterTests
{
    private readonly TestVault _vault = new();

    [Theory]
    [InlineData(@"..\outside.txt")]
    [InlineData(@"_Trial\..\..\outside.txt")]
    [InlineData(@"C:\outside.txt")]
    [InlineData(@"\\server\share\outside.txt")]
    [InlineData(".")]
    public void Refuses_paths_outside_the_vault(string path) =>
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Resolve(path));

    [Fact]
    public void Refuses_a_folder_that_only_starts_with_the_same_name() =>
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Resolve(_vault.Paths.Root + "2\\a.txt"));

    [Fact]
    public void Refuses_to_write_through_a_link()
    {
        var link = Path.Combine(_vault.Paths.Root, "link");
        _vault.Writer.ReadAttributes = path =>
            path == link ? FileAttributes.Directory | FileAttributes.ReparsePoint : new FileInfo(path).Attributes;
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Resolve(Path.Combine(link, "a.txt")));
    }

    [Fact]
    public void Refuses_to_overwrite_a_users_file_or_a_stored_version()
    {
        var book = _vault.Write("Book1.xlsx", "mine");
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.CreateOwnFile(book));
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.CreateOwnFile(_vault.Paths.HistoryFile(book, 1)));
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.AppendToTrial(book, "x"));
        Assert.Equal("mine", File.ReadAllText(book));
    }

    [Fact]
    public void Never_replaces_an_existing_version()
    {
        var final = _vault.Paths.HistoryFile(Path.Combine(_vault.Paths.Root, "Book1.xlsx"), 1);
        var partial = final + GuardedWriter.PartialSuffix;
        _vault.Writer.CreateOwnFile(partial).Dispose();
        File.WriteAllText(final, "kept");
        Assert.Throws<IOException>(() => _vault.Writer.Publish(partial, final));
        Assert.Equal("kept", File.ReadAllText(final));
    }
}
