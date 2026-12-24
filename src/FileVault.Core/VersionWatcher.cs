using System.Threading.Channels;

namespace FileVault.Core;

public enum WatchState { Closed, Open, Storing, Retrying, Missing, NotFiled }

public sealed record WatchedFile(string Name, WatchState State, int Version);

/// <summary>Watches filed workbooks and stores a version after each changed close.</summary>
public sealed class VersionWatcher(
    VaultPaths paths, IWorkbookProbe probe, Versioner versioner, VersionJournal journal, TrialLogs logs,
    SemaphoreSlim transfer, EngineOptions options, TimeProvider time)
{
    private sealed class Tracked(string path, CloseDetector detector)
    {
        public string Path { get; } = path;
        public CloseDetector Detector { get; } = detector;
        public WatchState State;
        public DateTimeOffset RetryAt;
        public int Failures;
    }

    private readonly Channel<Tracked> _closed = Channel.CreateUnbounded<Tracked>();
    private readonly Dictionary<string, Tracked> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private volatile bool _discoverNow = true;
    private bool _firstScan = true;

    public event Action? Changed;

    public string Status { get; private set; } = "Starting";

    public IReadOnlyList<WatchedFile> Files
    {
        get
        {
            lock (_gate)
                return _files.Values
                    .Select(f => new WatchedFile(paths.Relative(f.Path), f.State, journal.Latest(f.Path)?.Number ?? 0))
                    .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public Task RunAsync(CancellationToken cancel) => Task.WhenAll(WatchAsync(cancel), StoreAsync(cancel));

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
                if (_discoverNow || time.GetUtcNow() >= nextDiscover)
                {
                    _discoverNow = false;
                    nextDiscover = time.GetUtcNow() + options.Discover;
                    Discover();
                }
                Poll();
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

    /// <summary>File events only make discovery quicker. Polling finds everything without them.</summary>
    private FileSystemWatcher? CreateWatcher()
    {
        try
        {
            var watcher = new FileSystemWatcher(paths.Vault) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName };
            watcher.Created += (_, e) => _discoverNow |= VaultPaths.IsWorkbook(e.FullPath);
            watcher.Renamed += (_, e) => _discoverNow |= VaultPaths.IsWorkbook(e.FullPath);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            return null;
        }
    }

    private void Discover()
    {
        foreach (var path in paths.FindWorkbooks())
        {
            lock (_gate) if (_files.ContainsKey(path)) continue;

            var latest = journal.Latest(path);
            var stamp = FileStamp.Read(path);
            // Without a record on this PC, the file is checked against Laravel once it is free. A file that turns
            // up later was filed while we were running, so any change since then needs a version.
            var file = new Tracked(path, new CloseDetector(latest is null ? null : _firstScan ? stamp : latest.Stamp, options.Settle));
            lock (_gate) _files.Add(path, file);
            if (_firstScan && latest is not null && stamp != latest.Stamp)
                logs.Note($"{paths.Relative(path)} changed while File Vault was not running. The next close will version it.");
            Changed?.Invoke();
        }
        _firstScan = false;
    }

    private void Poll()
    {
        List<Tracked> files;
        lock (_gate) files = _files.Values.Where(f => f.State != WatchState.Storing).ToList();

        foreach (var file in files)
        {
            if (file.State == WatchState.Retrying)
            {
                if (time.GetUtcNow() >= file.RetryAt) Queue(file);
                continue;
            }

            var stamp = FileStamp.Read(file.Path);
            var closed = file.Detector.Observe(stamp,
                () => probe.CheckOwnerFile(file.Path), () => probe.CheckWorkbook(file.Path), time.GetUtcNow());

            if (closed) Queue(file);
            else if (stamp is null) SetState(file, WatchState.Missing);
            else if (file.Detector.IsOpen) SetState(file, WatchState.Open);
            else if (file.State != WatchState.NotFiled) SetState(file, WatchState.Closed);
        }
    }

    private void Queue(Tracked file)
    {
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
                var result = await versioner.StoreAsync(file.Path, cancel);
                file.Detector.Settle(result.Stamp);
                file.Failures = 0;
                switch (result.Outcome)
                {
                    case VersionOutcome.Stored:
                        logs.Note($"{name}: stored version {result.Number}");
                        if (result.CopyTime > TimeSpan.Zero) logs.Speed(new SpeedSample("version-copy", result.Stamp.Size, result.CopyTime));
                        break;
                    case VersionOutcome.Unchanged:
                        logs.Note($"{name}: no change, still version {result.Number}");
                        break;
                    default:
                        logs.Note($"{name}: was put here without being filed, so it has no versions");
                        break;
                }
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
