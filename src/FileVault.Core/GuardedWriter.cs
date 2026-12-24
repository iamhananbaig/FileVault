using System.Text;

namespace FileVault.Core;

/// <summary>
/// The only class allowed to write. It refuses any path outside the vault folder, can only
/// overwrite the app's own working files, and has no way to delete anything.
/// </summary>
public sealed class GuardedWriter(VaultPaths paths)
{
    public const string PartialSuffix = ".partial";

    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Tests replace this, because the test drive (exFAT) cannot hold links. It is -1 for a missing path.</summary>
    internal Func<string, FileAttributes> ReadAttributes { get; set; } = path => new FileInfo(path).Attributes;

    /// <summary>Returns the full path, or throws if it is outside the vault or passes through a link.</summary>
    public string Resolve(string path)
    {
        var full = Path.GetFullPath(path, paths.Root);
        if (!IsInside(full, paths.Root))
            throw new UnauthorizedAccessException($"Refused to write outside {paths.Root}: {full}");

        for (var part = full; part is not null && IsInside(part, paths.Root); part = Path.GetDirectoryName(part))
        {
            var attributes = ReadAttributes(part);
            if ((int)attributes != -1 && attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException($"Refused to write through a link: {part}");
        }
        return full;
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(Resolve(path));

    /// <summary>Creates or overwrites one of the app's own files: an unfinished copy, or a speed test file.</summary>
    public FileStream CreateOwnFile(string path, FileOptions options = FileOptions.Asynchronous)
    {
        var full = Resolve(path);
        var partial = InHistory(full) && full.EndsWith(PartialSuffix, Comparison);
        if (!partial && !IsInside(full, paths.Probe))
            throw new UnauthorizedAccessException($"Refused to overwrite a file the app does not own: {full}");
        CreateDirectory(Path.GetDirectoryName(full)!);
        return new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.Read, 1, options);
    }

    /// <summary>Gives a checked copy its final name. Fails if that name is already taken.</summary>
    public void Publish(string partial, string final)
    {
        partial = Resolve(partial);
        final = Resolve(final);
        if (!InHistory(partial) || !InHistory(final) || !partial.EndsWith(PartialSuffix, Comparison))
            throw new UnauthorizedAccessException($"Refused to rename a file the app does not own: {partial}");
        File.Move(partial, final, overwrite: false);
    }

    public void AppendToTrial(string path, string text)
    {
        var full = ResolveTrial(path);
        using var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Holds a lock file open so that only one copy of the trial hands out version numbers.</summary>
    public IDisposable AcquireLock(string path) =>
        new FileStream(ResolveTrial(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private string ResolveTrial(string path)
    {
        var full = Resolve(path);
        if (!IsInside(full, paths.Trial))
            throw new UnauthorizedAccessException($"Refused to write a log outside {paths.Trial}: {full}");
        CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private bool InHistory(string full) =>
        paths.Relative(full).Split(Path.DirectorySeparatorChar).SkipLast(1)
            .Any(part => part.Equals(VaultPaths.HistoryName, Comparison));

    private static bool IsInside(string full, string folder) =>
        full.StartsWith(folder + Path.DirectorySeparatorChar, Comparison);
}
