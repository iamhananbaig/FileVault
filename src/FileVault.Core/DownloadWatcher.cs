namespace FileVault.Core;

public enum SeenState { Asked, Later, Filing, Ignored }

public sealed record SeenFile(string Path, FileStamp Stamp, SeenState State, DateTimeOffset At = default);

/// <summary>Notices finished files in the watched folders, asks about each one once (F1), and reminds once a day (F5).</summary>
public sealed class DownloadWatcher(VaultPaths paths, GuardedWriter writer, IWorkbookProbe probe, TimeSpan poll, TimeProvider time)
{
    // Entries about the watcher itself. A path can never contain "|".
    private const string Baseline = "|baseline|";
    private const string Reminded = "|reminded|";

    private readonly RecordFile<SeenFile> _seen = new(paths.SeenRecord, writer, f => f.Path);
    private readonly Dictionary<string, FileStamp> _previous = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A finished download that has not been asked about.</summary>
    public event Action<string>? Found;

    /// <summary>Raised at most once a day, when files put off before today are still unfiled.</summary>
    public event Action? ReminderDue;

    public event Action? Changed;

    /// <summary>Files still in place that were not filed or dismissed.</summary>
    public IReadOnlyList<string> Unfiled => Waiting().Select(f => f.Path).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    public void Mark(string path, SeenState state)
    {
        if (FileStamp.Read(path) is { } stamp) _seen.Save(new SeenFile(path, stamp, state, time.GetUtcNow()));
        Changed?.Invoke();
    }

    /// <summary>Asks about files dropped on the app. Returns a problem to show, or null.</summary>
    public string? Accept(IEnumerable<DroppedFile> files)
    {
        var problems = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var path = file.ExistingPath is { } existing && IsWatched(existing) && VaultPaths.IsDocument(existing)
                    ? existing : writer.SaveDropped(file.Name, file.WriteTo);
                Mark(path, SeenState.Asked);
                Found?.Invoke(path);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                problems.Add(error.Message);
            }
        }
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    public async Task RunAsync(CancellationToken cancel)
    {
        // Only the test folders are made here. Folders chosen in Settings must already exist.
        if (paths.IsStandard) foreach (var folder in paths.WatchFolders) writer.CreateDirectory(folder);
        // A folder that is watched again later starts afresh, as if it were new.
        foreach (var old in _seen.All.Where(f => f.Path.StartsWith(Baseline, StringComparison.Ordinal) && f.State == SeenState.Ignored
            && !paths.WatchFolders.Any(folder => IsBaselineOf(f.Path, folder))).ToList())
            _seen.Save(old with { State = SeenState.Later });
        // Asked, but the app closed before an answer: ask again.
        foreach (var file in _seen.All.Where(f => f.State == SeenState.Asked && File.Exists(f.Path) && IsWatched(f.Path))) Found?.Invoke(file.Path);

        while (true)
        {
            try
            {
                Check();
                Remind();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            await Task.Delay(poll, time, cancel);
        }
    }

    private void Remind()
    {
        var today = Day(time.GetUtcNow());
        if (_seen.Find(Reminded) is { } last && Day(last.At) >= today) return;
        if (!Waiting().Any(f => f.State == SeenState.Later && Day(f.At) < today)) return;
        _seen.Save(new SeenFile(Reminded, default, SeenState.Ignored, time.GetUtcNow()));
        ReminderDue?.Invoke();
    }

    private DateTime Day(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).Date;

    private IEnumerable<SeenFile> Waiting() => _seen.All.Where(f => f.State is SeenState.Later or SeenState.Asked && IsWatched(f.Path) && File.Exists(f.Path));

    /// <summary>The first look at a folder must not ask about everything already in it.</summary>
    private void SetBaselines()
    {
        foreach (var folder in paths.WatchFolders.Where(Directory.Exists))
        {
            if (_seen.All.Any(f => f.State == SeenState.Ignored && IsBaselineOf(f.Path, folder))) continue;
            foreach (var (path, stamp) in Candidates(folder))
                if (_seen.Find(path) is null) _seen.Save(new SeenFile(path, stamp, SeenState.Ignored, time.GetUtcNow()));
            _seen.Save(new SeenFile(Baseline + folder, default, SeenState.Ignored, time.GetUtcNow()));
        }
    }

    /// <summary>The key without a folder is from before folders could be chosen, and covers the test folders.</summary>
    private bool IsBaselineOf(string key, string folder) => key.Equals(Baseline + folder, StringComparison.OrdinalIgnoreCase)
        || (key == Baseline && (folder == paths.Downloads || folder == paths.Desktop));

    private void Check()
    {
        SetBaselines();
        var current = paths.WatchFolders.Where(Directory.Exists).SelectMany(Candidates).ToList();
        foreach (var (path, stamp) in current)
        {
            var known = _seen.Find(path);
            // Editing a file does not make it new. A different file saved under an old, moved name does.
            if (known is not null && (known.State != SeenState.Filing || known.Stamp == stamp)) continue;
            // Finished means unchanged since the last look, and no longer held by the browser or Excel.
            if (stamp.Size == 0 || !_previous.TryGetValue(path, out var before) || before != stamp) continue;
            if (probe.CheckWorkbook(path) != LockState.Free) continue;
            Mark(path, SeenState.Asked);
            Found?.Invoke(path);
        }
        _previous.Clear();
        foreach (var (path, stamp) in current) _previous[path] = stamp;
    }

    private bool IsWatched(string path) => Path.GetDirectoryName(path) is { } folder
        && paths.WatchFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<(string Path, FileStamp Stamp)> Candidates(string folder) =>
        from path in Directory.EnumerateFiles(folder)
        where VaultPaths.IsDocument(path)
        let stamp = FileStamp.Read(path)
        where stamp is not null
        select (path, stamp.Value);
}

/// <summary>Something dropped on the app. ExistingPath is set when it is a file on disk, not an attachment.</summary>
public sealed record DroppedFile(string Name, string? ExistingPath, Action<Stream> WriteTo);
