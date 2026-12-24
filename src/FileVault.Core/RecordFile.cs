using System.Text.Json;

namespace FileVault.Core;

/// <summary>
/// Records kept as one line of JSON each. Lines are only ever added, and the last one for a key wins,
/// so a power cut can damage at most the newest line.
/// </summary>
public sealed class RecordFile<T> where T : class
{
    private readonly string _path;
    private readonly GuardedWriter _writer;
    private readonly Func<T, string> _key;
    private readonly Dictionary<string, T> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public RecordFile(string path, GuardedWriter writer, Func<T, string> key)
    {
        _path = path;
        _writer = writer;
        _key = key;
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<T>(line) is { } record && key(record) is { } id) _latest[id] = record;
            }
            catch (JsonException)
            {
                DamagedLines++;
            }
        }
    }

    public int DamagedLines { get; }

    public IReadOnlyList<T> All
    {
        get { lock (_gate) return _latest.Values.ToList(); }
    }

    public T? Find(string key)
    {
        lock (_gate) return _latest.GetValueOrDefault(key);
    }

    public void Save(T record)
    {
        lock (_gate)
        {
            // The leading line break keeps this record separate from one cut short earlier.
            _writer.Append(_path, "\n" + JsonSerializer.Serialize(record) + "\n");
            _latest[_key(record)] = record;
        }
    }
}
