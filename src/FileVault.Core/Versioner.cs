using System.Diagnostics;

namespace FileVault.Core;

/// <summary>Created is false when the content had not changed.</summary>
public sealed record VersionResult(bool Created, int Number, FileStamp Stamp, TimeSpan CopyTime = default);

/// <summary>Stores a version so that a partial or mixed copy can never count as one.</summary>
public sealed class Versioner(VaultPaths paths, GuardedWriter writer, VersionJournal journal, TimeProvider time)
{
    private const int Attempts = 5;

    /// <summary>Called after each copy, before it is checked. Tests use it to change files mid-copy.</summary>
    internal Action<string>? AfterCopy { get; set; }

    public async Task<VersionResult> StoreAsync(string workbook, CancellationToken cancel)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if (attempt > 1) await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), time, cancel);
            if (await TryStoreAsync(workbook, cancel) is { } result) return result;
        }
        throw new IOException($"The file kept changing, or the copy did not match, {Attempts} times in a row.");
    }

    private async Task<VersionResult?> TryStoreAsync(string workbook, CancellationToken cancel)
    {
        var stamp = FileStamp.Read(workbook) ?? throw new FileNotFoundException("The file is no longer there.", workbook);
        var latest = journal.Latest(workbook);
        if (latest?.Stamp == stamp) return new VersionResult(false, latest.Number, stamp);

        var hash = await FileCopier.HashAsync(workbook, cancel);
        if (FileStamp.Read(workbook) != stamp) return null;
        if (latest?.Sha256 == hash)
        {
            Record(workbook, latest.Number, hash, stamp, seen: true);
            return new VersionResult(false, latest.Number, stamp);
        }

        var onDisk = paths.HighestOnDisk(workbook);
        if (onDisk > (latest?.Number ?? 0)
            && await FileCopier.HashAsync(paths.HistoryFile(workbook, onDisk), cancel) == hash)
        {
            // The app stopped after storing this version but before recording it.
            Record(workbook, onDisk, hash, stamp);
            return new VersionResult(true, onDisk, stamp);
        }

        var number = Math.Max(onDisk, latest?.Number ?? 0) + 1;
        var final = paths.HistoryFile(workbook, number);
        var partial = final + GuardedWriter.PartialSuffix;

        var timer = Stopwatch.StartNew();
        string copied;
        await using (var target = writer.CreateOwnFile(partial))
            copied = await FileCopier.CopyAsync(workbook, target, cancel);
        timer.Stop();
        AfterCopy?.Invoke(partial);

        if (copied != hash || FileStamp.Read(workbook) != stamp) return null; // Changed during the copy (P6).
        if (await FileCopier.HashAsync(partial, cancel) != hash) return null; // Damaged copy.

        writer.Publish(partial, final);
        Record(workbook, number, hash, stamp);
        return new VersionResult(true, number, stamp, timer.Elapsed);
    }

    private void Record(string workbook, int number, string hash, FileStamp stamp, bool seen = false) =>
        journal.Add(new JournalEntry(paths.Relative(workbook), number, hash, stamp.Size, stamp.ModifiedUtc,
            time.GetUtcNow().UtcDateTime, seen));
}
