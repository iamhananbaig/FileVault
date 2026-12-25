namespace FileVault.Core;

public enum FilingState { Waiting, Copying, Filed, Failed }

/// <summary>One file on its way to the vault. Saved after every step, so it carries on after a restart (P3).</summary>
public sealed record FilingItem(
    Guid Id, string Original, FileStamp OriginalStamp, long DocumentTypeId, DateOnly DocDate, string Subject, DateTimeOffset AddedAt)
{
    public FilingState State { get; init; } = FilingState.Waiting;
    public string? Sha256 { get; init; }
    public ReservedFile? Reserved { get; init; }

    /// <summary>Set just before the main file gets its name. From then on, a file there is ours, even if edited.</summary>
    public bool MainStarted { get; init; }

    public string? Message { get; init; }
    public CaseLink? Case { get; init; }
}

/// <summary>Copies files to the vault in the background, one at a time (F4, F7, P1 to P4).</summary>
public sealed class FilingQueue(
    VaultPaths paths, GuardedWriter writer, IVersionRegistry registry, VersionJournal journal, TrialLogs logs,
    SemaphoreSlim transfer, TimeSpan firstRetry, TimeProvider time)
{
    private readonly RecordFile<FilingItem> _records = new(paths.QueueRecord, writer, i => i.Id.ToString());
    private readonly Dictionary<Guid, (DateTimeOffset At, int Failures)> _retries = [];
    private readonly SemaphoreSlim _wake = new(0);

    public event Action? Changed;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<FilingItem> Items => _records.All.OrderByDescending(i => i.AddedAt).ToList();

    public int Unfinished => _records.All.Count(i => i.State is FilingState.Waiting or FilingState.Copying);

    /// <summary>Only writes a short record, so the popup can close at once, however slow the share is.</summary>
    public void Add(string original, long documentTypeId, DateOnly date, string subject, CaseLink? link = null)
    {
        var stamp = FileStamp.Read(original) ?? throw new FileNotFoundException("The file is no longer there.", original);
        Save(new FilingItem(Guid.NewGuid(), original, stamp, documentTypeId, date, subject, time.GetUtcNow()) { Case = link });
        _wake.Release();
    }

    public void TryAgain(Guid id)
    {
        if (_records.Find(id.ToString()) is { State: FilingState.Failed } item)
            Save(item with { State = FilingState.Waiting, Message = null });
        WakeUp();
    }

    /// <summary>Tries everything now, for example after signing in.</summary>
    public void WakeUp()
    {
        lock (_retries) _retries.Clear();
        _wake.Release();
    }

    public async Task RunAsync(CancellationToken cancel)
    {
        while (true)
        {
            foreach (var item in _records.All.Where(i => i.State is FilingState.Waiting or FilingState.Copying).OrderBy(i => i.AddedAt))
            {
                (DateTimeOffset At, int Failures) retry;
                lock (_retries) _retries.TryGetValue(item.Id, out retry);
                if (time.GetUtcNow() < retry.At) continue;

                await transfer.WaitAsync(cancel);
                try
                {
                    await FileAsync(item with { State = FilingState.Copying, Message = null }, cancel);
                }
                catch (Exception error) when (Retry.IsTemporary(error))
                {
                    var wait = Retry.Wait(firstRetry, retry.Failures);
                    lock (_retries) _retries[item.Id] = (time.GetUtcNow() + wait, retry.Failures + 1);
                    Save(_records.Find(item.Id.ToString())! with { State = FilingState.Waiting, Message = error.Message });
                }
                catch (Exception error) when (error is ApiException or InvalidDataException)
                {
                    logs.Note($"{Path.GetFileName(item.Original)}: could not be filed. {error.Message}");
                    Save(_records.Find(item.Id.ToString())! with { State = FilingState.Failed, Message = error.Message });
                }
                finally
                {
                    transfer.Release();
                }
            }
            await _wake.WaitAsync(TimeSpan.FromSeconds(1), cancel);
        }
    }

    /// <summary>Every step can be repeated safely, because the app may stop between any two of them.</summary>
    private async Task FileAsync(FilingItem item, CancellationToken cancel)
    {
        var name = Path.GetFileName(item.Original);
        var queued = Path.Combine(paths.Queue, item.Id + Path.GetExtension(item.Original));
        Save(item);

        if (item.Sha256 is null || !File.Exists(queued))
        {
            if (FileStamp.Read(item.Original) is not { } stamp)
                throw new InvalidDataException("The original file is no longer there.");
            var hash = await FileCopier.HashAsync(item.Original, cancel);
            Save(item = item with { Sha256 = hash, OriginalStamp = stamp });
            if (File.Exists(queued))
            {
                if (await FileCopier.HashAsync(queued, cancel) != hash)
                    throw new InvalidDataException("The original changed while it was being filed. File it again.");
            }
            else if (await FileCopier.CopyCheckedAsync(writer, item.Original, queued, hash, cancel) is null)
            {
                throw new IOException("The original changed while it was being copied.");
            }
        }

        if (item.Reserved is null)
            Save(item = item with
            {
                Reserved = await registry.ReserveFileAsync(new FilingRequest(item.Id, item.DocumentTypeId, item.DocDate,
                    item.Subject, Path.GetExtension(item.Original).TrimStart('.').ToLowerInvariant(), item.Case), cancel),
            });

        await StoreCopyAsync(paths.FromRelative(item.Reserved!.Version.RelativePath));

        var main = paths.FromRelative(item.Reserved.RelativePath);
        if (!item.MainStarted)
        {
            // The same content is fine: after the database was restored, a filed document may have to be filed again.
            if (File.Exists(main) && await FileCopier.HashAsync(main, cancel) != item.Sha256) throw new InvalidDataException($"A file with this name is already in the vault: {item.Reserved.RelativePath}");
            Save(item = item with { MainStarted = true });
        }
        if (!File.Exists(main))
        {
            var stamp = await FileCopier.CopyCheckedAsync(writer, queued, main, item.Sha256!, cancel)
                ?? throw new IOException("The copy did not match the original.");
            journal.Add(main, 1, item.Sha256!, stamp);
        }

        await registry.ConfirmAsync(item.Reserved.Version.Id, item.Sha256!, new FileInfo(queued).Length, cancel);
        Save(item with { State = FilingState.Filed, Message = await MoveOriginalAsync() });
        logs.Note($"{name}: filed as {item.Reserved.RelativePath}");

        async Task StoreCopyAsync(string final)
        {
            if (File.Exists(final))
            {
                if (await FileCopier.HashAsync(final, cancel) != item.Sha256)
                    throw new InvalidDataException($"A different file is already at {paths.Relative(final)}");
            }
            else if (await FileCopier.CopyCheckedAsync(writer, queued, final, item.Sha256!, cancel) is null)
            {
                throw new IOException("The copy did not match the original.");
            }
        }

        // Both copies are checked by now, so a problem here must not undo the filing.
        async Task<string?> MoveOriginalAsync()
        {
            try
            {
                // A file chosen from any other folder stays where it is.
                if (!File.Exists(item.Original) || !paths.WatchFolders.Any(folder => VaultPaths.IsInside(item.Original, folder))) return null;
                if (!await SameContent.IsSameAsync(item.Original, await FileCopier.HashAsync(item.Original, cancel), queued, item.Sha256!, cancel))
                    return "The original changed after it was filed, so it was left where it is.";
                writer.MoveToRecovery(item.Original);
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return $"Filed, but the original could not be moved to Recovery. {error.Message}";
            }
        }
    }

    private void Save(FilingItem item)
    {
        _records.Save(item);
        Changed?.Invoke();
    }
}
