using System.Globalization;

namespace FileVault.Core;

/// <summary>Keeps recent entries for the screen and adds every entry to a file in _Trial.</summary>
public sealed class TrialLog(GuardedWriter writer, string path, string? header = null)
{
    private const int Shown = 200;
    private readonly Lock _gate = new();
    private readonly List<string> _recent = [];
    private readonly List<string> _unwritten = [];

    public event Action? Changed;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<string> Recent
    {
        get { lock (_gate) return _recent.AsEnumerable().Reverse().ToList(); }
    }

    public void Add(string line, string? display = null)
    {
        lock (_gate)
        {
            _recent.Add(display ?? line);
            if (_recent.Count > Shown) _recent.RemoveAt(0);
            _unwritten.Add(line);
        }
        Flush();
        Changed?.Invoke();
    }

    /// <summary>Lines wait in memory while the file cannot be written, such as when it is open in Excel.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (_unwritten.Count == 0) return;
            try
            {
                var start = header is not null && !File.Exists(path) ? header + Environment.NewLine : "";
                writer.AppendToTrial(path, start + string.Join(Environment.NewLine, _unwritten) + Environment.NewLine);
                _unwritten.Clear();
            }
            catch (IOException) { }
        }
    }
}

public sealed class TrialLogs(VaultPaths paths, GuardedWriter writer, TimeProvider time)
{
    public TrialLog Activity { get; } = new(writer, paths.ActivityLog);

    public TrialLog Speeds { get; } =
        new(writer, paths.SpeedLog, "time,operation,bytes,milliseconds,megabytes_per_second");

    public void Note(string message)
    {
        var now = time.GetLocalNow();
        Activity.Add($"{now:yyyy-MM-dd HH:mm:ss}  {message}", $"{now:HH:mm:ss}  {message}");
    }

    public void Speed(SpeedSample sample)
    {
        var now = time.GetLocalNow();
        var ms = sample.Elapsed.TotalMilliseconds;
        var rate = ms > 0 ? sample.Bytes / 1_000_000d / (ms / 1000) : 0;
        Speeds.Add(
            string.Create(CultureInfo.InvariantCulture,
                $"{now:yyyy-MM-dd HH:mm:ss},{sample.Operation},{sample.Bytes},{ms:0.0},{rate:0.00}"),
            string.Create(CultureInfo.InvariantCulture,
                $"{now:HH:mm}  {sample.Operation}: {ms:0} ms for {sample.Bytes / 1_000_000d:0.0} MB"));
    }
}
