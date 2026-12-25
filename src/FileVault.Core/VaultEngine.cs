namespace FileVault.Core;

public sealed record EngineOptions
{
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(4);
    /// <summary>How often a closed, unchanged file is looked at, unless a file event comes first.</summary>
    public TimeSpan Look { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often the folders are listed to find new files.</summary>
    public TimeSpan Discover { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Wait before versioning a change made outside this PC, so the PC that made it can go first.</summary>
    public TimeSpan Collect { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The same wait when another PC was chosen for this work. It is only a fallback then (P8).</summary>
    public TimeSpan CollectLate { get; init; } = TimeSpan.FromHours(1);

    public TimeSpan Measure { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>What this PC remembers between runs. The refresh token is not here: see ITokenStore.</summary>
public sealed record AppSettings(Guid Device, string Server = "", string Email = "", long? DeviceId = null, string Theme = "System");

/// <summary>Everything that runs in the background.</summary>
public sealed class VaultEngine : IAsyncDisposable
{
    private readonly VaultPaths _paths;
    private readonly GuardedWriter _writer;
    private readonly IDisposable _instance;
    private readonly RecordFile<AppSettings> _settings;
    private readonly IReadOnlyList<ISpeedProbe> _speedProbes;
    private readonly EngineOptions _options;
    private readonly TimeProvider _time;
    private readonly VersionJournal _journal;
    private readonly SemaphoreSlim _transfer = new(1, 1); // One transfer at a time (P8).
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;

    /// <summary>Throws IOException when the folder cannot be reached, or Fincubed Vault is already running on it.</summary>
    public VaultEngine(VaultPaths paths, IWorkbookProbe probe, ApiClient api, IPowerGuard? power, IFileOpener opener,
        Func<GuardedWriter, IEnumerable<ISpeedProbe>> speedProbes, EngineOptions options, TimeProvider time)
    {
        // Never create the top folder: if it is missing, the drive or share is not connected.
        if (!Directory.Exists(paths.Root)) throw new IOException($"Cannot reach {paths.Root}.");
        (_paths, Api, _options, _time) = (paths, api, options, time);
        _writer = new GuardedWriter(paths);
        try { _instance = _writer.AcquireLock(paths.InstanceLock); }
        catch (IOException) { throw new IOException("Fincubed Vault is already running."); }
        // A vault chosen in Settings is never made here. While it cannot be reached, the app waits for it.
        _writer.CreateTestVault();

        Logs = new TrialLogs(paths, _writer, time);
        _settings = new RecordFile<AppSettings>(paths.SettingsRecord, _writer, _ => "settings");
        if (_settings.All.Count == 0) _settings.Save(new AppSettings(Guid.NewGuid()));
        var journal = _journal = new VersionJournal(paths, _writer, time);
        if (journal.DamagedLines > 0) Logs.Note($"Skipped {journal.DamagedLines} damaged line(s) in the version record");

        Queue = new FilingQueue(paths, _writer, api, journal, Logs, _transfer, options.FirstRetry, time);
        Downloads = new DownloadWatcher(paths, _writer, probe, options.Poll, time);
        Backup = new BackupRunner(paths, _writer, api, Logs, _transfer, power, time);
        var versioner = new Versioner(paths, _writer, journal, api, time);
        Versions = new VersionWatcher(paths, _writer, probe, versioner, journal, api, Logs, _transfer, options, () => Backup.ChosenElsewhere, time);
        History = new HistoryService(paths, _writer, api, journal, versioner, probe, opener, Logs, _transfer, options, time);
        Submissions = new SubmissionFolder(paths, _writer, Logs, _transfer);
        _speedProbes = speedProbes(_writer).ToList();

        api.Changed += () =>
        {
            Queue.WakeUp();
            Versions.WakeUp();
            Backup.WakeUp();
        };
    }

    public ApiClient Api { get; }
    public TrialLogs Logs { get; }
    public FilingQueue Queue { get; }
    public DownloadWatcher Downloads { get; }
    public VersionWatcher Versions { get; }
    public HistoryService History { get; }
    public BackupRunner Backup { get; }
    public SubmissionFolder Submissions { get; }
    public AppSettings Settings => _settings.All[0];

    /// <summary>Set when a background task stopped for good. Nothing is lost, but the app must be restarted.</summary>
    public string? Fault { get; private set; }

    public event Action? Faulted;

    public void Start()
    {
        Logs.Note("Fincubed Vault started");
        _running = Task.Run(async () =>
        {
            List<Task> tasks = [Queue.RunAsync(_stop.Token), Downloads.RunAsync(_stop.Token),
                Versions.RunAsync(_stop.Token), History.RunAsync(_stop.Token), Backup.RunAsync(_stop.Token)];
            if (_speedProbes.Count > 0) tasks.Add(MeasureAsync(_stop.Token));

            // None of these end by themselves, so the first to finish was either stopped or broke.
            var first = await Task.WhenAny(tasks);
            if (!_stop.IsCancellationRequested)
            {
                Logs.Note($"Stopped by an error: {first.Exception?.InnerException}");
                Fault = $"Fincubed Vault stopped working and must be restarted. {first.Exception?.InnerException?.Message}";
                Faulted?.Invoke();
                await _stop.CancelAsync();
            }
            try { await Task.WhenAll(tasks); }
            catch (Exception) { } // Reported above, or only the cancellation.
        });
    }

    public async Task LoginAsync(string server, string email, string password)
    {
        await Api.LoginAsync(server, email, password, Settings.Device, _stop.Token);
        _settings.Save(Settings with { Server = server.Trim(), Email = email.Trim(), DeviceId = Api.DeviceId });
    }

    public FolderSettings Folders => new(_paths.Vault, _paths.WatchFolders);

    /// <summary>
    /// Saves the folders for the next start. Returns a question instead when filed documents are not in the
    /// new vault, unless the user already agreed. Throws InvalidDataException when the folders cannot be used.
    /// </summary>
    public string? SaveFolders(FolderSettings wanted, bool agreed)
    {
        var folders = wanted.Check(_paths);
        if (!folders.Vault.Equals(_paths.Vault, StringComparison.OrdinalIgnoreCase))
        {
            if (Queue.Unfinished > 0 || History.Drafts.Count > 0)
                throw new InvalidDataException("Files are still being filed, or a draft is open. Finish those before changing the vault.");
            var there = new VaultPaths(_paths.Root, folders);
            var known = _journal.Paths.Select(_paths.Relative).ToList();
            var missing = known.Count(file => !System.IO.File.Exists(there.FromRelative(file)));
            if (missing > 0 && !agreed)
                return $"{missing} of {known.Count} filed document{(known.Count == 1 ? " is" : "s are")} not in {folders.Vault}, and would show as missing to everyone. Fincubed Vault does not move them. Use this folder anyway?";
        }
        FolderSettings.Record(_paths, _writer).Save(folders);
        Logs.Note($"Folders changed. Vault: {folders.Vault}. Watched: {string.Join(", ", folders.Watched)}");
        return null;
    }

    /// <summary>Replaces the database. Work that still waits on this PC belongs to the database as it is now, so it goes first.</summary>
    public Task<string> RestoreDatabaseAsync(string backup, string secretKey, string password)
    {
        if (Queue.Unfinished > 0 || Versions.HeldCount > 0 || History.Drafts.Count > 0)
            throw new InvalidDataException("Files or edits are still waiting on this PC, or a draft is open. Finish those before restoring.");
        return Backup.RestoreAsync(backup, secretKey, password, _stop.Token);
    }

    /// <summary>System, Light or Dark.</summary>
    public void SaveTheme(string theme) => _settings.Save(Settings with { Theme = theme });

    /// <summary>Returns false when a password is needed.</summary>
    public Task<bool> ResumeAsync() => Settings.Server.Length == 0 ? Task.FromResult(false)
        : Api.ResumeAsync(Settings.Server, Settings.Device, Settings.DeviceId, _stop.Token);

    /// <summary>Adds a file from the popup to the queue.</summary>
    public void File(string path, long documentTypeId, DateOnly date, string subject, CaseLink? link = null)
    {
        Queue.Add(path, documentTypeId, date, subject, link);
        Downloads.Mark(path, SeenState.Filing);
    }

    /// <summary>Puts a copy of a stored version in Downloads and asks where to file it, as a new document (T6).</summary>
    public async Task StartFromCopyAsync(VersionInfo version, string name)
    {
        var source = await History.CheckedSourceAsync(version, _stop.Token);
        var problem = await Task.Run(() => Downloads.Accept([new DroppedFile(name, null, target =>
        {
            using var stream = System.IO.File.OpenRead(source);
            stream.CopyTo(target);
        })]));
        if (problem is not null) throw new IOException(problem);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        _instance.Dispose();
    }

    private async Task MeasureAsync(CancellationToken cancel)
    {
        while (true)
        {
            foreach (var speed in _speedProbes)
            {
                await _transfer.WaitAsync(cancel);
                try
                {
                    var samples = await speed.MeasureAsync(cancel);
                    if (samples.Count == 0) Logs.Note($"{speed.Name} skipped, because Excel is in use");
                    foreach (var sample in samples) Logs.Speed(sample);
                }
                catch (Exception error) when (!cancel.IsCancellationRequested)
                {
                    // A failed measurement must never stop filing or versions.
                    Logs.Note($"{speed.Name} failed. {error.Message}");
                }
                finally
                {
                    _transfer.Release();
                }
            }
            await Task.Delay(_options.Measure, _time, cancel);
        }
    }
}
