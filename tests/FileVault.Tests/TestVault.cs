using System.Diagnostics;
using FileVault.Core;
using FileVault.Windows;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace FileVault.Tests;

/// <summary>A new folder under D:\samba\_Tests for each test. Nothing is deleted afterwards.</summary>
public sealed class TestVault
{
    public static readonly EngineOptions Fast = new()
    {
        Poll = TimeSpan.FromMilliseconds(100),
        Settle = TimeSpan.FromMilliseconds(600),
        Discover = TimeSpan.FromMilliseconds(500),
        FirstRetry = TimeSpan.FromMilliseconds(300),
        Look = TimeSpan.FromMilliseconds(200),
        Collect = TimeSpan.FromMilliseconds(200),
        CollectLate = TimeSpan.FromMilliseconds(200),
    };

    public TestVault() : this(new VaultPaths(Path.Combine(VaultPaths.TestFolder, "_Tests", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24])), new(), new())
    {
    }

    /// <summary>The same folder and server after the app was started again.</summary>
    public TestVault Again() => new(Paths, Registry, Probe);

    private TestVault(VaultPaths paths, FakeRegistry registry, TestProbe probe)
    {
        (Paths, Registry, Probe) = (paths, registry, probe);
        Directory.CreateDirectory(Paths.Vault);
        Directory.CreateDirectory(Paths.Downloads);
        Writer = new GuardedWriter(Paths);
        Journal = new VersionJournal(Paths, Writer, TimeProvider.System);
        Versioner = new Versioner(Paths, Writer, Journal, Registry, TimeProvider.System);
        Logs = new TrialLogs(Paths, Writer, TimeProvider.System);
    }

    public VaultPaths Paths { get; }
    public GuardedWriter Writer { get; }
    public VersionJournal Journal { get; }
    public FakeRegistry Registry { get; }
    public Versioner Versioner { get; }
    public TrialLogs Logs { get; }
    public TestProbe Probe { get; }
    public TestOpener Opener { get; } = new();

    /// <summary>Writes a file straight into the vault folder.</summary>
    public string Write(string name, string text)
    {
        var path = Path.Combine(Paths.Vault, name);
        File.WriteAllText(path, text);
        return path;
    }

    public string Download(string name, string text)
    {
        var path = Path.Combine(Paths.Downloads, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Makes a file in the vault count as filed, with version 1 stored.</summary>
    public string Register(string book)
    {
        var history = Paths.HistoryFile(book, 1);
        Directory.CreateDirectory(Path.GetDirectoryName(history)!);
        File.Copy(book, history);
        Registry.Add(Paths.Relative(book), FileCopier.HashAsync(book, default).Result);
        return book;
    }

    public string Filed(string name, string text) => Register(Write(name, text));

    public string[] History(string workbook)
    {
        var folder = Paths.HistoryFolder(workbook);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder).Where(f => !f.EndsWith(GuardedWriter.PartialSuffix)).Order().ToArray() : [];
    }

    public Running<VersionWatcher> Watch()
    {
        var watcher = new VersionWatcher(Paths, Writer, Probe, Versioner, Journal, Registry, Logs,
            new SemaphoreSlim(1, 1), Fast, () => false, TimeProvider.System);
        return new Running<VersionWatcher>(watcher, watcher.RunAsync);
    }

    public HistoryService NewHistory() => new(Paths, Writer, Registry, Journal, Versioner, Probe, Opener, Logs,
        new SemaphoreSlim(1, 1), Fast, TimeProvider.System);

    public Running<FilingQueue> RunQueue()
    {
        var queue = NewQueue();
        return new Running<FilingQueue>(queue, queue.RunAsync);
    }

    public FilingQueue NewQueue() =>
        new(Paths, Writer, Registry, Journal, Logs, new SemaphoreSlim(1, 1), Fast.FirstRetry, TimeProvider.System);

    public static async Task Until(Func<bool> condition, string what, int seconds = 20)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed.TotalSeconds > seconds) Assert.Fail($"Timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    /// <summary>Long enough for a wrong extra version to appear.</summary>
    public static Task Quiet() => Task.Delay(2000);
}

public sealed class Running<T> : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _task;

    public Running(T item, Func<CancellationToken, Task> run)
    {
        Item = item;
        _task = Task.Run(() => run(_stop.Token));
    }

    public T Item { get; }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try { await _task; }
        catch (OperationCanceledException) { }
    }
}

/// <summary>Real lock checks, plus a list of files to treat as open in Excel on this PC.</summary>
public sealed class TestProbe : IWorkbookProbe
{
    private readonly ExcelWorkbookProbe _real = new();
    public HashSet<string> Here { get; } = new(StringComparer.OrdinalIgnoreCase);

    public LockState CheckOwnerFile(string workbook) => _real.CheckOwnerFile(workbook);
    public LockState CheckWorkbook(string workbook) => _real.CheckWorkbook(workbook);

    public IReadOnlySet<string> OpenHere()
    {
        var open = new HashSet<string>(_real.OpenHere(), StringComparer.OrdinalIgnoreCase);
        lock (Here) open.UnionWith(Here);
        return open;
    }

    public void Open(string path) { lock (Here) Here.Add(path); }
    public void Close(string path) { lock (Here) Here.Remove(path); }
}

public sealed class TestOpener : IFileOpener
{
    public List<string> Opened { get; } = [];
    public List<string> Folders { get; } = [];
    public void Open(string path) => Opened.Add(path);
    public void ShowInFolder(string path) => Folders.Add(path);
}

