using FileVault.Core;

namespace FileVault.Tests;

public class SubmissionTests
{
    private readonly TestVault _vault = new();

    private SubmissionPart Part(string name, string file, string text)
    {
        var book = _vault.Filed(file, text);
        var relative = _vault.Paths.Relative(book);
        // The fake registry does not know the stored path, so it is given here.
        return new SubmissionPart(name, null, _vault.Registry.Version(relative, 1) with { RelativePath = _vault.Paths.Relative(_vault.Paths.HistoryFile(book, 1)) });
    }

    private SubmissionFolder Folder() => new(_vault.Paths, _vault.Writer, _vault.Logs, new SemaphoreSlim(1, 1));

    [Fact]
    public async Task Copies_are_named_in_order_and_an_earlier_folder_is_never_changed()
    {
        SubmissionPart[] parts = [Part("Reply", "r.docx", "reply"), Part("Annex-A", "a.xlsx", "a"), Part("Annex-B", "b.pdf", "b")];
        var first = await Folder().CreateAsync("PRA-Nov26", 1, parts, default);
        Assert.Equal(["00_Reply.docx", "01_Annex-A.xlsx", "02_Annex-B.pdf"], Directory.GetFiles(first).Select(Path.GetFileName).Order());
        File.WriteAllText(Path.Combine(first, "00_Reply.docx"), "signed");

        var second = await Folder().CreateAsync("PRA-Nov26", 1, parts, default);
        Assert.EndsWith("PRA-Nov26-R1 (2)", second);
        Assert.Equal("signed", File.ReadAllText(Path.Combine(first, "00_Reply.docx")));
        Assert.DoesNotContain(_vault.Paths.FindDocuments(), p => p.Contains("_Submissions")); // Never taken for filed documents.
    }

    [Fact]
    public async Task A_changed_or_missing_stored_copy_is_never_used()
    {
        var part = Part("Reply", "r.docx", "reply");
        File.WriteAllText(_vault.Paths.FromRelative(part.Version!.RelativePath), "tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => Folder().CreateAsync("C", 1, [part], default));
        await Assert.ThrowsAsync<InvalidDataException>(() => Folder().CreateAsync("C", 1, [new SubmissionPart("Annex-A", null, null)], default));
    }

    [Theory]
    [InlineData(@"..\..\..\out")]
    [InlineData(@"C:\out")]
    public async Task A_case_code_cannot_lead_outside_the_vault(string code) =>
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Folder().CreateAsync(code, 1, [Part("Reply", "r.docx", "x")], default));
}
