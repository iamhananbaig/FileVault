using FileVault.Core;

namespace FileVault.Tests;

public class GuardedWriterTests
{
    private readonly TestVault _vault = new();

    [Theory]
    [InlineData(@"..\outside.txt")]
    [InlineData(@"Records\..\..\outside.txt")]
    [InlineData(@"C:\outside.txt")]
    [InlineData(@"\\server\share\outside.txt")]
    [InlineData(".")]
    public void Refuses_paths_outside_the_test_folder(string path) =>
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Resolve(path));

    [Fact]
    public void Refuses_a_folder_that_only_starts_with_the_same_name() =>
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Resolve(_vault.Paths.Root + "2\\a.txt"));

    [Fact]
    public void Refuses_a_path_from_the_server_that_leaves_the_vault() =>
        Assert.Throws<UnauthorizedAccessException>(() =>
            _vault.Writer.CreateOwnFile(_vault.Paths.FromRelative("../../../evil.xlsx") + GuardedWriter.PartialSuffix));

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
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Append(book, "x"));
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.Publish(book, _vault.Paths.HistoryFile(book, 1)));
        Assert.Equal("mine", File.ReadAllText(book));
    }

    [Fact]
    public void Never_replaces_an_existing_version()
    {
        var final = _vault.Paths.HistoryFile(Path.Combine(_vault.Paths.Vault, "Book1.xlsx"), 1);
        var partial = final + GuardedWriter.PartialSuffix;
        _vault.Writer.CreateOwnFile(partial).Dispose();
        File.WriteAllText(final, "kept");
        Assert.Throws<IOException>(() => _vault.Writer.Publish(partial, final));
        Assert.Equal("kept", File.ReadAllText(final));
    }

    [Fact]
    public void Moves_only_from_downloads_and_desktop_and_never_replaces_in_recovery()
    {
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.MoveToRecovery(_vault.Write("Book1.xlsx", "main")));
        var first = _vault.Writer.MoveToRecovery(_vault.Download("Book1.xlsx", "one"));
        var second = _vault.Writer.MoveToRecovery(_vault.Download("Book1.xlsx", "two"));
        Assert.Equal(["one", "two"], new[] { first, second }.Select(File.ReadAllText));
    }

    [Fact]
    public void Replaces_a_main_file_only_when_its_content_is_stored()
    {
        var main = _vault.Write("Book1.xlsx", "stored");
        var stored = FileStamp.Read(main);
        var partial = main + GuardedWriter.PartialSuffix;
        File.WriteAllText(partial, "older version");
        _vault.Write("Book1.xlsx", "newer than the stored version");
        Assert.Throws<IOException>(() => _vault.Writer.ReplaceMain(partial, main, stored));
        Assert.Throws<IOException>(() => _vault.Writer.ReplaceMain(partial, main, null));
        Assert.Equal("newer than the stored version", File.ReadAllText(main));

        var history = _vault.Paths.HistoryFile(main, 1);
        Directory.CreateDirectory(Path.GetDirectoryName(history)!);
        File.WriteAllText(history, "kept");
        File.WriteAllText(history + GuardedWriter.PartialSuffix, "x");
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.ReplaceMain(history + GuardedWriter.PartialSuffix, history, FileStamp.Read(history)));
        Assert.Throws<UnauthorizedAccessException>(() => _vault.Writer.MakeReadOnly(main));
    }
}
