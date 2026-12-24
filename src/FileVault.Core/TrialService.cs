using System.Threading.Channels;

namespace FileVault.Core;

public sealed record TrialOptions
{
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan Discover { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan Measure { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(10);
}

public enum WatchState { Closed, Open, Storing, Retrying, Missing }

public sealed record WatchedFile(string Name, WatchState State, int Version);

/// <summary>Watches the vault folder, stores a version after each close, and records speeds.</summary>
public sealed class TrialService(
    VaultPaths paths, IWorkbookProbe probe, Func<GuardedWriter, IEnumerable<ISpeedProbe>> speedProbes,
    TrialOptions options, TimeProvider time) : IAsyncDisposable
{
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(10);

    private sealed class Tracked(string path, CloseDetector detector)
    {
        public string Path { get; } = path;
        public CloseDetector Detector { get; } = detector;
        public WatchState State;
        public DateTimeOffset RetryAt;
        public int Failures;
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _transfer = new(1, 1); // One transfer at a time (P8).
    private readonly Channel<Tracked> _closed = Channel.CreateUnbounded<Tracked>();
    private readonly Dictionary<string, Tracked> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private VersionJournal? _journal;
    private volatile bool _discoverNow = true;
    private Task _running = Task.CompletedTask;

    /// <summary>Raised on a background thread.</summary>
    public event Action? Changed;

    public string Status { get; private set; } = "Starting";
    public TrialLogs? Logs { get; private set; }

    public IReadOnlyList<WatchedFile> Files
    {
        get
        {
            lock (_gate)
                return _files.Values
                    .Select(f => new WatchedFile(paths.Relative(f.Path), f.State, _journal?.Latest(f.Path)?.Number ?? 0))
                    .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public void Start() => _running = Task.Run(() => RunAsync(_stop.Token));

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
    }

    private async Task RunAsync(CancellationToken cancel)
    {
        IDisposable? instance = null;
        try
        {
            var writer = new GuardedWriter(paths);
            while ((instance = TryBegin(writer)) is null) await Task.Delay(options.Poll, time, cancel);
            await Task.WhenAll(
                WatchAsync(cancel),
                StoreAsync(new Versioner(paths, writer, _journal!, time), cancel),
                MeasureAsync(speedProbes(writer).ToList(), cancel));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            SetStatus($"Stopped by an error. Restart the app. {error.Message}");
        }
        finally
        {
            instance?.Dispose();
        }
    }

    private IDisposable? TryBegin(GuardedWriter writer)
    {
        // Never create the vault folder: if it is missing, the drive or share is not connected.
        if (!Directory.Exists(paths.Root))
        {
            SetStatus($"Cannot reach {paths.Root}. Trying again.");
            return null;
        }
        IDisposable? instance = null;
        try
        {
            instance = writer.AcquireLock(paths.InstanceLock);
            _journal = new VersionJournal(paths, writer);
            Logs = new TrialLogs(paths, writer, time);
            Logs.Activity.Changed += () => Changed?.Invoke();
            Logs.Speeds.Changed += () => Changed?.Invoke();
            Logs.Note($"Trial started, watching {paths.Root}");
            if (_journal.DamagedLines > 0) Logs.Note($"Skipped {_journal.DamagedLines} damaged line(s) in the version record");
            return instance;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            instance?.Dispose();
            SetStatus($"Cannot start. The trial may already be running somewhere else. {error.Message}");
            return null;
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
                if (!Directory.Exists(paths.Root)) throw new IOException("Folder not found.");
                if (_discoverNow || time.GetUtcNow() >= nextDiscover)
                {
                    _discoverNow = false;
                    nextDiscover = time.GetUtcNow() + options.Discover;
                    Discover();
                }
                Poll();
                Logs!.Activity.Flush();
                Logs.Speeds.Flush();
                SetStatus($"Watching {paths.Root}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetStatus($"Cannot reach {paths.Root}. Trying again. {error.Message}");
            }
            await Task.Delay(options.Poll, time, cancel);
        }
    }

    /// <summary>File events only make discovery quicker. Polling finds everything without them.</summary>
    private FileSystemWatcher? CreateWatcher()
    {
        try
        {
            var watcher = new FileSystemWatcher(paths.Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName };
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

            var latest = _journal!.Latest(path);
            var stamp = FileStamp.Read(path);
            // Without a record, nothing is settled, so version 1 is taken once the file is free.
            var file = new Tracked(path, new CloseDetector(latest is null ? null : stamp, options.Settle));
            lock (_gate) _files.Add(path, file);
            Logs!.Note($"Watching {paths.Relative(path)}");
            if (latest is not null && stamp != latest.Stamp)
                Logs.Note($"{paths.Relative(path)} changed while the trial was not running. The next close will version it.");
        }
    }

    private void Poll()
    {
        List<Tracked> files;
        lock (_gate) files = _files.Values.Where(f => f.State != WatchState.Storing).ToList();

        foreach (var file in files)
        {
            if (file.State == WatchState.Retrying)
            {
                if (time.GetUtcNow() < file.RetryAt) continue;
                Queue(file);
                continue;
            }

            var stamp = FileStamp.Read(file.Path);
            var closed = file.Detector.Observe(stamp,
                () => probe.CheckOwnerFile(file.Path), () => probe.CheckWorkbook(file.Path), time.GetUtcNow());

            if (closed) Queue(file);
            else SetState(file, stamp is null ? WatchState.Missing : file.Detector.IsOpen ? WatchState.Open : WatchState.Closed);
        }
    }

    private void Queue(Tracked file)
    {
        SetState(file, WatchState.Storing);
        _closed.Writer.TryWrite(file);
    }

    private async Task StoreAsync(Versioner versioner, CancellationToken cancel)
    {
        await foreach (var file in _closed.Reader.ReadAllAsync(cancel))
        {
            var name = paths.Relative(file.Path);
            await _transfer.WaitAsync(cancel);
            try
            {
                var result = await versioner.StoreAsync(file.Path, cancel);
                file.Detector.Settle(result.Stamp);
                file.Failures = 0;
                if (result.Created)
                {
                    Logs!.Note($"{name}: stored version {result.Number}");
                    if (result.CopyTime > TimeSpan.Zero)
                        Logs.Speed(new SpeedSample("version-copy", result.Stamp.Size, result.CopyTime));
                }
                else
                {
                    Logs!.Note($"{name}: closed without a change, still version {result.Number}");
                }
                SetState(file, WatchState.Closed);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                var wait = options.FirstRetry * Math.Pow(2, Math.Min(file.Failures++, 10));
                if (wait > LongestRetry) wait = LongestRetry;
                file.RetryAt = time.GetUtcNow() + wait;
                Logs!.Note($"{name}: version not stored, trying again in {wait.TotalSeconds:0} seconds. {error.Message}");
                SetState(file, WatchState.Retrying);
            }
            finally
            {
                _transfer.Release();
            }
        }
    }

    private async Task MeasureAsync(List<ISpeedProbe> probes, CancellationToken cancel)
    {
        while (probes.Count > 0)
        {
            foreach (var speed in probes)
            {
                await _transfer.WaitAsync(cancel);
                try
                {
                    var samples = await speed.MeasureAsync(cancel);
                    if (samples.Count == 0) Logs!.Note($"{speed.Name} skipped, because Excel is in use");
                    foreach (var sample in samples) Logs!.Speed(sample);
                }
                catch (Exception error) when (!cancel.IsCancellationRequested)
                {
                    // A failed measurement must never stop versions being taken.
                    Logs!.Note($"{speed.Name} failed. {error.Message}");
                }
                finally
                {
                    _transfer.Release();
                }
            }
            await Task.Delay(options.Measure, time, cancel);
        }
    }

    private void SetState(Tracked file, WatchState state)
    {
        if (file.State == state) return;
        var before = file.State;
        file.State = state;
        var name = paths.Relative(file.Path);
        if (state == WatchState.Open) Logs!.Note($"{name}: open in Excel");
        if (state == WatchState.Missing) Logs!.Note($"{name}: not found, it may have been moved or deleted");
        if (before == WatchState.Missing) Logs!.Note($"{name}: found again");
        Changed?.Invoke();
    }

    private void SetStatus(string status)
    {
        if (Status == status) return;
        Status = status;
        Changed?.Invoke();
    }
}
