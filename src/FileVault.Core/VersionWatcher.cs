using System.Collections.Concurrent;
using System.Threading.Channels;

namespace FileVault.Core;

public enum WatchState { Closed, Open, OpenElsewhere, Storing, Retrying, Missing, NotFiled, Held }

public sealed record WatchedFile(string Name, WatchState State, int Version);

/// <summary>Remembers across a power cut that a file was open here (V3).</summary>
public sealed record OpenRecord(string File, bool IsOpen);

/// <summary>
/// Watches filed documents and stores a version after each changed close. The PC where the file was open
/// does it at once. Changes made elsewhere, perhaps on a PC without Fincubed Vault, are picked up later (V4).
/// </summary>
public sealed class VersionWatcher(
    VaultPaths paths, GuardedWriter writer, IWorkbookProbe probe, Versioner versioner, VersionJournal journal, IVersionRegistry registry,
    TrialLogs logs, SemaphoreSlim transfer, EngineOptions options, Func<bool> anotherPcCollects, TimeProvider time)
{
    private static readonly TimeSpan LongestHeldWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(4);

    private sealed class Tracked(string path, CloseDetector detector)
    {
        public string Path { get; } = path;
        public CloseDetector Detector { get; } = detector;
        public WatchState State;
        public bool OpenedHere;
        public DateTimeOffset NextLook;
        public DateTimeOffset? DueAt;
        public DateTimeOffset RetryAt;
        public DateTimeOffset? MissingSince;
        public bool MissingReported;
        public int Failures;
    }

    private readonly RecordFile<OpenRecord> _open = new(paths.OpenRecord, writer, r => r.File);
    private readonly Channel<Tracked> _closed = Channel.CreateUnbounded<Tracked>();
    private readonly Dictionary<string, Tracked> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _touched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _wake = new(0);
    private volatile bool _discoverNow = true;
    private Task _reporting = Task.CompletedTask;
    private string _reported = "";
    private DateTimeOffset _reportAgain;

    public event Action? Changed;

    /// <summary>An edit made on this PC became a version.</summary>
    public event Action<StoredVersion>? Stored;

    public string Status { get; private set; } = "Starting";

    public IReadOnlyList<WatchedFile> Files
    {
        get
        {
            var held = versioner.HeldFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
                return _files.Values
                    .Select(f => new WatchedFile(paths.Relative(f.Path), f.State == WatchState.Closed && held.Contains(paths.Relative(f.Path)) ? WatchState.Held : f.State, journal.Latest(f.Path)?.Number ?? 0))
                    .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    /// <summary>How many files have edits that wait on this PC for the server.</summary>
    public int HeldCount => versioner.HeldFiles.Count;

    /// <summary>Tries the held edits now, for example after signing in.</summary>
    public void WakeUp() => _wake.Release();

    public async Task RunAsync(CancellationToken cancel)
    {
        versioner.HeldSettled += Settled;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Task[] parts = [WatchAsync(stop.Token), StoreAsync(stop.Token), SendHeldAsync(stop.Token)];
        try
        {
            // None of these end by themselves, so one that broke must show at once, not only when the others stop.
            await await Task.WhenAny(parts);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(parts).ContinueWith(_ => { }, TaskScheduler.Default);
            versioner.HeldSettled -= Settled;
        }

        void Settled(HeldVersion held, ReservedVersion? version, string message)
        {
            logs.Note($"{held.File}: {message}");
            if (version is not null && held.EditedHere) Stored?.Invoke(new StoredVersion(version.Id, Path.GetFileName(held.File), version.Number));
            Changed?.Invoke();
        }
    }

    /// <summary>Sends the edits that were kept on this PC, as soon as the server answers again.</summary>
    private async Task SendHeldAsync(CancellationToken cancel)
    {
        var failures = 0;
        while (true)
        {
            var failed = false;
            foreach (var file in versioner.HeldFiles)
            {
                await transfer.WaitAsync(cancel);
                try { await versioner.SendHeldAsync(file, cancel); }
                catch (Exception error) when (Retry.IsTemporary(error) || error is ApiException) { failed = true; }
                finally { transfer.Release(); }
            }
            failures = failed ? failures + 1 : 0;
            var wait = failed ? Retry.Wait(options.FirstRetry, failures - 1) : options.Poll;
            await _wake.WaitAsync(wait < LongestHeldWait ? wait : LongestHeldWait, cancel);
        }
    }

    private async Task WatchAsync(CancellationToken cancel)
    {
        using var watcher = CreateWatcher();
        var nextDiscover = time.GetUtcNow();
        while (true)
        {
            try
            {
                // Checked first: with the share down, every file would look deleted.
                if (!Directory.Exists(paths.Vault)) throw new IOException("Folder not found.");
                foreach (var path in journal.Paths) Track(path);
                if (_discoverNow || time.GetUtcNow() >= nextDiscover)
                {
                    _discoverNow = false;
                    nextDiscover = time.GetUtcNow() + options.Discover;
                    foreach (var path in paths.FindDocuments()) Track(path);
                }
                var openHere = probe.OpenHere();
                Look(openHere, cancel);
                ReportOpen(openHere, cancel);
                logs.Activity.Flush();
                logs.Speeds.Flush();
                SetStatus($"Watching {paths.Vault}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetStatus($"Cannot reach {paths.Vault}. Trying again. {error.Message}");
            }
            await Task.Delay(options.Poll, time, cancel);
        }
    }

    /// <summary>File events only make things quicker. Regular looks find everything without them.</summary>
    private FileSystemWatcher? CreateWatcher()
    {
        try
        {
            var watcher = new FileSystemWatcher(paths.Vault)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += (_, e) => Touch(e.FullPath, true);
            watcher.Renamed += (_, e) => Touch(e.FullPath, true);
            watcher.Changed += (_, e) => Touch(e.FullPath, false);
            watcher.Deleted += (_, e) => Touch(e.FullPath, false);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            return null;
        }

        void Touch(string path, bool mayBeNew)
        {
            // Excel's ~$Book1.xlsx means Book1.xlsx was opened.
            var name = Path.GetFileName(path);
            if (name.StartsWith("~$", StringComparison.Ordinal)) path = Path.Combine(Path.GetDirectoryName(path)!, name[2..]);
            else if (mayBeNew) _discoverNow |= VaultPaths.IsDocument(path);
            _touched[path] = true;
        }
    }

    private void Track(string path)
    {
        lock (_gate) if (_files.ContainsKey(path)) return;

        // Settled at the last version, so a change made while Fincubed Vault was off is found now (V3).
        // Without a record on this PC, the file is checked against Laravel once it is free.
        var latest = journal.Latest(path);
        var changed = latest is null || FileStamp.Read(path) != latest.Stamp;
        var file = new Tracked(path, new CloseDetector(latest?.Stamp, options.Settle))
        {
            OpenedHere = changed && _open.Find(paths.Relative(path)) is { IsOpen: true },
        };
        if (latest is { IsCertain: false }) file.DueAt = time.GetUtcNow() + FileStamp.Fresh;
        if (file.OpenedHere) logs.Note($"{paths.Relative(path)}: was open here when Fincubed Vault stopped, checking it");
        lock (_gate) _files.Add(path, file);
        Changed?.Invoke();
    }

    private void Look(IReadOnlySet<string> openHere, CancellationToken cancel)
    {
        List<Tracked> files;
        lock (_gate) files = _files.Values.Where(f => f.State != WatchState.Storing).ToList();
        var now = time.GetUtcNow();

        foreach (var file in files)
        {
            // Someone who opens it here meanwhile must not lose that edit, so it is then followed as usual.
            if (file.State == WatchState.Retrying && !openHere.Contains(file.Path))
            {
                if (now >= file.RetryAt) Queue(file);
                continue;
            }

            // Most files are closed and unchanged, so the share is asked about them only now and then.
            var isOpenHere = openHere.Contains(file.Path);
            if (file.Detector.IsQuiet && file.DueAt is null && !isOpenHere && !_touched.TryRemove(file.Path, out _) && now < file.NextLook) continue;
            file.NextLook = now + options.Look;

            var stamp = FileStamp.Read(file.Path);
            var closed = file.Detector.Observe(stamp,
                () => isOpenHere ? LockState.InUse : probe.CheckOwnerFile(file.Path), () => probe.CheckWorkbook(file.Path), now);

            CheckMissing(file, stamp is null, now, cancel);
            if (isOpenHere && !file.OpenedHere)
            {
                file.OpenedHere = true;
                _open.Save(new OpenRecord(paths.Relative(file.Path), true));
            }
            if (file.Detector.IsOpen) file.DueAt = null;
            else if (closed && file.OpenedHere) file.DueAt = now;
            else if (closed) file.DueAt ??= now + (anotherPcCollects() ? options.CollectLate : options.Collect);

            if (file.DueAt <= now) Queue(file);
            else if (stamp is null) SetState(file, WatchState.Missing);
            else if (file.Detector.IsOpen) SetState(file, isOpenHere ? WatchState.Open : WatchState.OpenElsewhere);
            else if (file.State != WatchState.NotFiled) SetState(file, WatchState.Closed);
        }
    }

    /// <summary>Waits a little before reporting, because every save removes the file for a moment.</summary>
    private void CheckMissing(Tracked file, bool missing, DateTimeOffset now, CancellationToken cancel)
    {
        file.MissingSince = missing ? file.MissingSince ?? now : null;
        if (missing == file.MissingReported || (missing && now - file.MissingSince < options.Look) || journal.Latest(file.Path) is null) return;
        file.MissingReported = missing;
        _ = ReportAsync();

        async Task ReportAsync()
        {
            try { await registry.ReportMissingAsync(paths.Relative(file.Path), missing, cancel); }
            catch (Exception) when (!cancel.IsCancellationRequested) { file.MissingReported = !missing; } // Tried again at the next look.
            catch (OperationCanceledException) { }
        }
    }

    private void ReportOpen(IReadOnlySet<string> openHere, CancellationToken cancel)
    {
        if (!_reporting.IsCompleted) return;
        List<string> open;
        lock (_gate) open = openHere.Where(_files.ContainsKey).Select(paths.Relative).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var key = string.Join('|', open);
        var now = time.GetUtcNow();
        if (key == _reported && (open.Count == 0 || now < _reportAgain)) return;
        _reporting = ReportAsync();

        async Task ReportAsync()
        {
            try
            {
                await registry.ReportOpenAsync(open, cancel);
                (_reported, _reportAgain) = (key, now + ReportEvery);
            }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // Only used to show who has a file open, so it never stops anything else.
                await Task.Delay(options.FirstRetry, time, cancel).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            catch (OperationCanceledException) { }
        }
    }

    private void Queue(Tracked file)
    {
        file.DueAt = null;
        SetState(file, WatchState.Storing);
        _closed.Writer.TryWrite(file);
    }

    private async Task StoreAsync(CancellationToken cancel)
    {
        await foreach (var file in _closed.Reader.ReadAllAsync(cancel))
        {
            var name = paths.Relative(file.Path);
            await transfer.WaitAsync(cancel);
            try
            {
                var result = await versioner.StoreAsync(file.Path, cancel, file.OpenedHere);
                file.Detector.Settle(result.Stamp);
                file.Failures = 0;
                switch (result.Outcome)
                {
                    case VersionOutcome.Stored:
                        logs.Note($"{name}: stored version {result.Number}{(file.OpenedHere ? "" : ", changed outside this PC")}");
                        if (result.CopyTime > TimeSpan.Zero) logs.Speed(new SpeedSample("version-copy", result.Stamp.Size, result.CopyTime));
                        if (file.OpenedHere) Stored?.Invoke(new StoredVersion(result.VersionId, Path.GetFileName(file.Path), result.Number));
                        break;
                    case VersionOutcome.Unchanged when file.OpenedHere:
                        logs.Note($"{name}: closed without a change, still version {result.Number}");
                        break;
                    case VersionOutcome.Held:
                        logs.Note($"{name}: the server cannot be reached, so this edit is kept on this PC and stored later");
                        break;
                    case VersionOutcome.NotFiled:
                        logs.Note($"{name}: was put here without being filed, so it has no versions");
                        break;
                }
                if (file.OpenedHere)
                {
                    file.OpenedHere = false;
                    _open.Save(new OpenRecord(name, false));
                }
                if (result.Outcome is VersionOutcome.Stored or VersionOutcome.Held && result.Stamp.IsFreshAt(time.GetUtcNow().UtcDateTime))
                    file.DueAt = time.GetUtcNow() + FileStamp.Fresh; // Compare the content once more.
                SetState(file, result.Outcome == VersionOutcome.NotFiled ? WatchState.NotFiled : WatchState.Closed);
            }
            catch (Exception error) when (Retry.IsTemporary(error) || error is ApiException)
            {
                var wait = Retry.Wait(options.FirstRetry, file.Failures++);
                file.RetryAt = time.GetUtcNow() + wait;
                logs.Note($"{name}: version not stored, trying again in {wait.TotalSeconds:0} seconds. {error.Message}");
                SetState(file, WatchState.Retrying);
            }
            finally
            {
                transfer.Release();
            }
        }
    }

    private void SetState(Tracked file, WatchState state)
    {
        if (file.State == state) return;
        var before = file.State;
        file.State = state;
        var name = paths.Relative(file.Path);
        if (state == WatchState.Open) logs.Note($"{name}: open in Excel");
        if (state == WatchState.Missing) logs.Note($"{name}: not found, it may have been moved or deleted");
        if (before == WatchState.Missing) logs.Note($"{name}: found again");
        Changed?.Invoke();
    }

    private void SetStatus(string status)
    {
        if (Status == status) return;
        Status = status;
        Changed?.Invoke();
    }
}
