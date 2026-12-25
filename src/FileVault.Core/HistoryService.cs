namespace FileVault.Core;

public enum DraftState { Starting, Open, Offered, Finishing, NeedsAnswer, Finished, Discarded }

/// <summary>An older version being edited on this PC (V9, V10).</summary>
public sealed record Draft(Guid Key, long FileId, string Main, int BasedOn, string BaseSha256, string BasePath)
{
    public long DraftId { get; init; }
    public string RelativePath { get; init; } = "";
    public int LatestWhenStarted { get; init; }
    public DraftState State { get; init; } = DraftState.Starting;

    /// <summary>The user agreed to replace a main file that changed since the draft was started.</summary>
    public bool MayReplace { get; init; }

    public string? Message { get; init; }
    public bool IsActive => State is not (DraftState.Finished or DraftState.Discarded);
}

/// <summary>A main file being replaced. Saved before each step, so it is completed after a power cut.</summary>
public sealed record Replacement(Guid Key, string Main, string Source, string Sha256, ReservedVersion Version, FileStamp? Stored, bool IsDone = false);

/// <summary>The file is open in Excel, on this PC or another.</summary>
public sealed class FileInUseException(string message) : IOException(message);

/// <summary>Opens, restores and edits older versions. Nothing here removes or changes a stored version.</summary>
public sealed class HistoryService(
    VaultPaths paths, GuardedWriter writer, IVersionRegistry registry, VersionJournal journal, Versioner versioner, IWorkbookProbe probe,
    IFileOpener opener, TrialLogs logs, SemaphoreSlim transfer, EngineOptions options, TimeProvider time)
{
    private readonly RecordFile<Draft> _drafts = new(paths.DraftRecord, writer, d => d.Key.ToString());
    private readonly RecordFile<Replacement> _replacements = new(paths.ReplacementRecord, writer, r => r.Key.ToString());
    private readonly Dictionary<Guid, CloseDetector> _detectors = [];
    private readonly Dictionary<Guid, (DateTimeOffset At, int Failures)> _retries = [];
    private readonly SemaphoreSlim _busy = new(1, 1);

    public event Action? Changed;
    public event Action<StoredVersion>? Stored;

    public IReadOnlyList<Draft> Drafts => _drafts.All.Where(d => d.IsActive).ToList();

    /// <summary>Opens a read-only copy, so the stored version itself cannot be changed by accident (V5).</summary>
    public async Task OpenCopyAsync(string main, VersionInfo version, CancellationToken cancel)
    {
        var source = await CheckedSourceAsync(version, cancel);
        var name = $"{Path.GetFileNameWithoutExtension(main)} (version {version.VersionNo}){Path.GetExtension(main)}";
        for (var copy = 1; ; copy++)
        {
            var target = Path.Combine(paths.Opened, $"{version.Id}-{copy}", name);
            if (!File.Exists(target))
            {
                if (await FileCopier.CopyCheckedAsync(writer, source, target, version.Sha256, cancel) is null)
                    throw new IOException("The copy did not match. Try again.");
                writer.MakeReadOnly(target);
            }
            else if (await FileCopier.HashAsync(target, cancel) != version.Sha256)
            {
                continue; // Someone saved over an earlier copy.
            }
            opener.Open(target);
            return;
        }
    }

    /// <summary>Opens the main file, or its folder (S3). Never a history copy.</summary>
    public void OpenMain(string main, bool folder)
    {
        var path = paths.FromRelative(main);
        if (!File.Exists(path)) throw new FileNotFoundException("The file is not in its place in the vault. Restore its last version to bring it back.");
        if (folder) opener.ShowInFolder(path);
        else opener.Open(path);
    }

    /// <summary>Opens a folder the app made in File Explorer.</summary>
    public void ShowFolder(string folder) => opener.ShowInFolder(Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal).First());

    /// <summary>Makes an older version the main file again, as a new version (V6, V7). Returns the new number.</summary>
    public async Task<int> RestoreAsync(string main, VersionInfo version, CancellationToken cancel)
    {
        await transfer.WaitAsync(cancel);
        try
        {
            var full = paths.FromRelative(main);
            var source = await CheckedSourceAsync(version, cancel);
            var stored = await SaveCurrentAsync(full, cancel);
            if (journal.Latest(full)?.Sha256 == version.Sha256 && stored is not null)
                throw new InvalidDataException($"The file already has the content of version {version.VersionNo}.");
            var key = Guid.NewGuid();
            var reserved = await registry.ReserveRestoreAsync(version.FileId, key, version.VersionNo, cancel);
            await ReplaceAsync(new Replacement(key, main, version.RelativePath, version.Sha256, reserved, stored), cancel);
            logs.Note($"{main}: restored version {version.VersionNo} as version {reserved.Number}");
            return reserved.Number;
        }
        finally
        {
            transfer.Release();
        }
    }

    public async Task StartDraftAsync(string main, VersionInfo version, CancellationToken cancel)
    {
        await _busy.WaitAsync(cancel);
        try
        {
            await CheckedSourceAsync(version, cancel);
            var draft = new Draft(Guid.NewGuid(), version.FileId, main, version.VersionNo, version.Sha256, version.RelativePath);
            Save(draft);
            try
            {
                draft = await PrepareAsync(draft, cancel);
            }
            catch (ApiException error) when (!error.IsTemporary)
            {
                Save(draft with { State = DraftState.Discarded, Message = error.Message });
                throw;
            }
            Open(draft);
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>Opens the draft again to carry on.</summary>
    public Task ContinueAsync(Guid key, CancellationToken cancel) => ChangeAsync(key, draft =>
    {
        if (draft.State != DraftState.Starting) Open(draft);
        return Task.CompletedTask;
    }, cancel);

    /// <summary>Makes the draft the next version. Agreeing to replace covers a main file that changed meanwhile.</summary>
    public Task FinishAsync(Guid key, bool mayReplace, CancellationToken cancel) => ChangeAsync(key, draft =>
    {
        if (IsInUse(paths.FromRelative(draft.RelativePath))) throw new FileInUseException("The draft is still open. Close it in Excel first.");
        Save(draft with { State = DraftState.Finishing, MayReplace = draft.MayReplace || mayReplace, Message = null });
        _retries.Remove(key);
        return Task.CompletedTask;
    }, cancel);

    /// <summary>The draft's file stays in the _Drafts folder, because the app never deletes anything.</summary>
    public Task DiscardAsync(Guid key, CancellationToken cancel) => ChangeAsync(key, draft => EndAsync(draft, cancel), cancel);

    public async Task RunAsync(CancellationToken cancel)
    {
        // After a restart, a saved draft is offered again (V10).
        foreach (var draft in Drafts.Where(d => d.State == DraftState.Open)) Save(draft with { State = DraftState.Offered });

        while (true)
        {
            foreach (var unfinished in _replacements.All.Where(r => !r.IsDone))
                await TryAsync(unfinished.Key, () => ResumeAsync(unfinished, cancel), cancel);

            var openHere = probe.OpenHere();
            foreach (var key in Drafts.Select(d => d.Key))
            {
                await _busy.WaitAsync(cancel);
                try
                {
                    if (_drafts.Find(key.ToString()) is { IsActive: true } draft) await TryAsync(key, () => StepAsync(draft, openHere, cancel), cancel);
                }
                finally
                {
                    _busy.Release();
                }
            }
            await Task.Delay(options.Poll, time, cancel);
        }
    }

    private async Task StepAsync(Draft draft, IReadOnlySet<string> openHere, CancellationToken cancel)
    {
        var path = draft.RelativePath.Length > 0 ? paths.FromRelative(draft.RelativePath) : "";
        switch (draft.State)
        {
            case DraftState.Starting:
                Save(await PrepareAsync(draft, cancel) with { State = DraftState.Offered });
                break;

            case DraftState.Offered when openHere.Contains(path):
                Save(draft with { State = DraftState.Open });
                break;

            case DraftState.Open:
                if (!_detectors.TryGetValue(draft.Key, out var detector))
                    _detectors[draft.Key] = detector = new CloseDetector(FileStamp.Read(path), options.Settle);
                if (!detector.Observe(FileStamp.Read(path), () => openHere.Contains(path) ? LockState.InUse : probe.CheckOwnerFile(path),
                    () => probe.CheckWorkbook(path), time.GetUtcNow())) break;
                _detectors.Remove(draft.Key);
                Save(draft with { State = DraftState.Finishing });
                break;

            case DraftState.Finishing:
                await transfer.WaitAsync(cancel);
                try { await FinishAsync(draft, path, cancel); }
                finally { transfer.Release(); }
                break;
        }
    }

    private async Task FinishAsync(Draft draft, string path, CancellationToken cancel)
    {
        var hash = await FileCopier.HashAsync(path, cancel);
        if (await SameContent.IsSameAsync(path, hash, paths.FromRelative(draft.BasePath), draft.BaseSha256, cancel))
        {
            logs.Note($"{draft.Main}: the draft from version {draft.BasedOn} was closed without a change");
            await EndAsync(draft, cancel);
            return;
        }

        var main = paths.FromRelative(draft.Main);
        var stored = await SaveCurrentAsync(main, cancel);
        var latest = await registry.FindAsync(draft.Main, cancel) ?? throw new IOException("Laravel does not know this file.");
        if (latest.LatestNumber > draft.LatestWhenStarted && !draft.MayReplace)
        {
            Save(draft with
            {
                State = DraftState.NeedsAnswer,
                Message = $"The file has moved on to version {latest.LatestNumber} since this draft was started from version {draft.BasedOn}.",
            });
            return;
        }

        var reserved = await registry.ReserveVersionAsync(draft.FileId, latest.LatestNumber, hash, draft.DraftId, true, cancel);
        await ReplaceAsync(new Replacement(draft.Key, draft.Main, draft.RelativePath, hash, reserved, stored), cancel);
        Save(draft with { State = DraftState.Finished, Message = null });
        logs.Note($"{draft.Main}: stored version {reserved.Number}, based on {draft.BasedOn}");
        Stored?.Invoke(new StoredVersion(reserved.Id, Path.GetFileName(draft.Main), reserved.Number));
    }

    /// <summary>Stores any unversioned changes, and returns the stamp of the content that is now safe to replace (V7).</summary>
    private async Task<FileStamp?> SaveCurrentAsync(string main, CancellationToken cancel)
    {
        if (!File.Exists(main))
        {
            // With the share down, every file would look missing.
            if (!Directory.Exists(paths.Vault)) throw new IOException($"Cannot reach {paths.Vault}.");
            return null;
        }
        if (IsInUse(main)) throw new FileInUseException("The file is open in Excel. Close it first.");
        var result = await versioner.StoreAsync(main, cancel);
        if (result.Outcome == VersionOutcome.Held) throw new IOException("The server cannot be reached now. The latest edit is kept on this PC. Try again later.");
        return result.Outcome == VersionOutcome.NotFiled ? throw new IOException("Laravel does not know this file.") : result.Stamp;
    }

    /// <summary>History first, then the main file, then the record. Each step can be repeated.</summary>
    private async Task ReplaceAsync(Replacement plan, CancellationToken cancel)
    {
        _replacements.Save(plan);
        var source = paths.FromRelative(plan.Source);
        var history = paths.FromRelative(plan.Version.RelativePath);
        if (File.Exists(history))
        {
            if (await FileCopier.HashAsync(history, cancel) != plan.Sha256)
                throw new InvalidDataException($"A different file is already at {plan.Version.RelativePath}");
        }
        else if (await FileCopier.CopyCheckedAsync(writer, source, history, plan.Sha256, cancel) is null)
        {
            throw new IOException("The copy did not match. Trying again.");
        }

        var main = paths.FromRelative(plan.Main);
        var current = FileStamp.Read(main);
        FileStamp? placed = null;
        if (current is null || (current == plan.Stored && await HoldsStoredContentAsync(main, current.Value, cancel)))
        {
            placed = await FileCopier.CopyCheckedAsync(writer, history, main, plan.Sha256, cancel,
                publish: (partial, final) => writer.ReplaceMain(partial, final, current)) ?? throw new IOException("The copy did not match. Trying again.");
        }
        else if (current is not null && await FileCopier.HashAsync(main, cancel) == plan.Sha256)
        {
            placed = current; // Replaced just before a power cut.
        }
        else
        {
            // Edited after a power cut. The edit stays, and becomes the version after this one.
            logs.Note($"{plan.Main}: was edited meanwhile, so it was left as it is");
        }

        await registry.ConfirmAsync(plan.Version.Id, plan.Sha256, new FileInfo(history).Length, cancel);
        if (placed is { } stamp) journal.Add(main, plan.Version.Number, plan.Sha256, stamp);
        _replacements.Save(plan with { IsDone = true });
        Changed?.Invoke();
    }

    /// <summary>The last check before replacing a main file: its content must be a stored version.</summary>
    private async Task<bool> HoldsStoredContentAsync(string main, FileStamp stamp, CancellationToken cancel)
    {
        while (stamp.IsFreshAt(time.GetUtcNow().UtcDateTime) && time.GetUtcNow().UtcDateTime >= stamp.ModifiedUtc)
            await Task.Delay(TimeSpan.FromMilliseconds(200), time, cancel);
        return journal.Latest(main) is { } latest
            && await SameContent.IsSameAsync(main, await FileCopier.HashAsync(main, cancel), paths.HistoryFile(main, latest.Number), latest.Sha256, cancel)
            && FileStamp.Read(main) == stamp;
    }

    private async Task ResumeAsync(Replacement plan, CancellationToken cancel)
    {
        await transfer.WaitAsync(cancel);
        try
        {
            if (_replacements.Find(plan.Key.ToString()) is { IsDone: true }) return; // Finished while we waited.
            await ReplaceAsync(plan, cancel);
            logs.Note($"{plan.Main}: finished storing version {plan.Version.Number}");
            if (_drafts.Find(plan.Key.ToString()) is { IsActive: true } draft)
            {
                Save(draft with { State = DraftState.Finished, Message = null });
                Stored?.Invoke(new StoredVersion(plan.Version.Id, Path.GetFileName(plan.Main), plan.Version.Number));
            }
        }
        finally
        {
            transfer.Release();
        }
    }

    private async Task<Draft> PrepareAsync(Draft draft, CancellationToken cancel)
    {
        var info = await registry.StartDraftAsync(draft.FileId, draft.Key, draft.BasedOn, cancel);
        draft = draft with { DraftId = info.Id, RelativePath = info.RelativePath, LatestWhenStarted = info.LatestVersion };
        var path = paths.FromRelative(info.RelativePath);
        if (!File.Exists(path)
            && await FileCopier.CopyCheckedAsync(writer, paths.FromRelative(draft.BasePath), path, draft.BaseSha256, cancel) is null)
            throw new IOException("The copy did not match. Try again.");
        return draft;
    }

    private void Open(Draft draft)
    {
        var path = paths.FromRelative(draft.RelativePath);
        _detectors[draft.Key] = new CloseDetector(FileStamp.Read(path), options.Settle);
        Save(draft with { State = DraftState.Open, Message = null });
        opener.Open(path);
    }

    private async Task EndAsync(Draft draft, CancellationToken cancel)
    {
        if (draft.DraftId != 0) await registry.DiscardDraftAsync(draft.DraftId, cancel);
        _detectors.Remove(draft.Key);
        Save(draft with { State = DraftState.Discarded, Message = null });
    }

    private async Task ChangeAsync(Guid key, Func<Draft, Task> change, CancellationToken cancel)
    {
        await _busy.WaitAsync(cancel);
        try
        {
            if (_drafts.Find(key.ToString()) is not { IsActive: true } draft) return;
            if (_replacements.Find(key.ToString()) is { IsDone: false }) throw new IOException("This draft is being stored now.");
            await change(draft);
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>Runs one background step. Problems are shown on the draft and tried again later.</summary>
    private async Task TryAsync(Guid key, Func<Task> step, CancellationToken cancel)
    {
        if (_retries.TryGetValue(key, out var retry) && time.GetUtcNow() < retry.At) return;
        try
        {
            await step();
            _retries.Remove(key);
        }
        catch (Exception error) when (!cancel.IsCancellationRequested && (Retry.IsTemporary(error) || error is ApiException or InvalidDataException))
        {
            // Waiting for someone to close the file is normal, so keep checking often.
            var failures = error is FileInUseException ? 0 : retry.Failures + 1;
            _retries[key] = (time.GetUtcNow() + Retry.Wait(options.FirstRetry, Math.Max(failures - 1, 0)), failures);
            if (_drafts.Find(key.ToString()) is { IsActive: true } draft && draft.Message != error.Message) Save(draft with { Message = error.Message });
            else if (failures == 1) logs.Note($"Storing a version did not finish yet. {error.Message}");
        }
    }

    internal async Task<string> CheckedSourceAsync(VersionInfo version, CancellationToken cancel)
    {
        var path = paths.FromRelative(version.RelativePath);
        if (!File.Exists(path)) throw new InvalidDataException($"The stored copy of version {version.VersionNo} is missing.");
        if (await FileCopier.HashAsync(path, cancel) != version.Sha256)
            throw new InvalidDataException($"The stored copy of version {version.VersionNo} was changed outside Fincubed Vault, so it cannot be used.");
        return path;
    }

    private bool IsInUse(string path) => probe.OpenHere().Contains(path)
        || probe.CheckOwnerFile(path) == LockState.InUse || probe.CheckWorkbook(path) is LockState.InUse or LockState.Unknown;

    private void Save(Draft draft)
    {
        _drafts.Save(draft);
        Changed?.Invoke();
    }
}
