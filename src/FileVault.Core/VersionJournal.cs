namespace FileVault.Core;

/// <summary>The latest version this PC knows of. Laravel holds the real record; this saves reading files again.</summary>
public sealed record JournalEntry(string File, int Number, string Sha256, long Size, DateTime ModifiedUtc)
{
    public FileStamp Stamp => new(Size, ModifiedUtc);
}

public sealed class VersionJournal(VaultPaths paths, GuardedWriter writer)
{
    private readonly RecordFile<JournalEntry> _records = new(paths.Journal, writer, e => e.File);

    public int DamagedLines => _records.DamagedLines;

    public JournalEntry? Latest(string workbook) => _records.Find(paths.Relative(workbook));

    public void Add(string workbook, int number, string sha256, FileStamp stamp) =>
        _records.Save(new JournalEntry(paths.Relative(workbook), number, sha256, stamp.Size, stamp.ModifiedUtc));
}
