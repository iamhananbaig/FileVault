namespace FileVault.Core;

public enum SeenState { Asked, Later, Filing, Ignored }

public sealed record SeenFile(string Path, FileStamp Stamp, SeenState State);

/// <summary>Notices finished files in Downloads and Desktop, and asks about each one once (F1).</summary>
public sealed class DownloadWatcher(VaultPaths paths, GuardedWriter writer, IWorkbookProbe probe, TimeSpan poll, TimeProvider time)
{
    private const string Baseline = "|baseline|";
    private static readonly string[] Extensions = [".xlsx", ".xls", ".xlsm", ".docx", ".pdf"];

    private readonly RecordFile<SeenFile> _seen = new(paths.SeenRecord, writer, f => f.Path);
    private readonly Dictionary<string, FileStamp> _previous = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A finished download that has not been asked about.</summary>
    public event Action<string>? Found;

    public event Action? Changed;

    /// <summary>Files still in place that were not filed.</summary>
    public IReadOnlyList<string> Unfiled => _seen.All
        .Where(f => f.State is SeenState.Later or SeenState.Asked && File.Exists(f.Path))
        .Select(f => f.Path).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    public void Mark(string path, SeenState state)
    {
        if (FileStamp.Read(path) is { } stamp) _seen.Save(new SeenFile(path, stamp, state));
        Changed?.Invoke();
    }

    public async Task RunAsync(CancellationToken cancel)
    {
        writer.CreateDirectory(paths.Downloads);
        writer.CreateDirectory(paths.Desktop);
        if (_seen.Find(Baseline) is null)
        {
            // The first run must not ask about everything already there.
            foreach (var (path, stamp) in Candidates()) _seen.Save(new SeenFile(path, stamp, SeenState.Ignored));
            _seen.Save(new SeenFile(Baseline, default, SeenState.Ignored));
        }
        // Asked, but the app closed before an answer: ask again.
        foreach (var file in _seen.All.Where(f => f.State == SeenState.Asked && File.Exists(f.Path))) Found?.Invoke(file.Path);

        while (true)
        {
            try { Check(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            await Task.Delay(poll, time, cancel);
        }
    }

    private void Check()
    {
        var current = Candidates().ToList();
        foreach (var (path, stamp) in current)
        {
            var known = _seen.Find(path);
            // Editing a file does not make it new. A different file saved under an old, moved name does.
            if (known is not null && (known.State != SeenState.Filing || known.Stamp == stamp)) continue;
            // Finished means unchanged since the last look, and no longer held by the browser or Excel.
            if (stamp.Size == 0 || !_previous.TryGetValue(path, out var before) || before != stamp) continue;
            if (probe.CheckWorkbook(path) != LockState.Free) continue;
            _seen.Save(new SeenFile(path, stamp, SeenState.Asked));
            Found?.Invoke(path);
            Changed?.Invoke();
        }
        _previous.Clear();
        foreach (var (path, stamp) in current) _previous[path] = stamp;
    }

    private IEnumerable<(string Path, FileStamp Stamp)> Candidates() =>
        from folder in new[] { paths.Downloads, paths.Desktop }
        from path in Directory.EnumerateFiles(folder)
        let name = Path.GetFileName(path)
        where !name.StartsWith("~$", StringComparison.Ordinal)
            && Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
        let stamp = FileStamp.Read(path)
        where stamp is not null
        select (path, stamp.Value);
}
