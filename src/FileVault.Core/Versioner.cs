using System.Diagnostics;

namespace FileVault.Core;

public enum VersionOutcome { Stored, Unchanged, NotFiled, Held }

/// <summary>VersionId is 0 unless this call stored the version.</summary>
public sealed record VersionResult(VersionOutcome Outcome, int Number, FileStamp Stamp, TimeSpan CopyTime = default, long VersionId = 0);

/// <summary>A version made from an edit on this PC, so its changelog can be asked for (V11).</summary>
public sealed record StoredVersion(long VersionId, string Name, int Number);

/// <summary>
/// The content of one close, copied to this PC because the server could not be reached (V1, V3). Without it, the
/// next edit would replace this one before it became a version.
/// </summary>
public sealed record HeldVersion(Guid Key, string File, string Sha256, FileStamp Stamp, DateTimeOffset At, bool EditedHere, bool IsDone = false);

/// <summary>Stores a version so that a partial or mixed copy can never count as one.</summary>
public sealed class Versioner(
    VaultPaths paths, GuardedWriter writer, VersionJournal journal, IVersionRegistry registry, TimeProvider time)
{
    private const int Attempts = 5;
    private readonly RecordFile<HeldVersion> _held = new(paths.HeldRecord, writer, h => h.Key.ToString());

    /// <summary>A held edit was dealt with. The version is null when it was already in the history, or its copy was damaged.</summary>
    public event Action<HeldVersion, ReservedVersion?, string>? HeldSettled;

    /// <summary>The files with edits waiting on this PC, as paths inside the vault.</summary>
    public IReadOnlyList<string> HeldFiles => _held.All.Where(h => !h.IsDone).Select(h => h.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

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
        var file = paths.Relative(workbook);
        var waiting = Held(file);
        if (waiting.Count == 0 && latest?.Stamp == stamp && latest.IsCertain) return new VersionResult(VersionOutcome.Unchanged, latest.Number, stamp);

        var hash = await FileCopier.HashAsync(workbook, cancel);
        if (FileStamp.Read(workbook) != stamp) return null;
        if (waiting.Count == 0 && latest is not null && await IsVersionAsync(latest.Number, latest.Sha256)) return Unchanged(latest.Number);

        try
        {
            await SendHeldAsync(file, cancel); // Earlier edits come first.
            return await SendAsync();
        }
        catch (Exception error) when ((latest is not null || editedHere) && error is ApiException { Status: not 409 } or NotConfirmedException)
        {
            return await HoldAsync();
        }

        async Task<VersionResult?> SendAsync()
        {
            // Another PC may have stored this content already, or a later version.
            var remote = await FindAsync(file, cancel);
            if (remote is null) return new VersionResult(VersionOutcome.NotFiled, 0, stamp);
            if (await IsVersionAsync(remote.LatestNumber, remote.LatestSha256)) return Unchanged(remote.LatestNumber);

            var timer = Stopwatch.StartNew();
            TimeSpan copyTime = default;
            var version = await PlaceAsync(remote, workbook, hash, stamp.Size, editedHere, cancel, partial =>
            {
                copyTime = timer.Elapsed;
                AfterCopy?.Invoke(partial);
                return FileStamp.Read(workbook) == stamp; // Changed during the copy (P6).
            });
            if (version is null) return null;
            journal.Add(workbook, version.Number, hash, stamp);
            return new VersionResult(VersionOutcome.Stored, version.Number, stamp, copyTime, version.Id);
        }

        async Task<VersionResult?> HoldAsync()
        {
            if (Held(file) is not [.., { } last] || last.Sha256 != hash)
            {
                var held = new HeldVersion(Guid.NewGuid(), file, hash, stamp, time.GetUtcNow(), editedHere);
                if (await FileCopier.CopyCheckedAsync(writer, workbook, paths.HeldFile(held), hash, cancel, _ => FileStamp.Read(workbook) == stamp) is null) return null;
                _held.Save(held);
            }
            return new VersionResult(VersionOutcome.Held, latest?.Number ?? 0, stamp);
        }

        Task<bool> IsVersionAsync(int number, string sha256) =>
            SameContent.IsSameAsync(workbook, hash, paths.HistoryFile(workbook, number), sha256, cancel);

        VersionResult Unchanged(int number)
        {
            journal.Add(workbook, number, hash, stamp);
            return new VersionResult(VersionOutcome.Unchanged, number, stamp);
        }
    }

    /// <summary>Turns the edits held for one file into versions, oldest first. Throws while the server cannot be reached.</summary>
    public async Task SendHeldAsync(string file, CancellationToken cancel)
    {
        foreach (var held in Held(file))
        {
            var (version, message) = await SendOneAsync(held, cancel);
            _held.Save(held with { IsDone = true });
            HeldSettled?.Invoke(held, version, message);
        }
    }

    private async Task<(ReservedVersion?, string)> SendOneAsync(HeldVersion held, CancellationToken cancel)
    {
        var (source, workbook) = (paths.HeldFile(held), paths.FromRelative(held.File));
        if (!File.Exists(source) || await FileCopier.HashAsync(source, cancel) != held.Sha256) return (null, "the copy kept on this PC is damaged, so it was not stored");
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var remote = await FindAsync(held.File, cancel);
            if (remote is null) return (null, "was put here without being filed, so it has no versions");
            if (await SameContent.IsSameAsync(source, held.Sha256, paths.HistoryFile(workbook, remote.LatestNumber), remote.LatestSha256, cancel))
                return (null, $"the edit kept on this PC is already version {remote.LatestNumber}");
            if (await PlaceAsync(remote, source, held.Sha256, held.Stamp.Size, held.EditedHere, cancel) is not { } version) continue;
            journal.Add(workbook, version.Number, held.Sha256, held.Stamp, held.At);
            return (version, $"stored version {version.Number}, kept on this PC since {held.At.LocalDateTime:d MMM, HH:mm}");
        }
        throw new IOException("The kept copy could not be stored.");
    }

    private IReadOnlyList<HeldVersion> Held(string file) =>
        _held.All.Where(h => !h.IsDone && h.File.Equals(file, StringComparison.OrdinalIgnoreCase)).OrderBy(h => h.At).ToList();

    private async Task<RemoteFile?> FindAsync(string file, CancellationToken cancel)
    {
        var remote = await registry.FindAsync(file, cancel);
        if (remote is null && journal.Latest(paths.FromRelative(file)) is not null) throw new NotConfirmedException();
        return remote;
    }

    /// <summary>Reserves the next number, stores the content under it and confirms it. Returns null when it must be tried again.</summary>
    private async Task<ReservedVersion?> PlaceAsync(RemoteFile remote, string source, string hash, long size, bool editedHere, CancellationToken cancel, Func<string, bool>? check = null)
    {
        var reserved = await registry.ReserveVersionAsync(remote.Id, remote.LatestNumber, hash, null, editedHere, cancel);
        var final = paths.FromRelative(reserved.RelativePath);
        if (File.Exists(final))
        {
            // The app stopped after storing this copy but before confirming it. It was checked, so it counts.
            var stored = await FileCopier.HashAsync(final, cancel);
            await registry.ConfirmAsync(reserved.Id, stored, new FileInfo(final).Length, cancel);
            return stored == hash ? reserved : null; // Otherwise this content needs the next number.
        }
        if (await FileCopier.CopyCheckedAsync(writer, source, final, hash, cancel, check) is null) return null;
        await registry.ConfirmAsync(reserved.Id, hash, size, cancel);
        return reserved;
    }

    /// <summary>The file was filed here, but the server has not confirmed version 1 yet.</summary>
    private sealed class NotConfirmedException() : IOException("Version 1 is not confirmed yet.");
}
