using System.Diagnostics;

namespace FileVault.Core;

public enum VersionOutcome { Stored, Unchanged, NotFiled }

/// <summary>VersionId is 0 unless this call stored the version.</summary>
public sealed record VersionResult(VersionOutcome Outcome, int Number, FileStamp Stamp, TimeSpan CopyTime = default, long VersionId = 0);

/// <summary>A version made from an edit on this PC, so its changelog can be asked for (V11).</summary>
public sealed record StoredVersion(long VersionId, string Name, int Number);

/// <summary>Stores a version so that a partial or mixed copy can never count as one.</summary>
public sealed class Versioner(
    VaultPaths paths, GuardedWriter writer, VersionJournal journal, IVersionRegistry registry, TimeProvider time)
{
    private const int Attempts = 5;

    /// <summary>Called after each copy, before it is checked. Tests use it to change files mid-copy.</summary>
    internal Action<string>? AfterCopy { get; set; }

    public async Task<VersionResult> StoreAsync(string workbook, CancellationToken cancel, bool editedHere = false)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if (attempt > 1) await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), time, cancel);
            if (await TryStoreAsync(workbook, editedHere, cancel) is { } result) return result;
        }
        throw new IOException($"The file kept changing, or the copy did not match, {Attempts} times in a row.");
    }

    private async Task<VersionResult?> TryStoreAsync(string workbook, bool editedHere, CancellationToken cancel)
    {
        var stamp = FileStamp.Read(workbook) ?? throw new FileNotFoundException("The file is no longer there.", workbook);
        var latest = journal.Latest(workbook);
        if (latest?.Stamp == stamp && latest.IsCertain) return new VersionResult(VersionOutcome.Unchanged, latest.Number, stamp);

        var hash = await FileCopier.HashAsync(workbook, cancel);
        if (FileStamp.Read(workbook) != stamp) return null;
        if (latest is not null && await IsVersionAsync(latest.Number, latest.Sha256)) return Unchanged(latest.Number);

        // Another PC may have stored this content already, or a later version.
        var remote = await registry.FindAsync(paths.Relative(workbook), cancel);
        if (remote is null && latest is not null) throw new IOException("Version 1 is not confirmed yet.");
        if (remote is null)
            return new VersionResult(VersionOutcome.NotFiled, 0, stamp);
        if (await IsVersionAsync(remote.LatestNumber, remote.LatestSha256)) return Unchanged(remote.LatestNumber);

        var reserved = await registry.ReserveVersionAsync(remote.Id, remote.LatestNumber, hash, null, editedHere, cancel);
        var final = paths.FromRelative(reserved.RelativePath);
        if (File.Exists(final))
        {
            // The app stopped after storing this copy but before confirming it. It was checked, so it counts.
            var stored = await FileCopier.HashAsync(final, cancel);
            await registry.ConfirmAsync(reserved.Id, stored, new FileInfo(final).Length, cancel);
            return stored == hash ? Stored(TimeSpan.Zero) : null; // Otherwise the current content needs the next number.
        }

        var timer = Stopwatch.StartNew();
        TimeSpan copyTime = default;
        var copied = await FileCopier.CopyCheckedAsync(writer, workbook, final, hash, cancel, partial =>
        {
            copyTime = timer.Elapsed;
            AfterCopy?.Invoke(partial);
            return FileStamp.Read(workbook) == stamp; // Changed during the copy (P6).
        });
        if (copied is null) return null;
        await registry.ConfirmAsync(reserved.Id, hash, stamp.Size, cancel);
        return Stored(copyTime);

        Task<bool> IsVersionAsync(int number, string sha256) =>
            SameContent.IsSameAsync(workbook, hash, paths.HistoryFile(workbook, number), sha256, cancel);

        VersionResult Unchanged(int number)
        {
            journal.Add(workbook, number, hash, stamp);
            return new VersionResult(VersionOutcome.Unchanged, number, stamp);
        }

        VersionResult Stored(TimeSpan elapsed)
        {
            journal.Add(workbook, reserved.Number, hash, stamp);
            return new VersionResult(VersionOutcome.Stored, reserved.Number, stamp, elapsed, reserved.Id);
        }
    }
}
