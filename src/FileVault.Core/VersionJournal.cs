using System.Text.Json;

namespace FileVault.Core;

/// <summary>One line of the journal. Seen means the content matched this version but had a new modified time.</summary>
public sealed record JournalEntry(
    string File, int Number, string Sha256, long Size, DateTime ModifiedUtc, DateTime RecordedUtc, bool Seen = false)
{
    public FileStamp Stamp => new(Size, ModifiedUtc);
}

/// <summary>
/// Stands in for Laravel's version records during the trial. Lines are only ever added, so a power cut
/// can damage at most the last one.
/// </summary>
public sealed class VersionJournal
{
    private readonly VaultPaths _paths;
    private readonly GuardedWriter _writer;
    private readonly Dictionary<string, JournalEntry> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public VersionJournal(VaultPaths paths, GuardedWriter writer)
    {
        _paths = paths;
        _writer = writer;
        if (!File.Exists(paths.Journal)) return;
        foreach (var line in File.ReadLines(paths.Journal))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<JournalEntry>(line) is { File: not null } entry) _latest[entry.File] = entry;
            }
            catch (JsonException)
            {
                DamagedLines++;
            }
        }
    }

    public int DamagedLines { get; }

    public JournalEntry? Latest(string workbook)
    {
        lock (_gate) return _latest.GetValueOrDefault(_paths.Relative(workbook));
    }

    public void Add(JournalEntry entry)
    {
        lock (_gate)
        {
            // The leading line break keeps this entry separate from one cut short earlier.
            _writer.AppendToTrial(_paths.Journal, "\n" + JsonSerializer.Serialize(entry) + "\n");
            _latest[entry.File] = entry;
        }
    }
}
