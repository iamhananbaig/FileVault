namespace FileVault.Core;

/// <summary>The latest version this PC knows of. Laravel holds the real record; this saves reading files again.</summary>
public sealed record JournalEntry(string File, int Number, string Sha256, long Size, DateTime ModifiedUtc, DateTime RecordedUtc = default)
{
    public FileStamp Stamp => new(Size, ModifiedUtc);

    /// <summary>True when an equal stamp is enough to say the content is the same.</summary>
    public bool IsCertain => !Stamp.IsFreshAt(RecordedUtc);
}

public sealed class VersionJournal(VaultPaths paths, GuardedWriter writer, TimeProvider time)
{
    private readonly RecordFile<JournalEntry> _records = new(paths.Journal, writer, e => e.File);

    public int DamagedLines => _records.DamagedLines;

    /// <summary>Full paths of every document this PC knows.</summary>
    public IEnumerable<string> Paths => _records.All.Select(e => paths.FromRelative(e.File));

    public JournalEntry? Latest(string workbook) => _records.Find(paths.Relative(workbook));

    public void Add(string workbook, int number, string sha256, FileStamp stamp, DateTimeOffset? at = null) =>
        _records.Save(new JournalEntry(paths.Relative(workbook), number, sha256, stamp.Size, stamp.ModifiedUtc, (at ?? time.GetUtcNow()).UtcDateTime));
}