/// <summary>The real clock, moved forward when a test needs tomorrow.</summary>
public sealed class ShiftedTime : TimeProvider
{
    public TimeSpan Shift { get; set; }
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
}

/// <summary>Follows the same numbering rules as Laravel, in memory.</summary>
public sealed class FakeRegistry : IVersionRegistry
{
    private sealed record Row(long FileId, string Path, ReservedVersion Version, string Key, int? RestoredFrom = null, int? BasedOn = null)
    {
        public string? Sha256 { get; set; }
    }

    private readonly List<Row> _rows = [];
    private readonly Dictionary<Guid, ReservedFile> _files = [];
    private readonly Dictionary<Guid, DraftInfo> _drafts = [];

    /// <summary>Called with the step's name before it is answered. Throw here to act as a broken server.</summary>
    public Action<string>? Before { get; set; }

    public Dictionary<string, bool> Missing { get; } = [];
    public List<long> Discarded { get; } = [];

    public void Add(string path, string sha256) => NewRow(_rows.Count + 1, path, 1, Guid.NewGuid().ToString()).Sha256 = sha256;

    public string? Confirmed(string path, int number)
    {
        lock (_rows) return _rows.FirstOrDefault(r => r.Path == path && r.Version.Number == number)?.Sha256;
    }

    public int Reservations
    {
        get { lock (_rows) return _rows.Count; }
    }

    public VersionInfo Version(string path, int number)
    {
        lock (_rows)
        {
            var row = _rows.Single(r => r.Path == path && r.Version.Number == number);
            return new VersionInfo(row.Version.Id, row.FileId, number, row.Version.RelativePath, row.Sha256!, 0, row.RestoredFrom, row.BasedOn, null, null, null);
        }
    }

    public Task<ReservedFile> ReserveFileAsync(FilingRequest request, CancellationToken cancel) => Answer("reserve", () =>
    {
        if (_files.TryGetValue(request.RequestKey, out var known)) return known;
        var row = NewRow(_rows.Count + 1, $"TAX/Reply/2026/{request.Subject}.{request.Extension}", 1, request.RequestKey.ToString());
        return _files[request.RequestKey] = new ReservedFile(row.Path, row.Version);
    });

    public Task<RemoteFile?> FindAsync(string relativePath, CancellationToken cancel) => Answer("find", () =>
        _rows.Where(r => r.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase) && r.Sha256 is not null)
            .MaxBy(r => r.Version.Number) is { } row ? new RemoteFile(row.FileId, row.Version.Number, row.Sha256!) : null);

    public Task<ReservedVersion> ReserveVersionAsync(long fileId, int after, string sha256, long? draftId, bool editedHere, CancellationToken cancel) =>
        Answer("version", () => Next(fileId, draftId is null ? $"{fileId} after {after}" : $"draft {draftId}",
            basedOn: _drafts.Values.FirstOrDefault(d => d.Id == draftId)?.BasedOn));

    public Task<ReservedVersion> ReserveRestoreAsync(long fileId, Guid key, int from, CancellationToken cancel) =>
        Answer("restore", () => Next(fileId, key.ToString(), restoredFrom: from));

    public Task ConfirmAsync(long versionId, string sha256, long size, CancellationToken cancel) =>
        Answer("confirm", () => _rows.Single(r => r.Version.Id == versionId).Sha256 = sha256);

    public Task<DraftInfo> StartDraftAsync(long fileId, Guid key, int basedOn, CancellationToken cancel) => Answer("draft", () =>
    {
        if (_drafts.TryGetValue(key, out var known)) return known;
        var rows = _rows.Where(r => r.FileId == fileId).ToList();
        var id = _drafts.Count + 1;
        return _drafts[key] = new DraftInfo(id, basedOn, rows.Where(r => r.Sha256 is not null).Max(r => r.Version.Number), $"_Drafts/draft-{id}{Path.GetExtension(rows[0].Path)}");
    });

    public Task DiscardDraftAsync(long draftId, CancellationToken cancel) => Answer("discard", () => { Discarded.Add(draftId); return true; });

    public Task ReportMissingAsync(string relativePath, bool missing, CancellationToken cancel) => Answer("missing", () => Missing[relativePath] = missing);

    public Task ReportOpenAsync(IReadOnlyCollection<string> relativePaths, CancellationToken cancel) => Answer("open", () => true);

    private ReservedVersion Next(long fileId, string key, int? restoredFrom = null, int? basedOn = null)
    {
        var rows = _rows.Where(r => r.FileId == fileId).ToList();
        return (rows.FirstOrDefault(r => r.Key == key) ?? NewRow(fileId, rows[0].Path, rows.Max(r => r.Version.Number) + 1, key, restoredFrom, basedOn)).Version;
    }

    private Row NewRow(long fileId, string path, int number, string key, int? restoredFrom = null, int? basedOn = null)
    {
        var folder = Path.GetDirectoryName(path)!.Replace('\\', '/');
        var history = $"{folder}/_History/{Path.GetFileName(path)}/v{number:D4}{Path.GetExtension(path)}".TrimStart('/');
        var row = new Row(fileId, path, new ReservedVersion(_rows.Count + 1, number, history), key, restoredFrom, basedOn);
        _rows.Add(row);
        return row;
    }

    private Task<T> Answer<T>(string step, Func<T> answer)
    {
        try
        {
            Before?.Invoke(step);
            lock (_rows) return Task.FromResult(answer());
        }
        catch (ApiException error)
        {
            return Task.FromException<T>(error);
        }
    }
}
