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
    };

    public TestVault()
    {
        var folder = Path.Combine(VaultPaths.TestFolder, "_Tests", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24]);
        Paths = new VaultPaths(folder);
        Directory.CreateDirectory(Paths.Vault);
        Directory.CreateDirectory(Paths.Downloads);
        Writer = new GuardedWriter(Paths);
        Journal = new VersionJournal(Paths, Writer);
        Versioner = new Versioner(Paths, Writer, Journal, Registry, TimeProvider.System);
        Logs = new TrialLogs(Paths, Writer, TimeProvider.System);
    }

    public VaultPaths Paths { get; }
    public GuardedWriter Writer { get; }
    public VersionJournal Journal { get; }
    public FakeRegistry Registry { get; } = new();
    public Versioner Versioner { get; }
    public TrialLogs Logs { get; }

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
        var watcher = new VersionWatcher(Paths, new ExcelWorkbookProbe(), Versioner, Journal, Logs,
            new SemaphoreSlim(1, 1), Fast, TimeProvider.System);
        return new Running<VersionWatcher>(watcher, watcher.RunAsync);
    }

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

/// <summary>Follows the same numbering rules as Laravel, in memory.</summary>
public sealed class FakeRegistry : IVersionRegistry
{
    private sealed record Row(long FileId, string Path, ReservedVersion Version)
    {
        public string? Sha256 { get; set; }
    }

    private readonly List<Row> _rows = [];
    private readonly Dictionary<Guid, ReservedFile> _files = [];

    /// <summary>Called with the step's name before it is answered. Throw here to act as a broken server.</summary>
    public Action<string>? Before { get; set; }

    public void Add(string path, string sha256) => _rows.Add(NewRow(_rows.Count + 1, path, 1, sha256));

    public string? Confirmed(string path, int number)
    {
        lock (_rows) return _rows.FirstOrDefault(r => r.Path == path && r.Version.Number == number)?.Sha256;
    }

    public int Reservations
    {
        get { lock (_rows) return _rows.Count; }
    }

    public Task<ReservedFile> ReserveFileAsync(FilingRequest request, CancellationToken cancel) => Answer("reserve", () =>
    {
        if (_files.TryGetValue(request.RequestKey, out var known)) return known;
        var row = NewRow(_rows.Count + 1, $"TAX/Reply/2026/{request.Subject}.{request.Extension}", 1, null);
        _rows.Add(row);
        return _files[request.RequestKey] = new ReservedFile(row.Path, row.Version);
    });

    public Task<RemoteFile?> FindAsync(string relativePath, CancellationToken cancel) => Answer("find", () =>
        _rows.Where(r => r.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase) && r.Sha256 is not null)
            .MaxBy(r => r.Version.Number) is { } row ? new RemoteFile(row.FileId, row.Version.Number, row.Sha256!) : null);

    public Task<ReservedVersion> ReserveVersionAsync(long fileId, int after, CancellationToken cancel) => Answer("version", () =>
    {
        var rows = _rows.Where(r => r.FileId == fileId).ToList();
        if (rows.FirstOrDefault(r => r.Version.Number == after + 1) is { } same) return same.Version;
        var row = NewRow(fileId, rows[0].Path, rows.Max(r => r.Version.Number) + 1, null);
        _rows.Add(row);
        return row.Version;
    });

    public Task ConfirmAsync(long versionId, string sha256, long size, CancellationToken cancel) =>
        Answer("confirm", () => _rows.Single(r => r.Version.Id == versionId).Sha256 = sha256);

    private Row NewRow(long fileId, string path, int number, string? sha256)
    {
        var folder = Path.GetDirectoryName(path)!.Replace('\\', '/');
        var history = $"{folder}/_History/{Path.GetFileName(path)}/v{number:D4}{Path.GetExtension(path)}".TrimStart('/');
        return new Row(fileId, path, new ReservedVersion(_rows.Count + 1, number, history)) { Sha256 = sha256 };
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
