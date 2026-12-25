using System.Text;

namespace FileVault.Core;

/// <summary>
/// The only class allowed to write. It refuses any path outside its own folder, the vault and the watched folders, can only overwrite the
/// app's own working files, and has no way to delete anything. It touches user files in two cases only: it
/// moves a filed original to Recovery (F7), and replaces a main file whose content is already stored as a
/// version (V6, V9).
/// </summary>
public sealed class GuardedWriter(VaultPaths paths)
{
    public const string PartialSuffix = ".partial";

    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Tests replace this, because the test drive (exFAT) cannot hold links. It is -1 for a missing path.</summary>
    internal Func<string, FileAttributes> ReadAttributes { get; set; } = path => new FileInfo(path).Attributes;

    /// <summary>Returns the full path, or throws if it is outside the allowed folders or passes through a link.</summary>
    public string Resolve(string path)
    {
        var full = Path.GetFullPath(path, paths.Root);
        var allowed = paths.WatchFolders.Append(paths.Vault).Append(paths.Root).FirstOrDefault(folder => IsInside(full, folder) || full.Equals(folder, Comparison))
            ?? throw new UnauthorizedAccessException($"Refused to write outside the Fincubed Vault folders: {full}");
        if (full.Equals(paths.Root, Comparison)) throw new UnauthorizedAccessException($"Refused to write to {full} itself.");

        for (var part = full; part is not null && IsInside(part, allowed); part = Path.GetDirectoryName(part))
        {
            var attributes = ReadAttributes(part);
            if ((int)attributes != -1 && attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException($"Refused to write through a link: {part}");
        }
        return full;
    }

    /// <summary>Makes Fincubed Vault's own folder at the first start.</summary>
    public void CreateOwnFolder() => Directory.CreateDirectory(paths.Root);

    /// <summary>Tests only. A vault chosen in Settings must already exist.</summary>
    public void CreateTestVault()
    {
        if (paths.IsStandard) Directory.CreateDirectory(Resolve(paths.Vault));
    }

    /// <summary>Never makes a vault that is gone, because an empty one would make every filed document look missing.</summary>
    public void CreateDirectory(string path)
    {
        var full = Resolve(path);
        if ((IsInside(full, paths.Vault) || full.Equals(paths.Vault, Comparison)) && !Directory.Exists(paths.Vault)) throw new DirectoryNotFoundException($"Cannot reach {paths.Vault}.");
        Directory.CreateDirectory(full);
    }

    /// <summary>Creates or overwrites one of the app's own files: an unfinished copy, or a speed test file.</summary>
    public FileStream CreateOwnFile(string path, FileOptions options = FileOptions.Asynchronous)
    {
        var full = Resolve(path);
        if (!IsPartial(full) && !IsInside(full, paths.Probe))
            throw new UnauthorizedAccessException($"Refused to overwrite a file the app does not own: {full}");
        CreateDirectory(Path.GetDirectoryName(full)!);
        return new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.Read, 1, options);
    }

    /// <summary>Gives a checked copy its final name. Fails if that name is already taken.</summary>
    public void Publish(string partial, string final)
    {
        partial = Resolve(partial);
        final = Resolve(final);
        if (!IsPartial(partial) || !partial.Equals(final + PartialSuffix, Comparison))
            throw new UnauthorizedAccessException($"Refused to rename a file the app does not own: {partial}");
        File.Move(partial, final, overwrite: false);
    }

    /// <summary>
    /// Replaces a main file with a checked copy. The caller passes the stamp of the content it has stored as
    /// a version, or null if the file is missing. Anything newer is never overwritten, and Windows refuses
    /// the move while Excel has the file open.
    /// </summary>
    public void ReplaceMain(string partial, string main, FileStamp? stored)
    {
        partial = Resolve(partial);
        main = Resolve(main);
        if (!IsPartial(partial) || !partial.Equals(main + PartialSuffix, Comparison) || !IsMain(main))
            throw new UnauthorizedAccessException($"Refused to replace a file that is not a main file: {main}");
        if (FileStamp.Read(main) != stored) throw new IOException("The file changed just now, so it was not replaced.");
        File.Move(partial, main, overwrite: stored is not null);
    }

    /// <summary>Marks a copy made for viewing as read-only.</summary>
    public void MakeReadOnly(string path)
    {
        var full = Resolve(path);
        if (!IsInside(full, paths.Opened)) throw new UnauthorizedAccessException($"Refused to change a file the app does not own: {full}");
        File.SetAttributes(full, File.GetAttributes(full) | FileAttributes.ReadOnly);
    }

    /// <summary>
    /// Saves something dropped on the app, such as an Outlook attachment, in the first watched folder (F6). The name comes
    /// from another program, so only its last part is used, and an existing file is never replaced.
    /// </summary>
    public string SaveDropped(string name, Action<Stream> write)
    {
        name = string.Concat(Path.GetFileName(name.Replace('/', '\\')).Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim('.', ' ');
        if (!VaultPaths.IsDocument(name)) throw new InvalidDataException($"{(name.Length > 0 ? name : "This item")} is not an Excel, Word or PDF file.");
        CreateDirectory(paths.DropFolder);
        var stem = Path.GetFileNameWithoutExtension(name);
        stem = stem[..Math.Min(stem.Length, 120)];
        for (var copy = 1; ; copy++)
        {
            var target = Resolve(Path.Combine(paths.DropFolder, $"{stem}{(copy > 1 ? $" ({copy})" : "")}{Path.GetExtension(name)}"));
            if (File.Exists(target)) continue;
            // The temporary name keeps a half-saved file from being taken for a finished download.
            // It is unique, because a browser may use the same ending for a download of its own.
            var partial = $"{target}.{Guid.NewGuid():N}{PartialSuffix}";
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(partial, target, overwrite: false);
            return target;
        }
    }

    /// <summary>Moves a filed original out of a watched folder, and returns its new path.</summary>
    public string MoveToRecovery(string original)
    {
        original = Resolve(original);
        if (!paths.WatchFolders.Any(folder => IsInside(original, folder)))
            throw new UnauthorizedAccessException($"Refused to move a file that is not in a watched folder: {original}");
        CreateDirectory(paths.Recovery);
        var name = Path.GetFileNameWithoutExtension(original);
        for (var copy = 1; ; copy++)
        {
            var target = Resolve(Path.Combine(paths.Recovery, $"{name}{(copy > 1 ? $" ({copy})" : "")}{Path.GetExtension(original)}"));
            if (File.Exists(target)) continue;
            File.Move(original, target, overwrite: false);
            return target;
        }
    }

    /// <summary>Adds to one of the app's own logs or records.</summary>
    public void Append(string path, string text)
    {
        var full = ResolveRecord(path);
        using var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Holds a lock file open so that only one copy of the app runs on this folder.</summary>
    public IDisposable AcquireLock(string path) =>
        new FileStream(ResolveRecord(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private string ResolveRecord(string path)
    {
        var full = Resolve(path);
        if (!IsInside(full, paths.Trial) && !IsInside(full, paths.Queue))
            throw new UnauthorizedAccessException($"Refused to write a record outside the app's own folders: {full}");
        CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private bool IsPartial(string full) => full.EndsWith(PartialSuffix, Comparison)
        && (IsInside(full, paths.Vault) || IsInside(full, paths.Queue) || IsInside(full, paths.Opened));

    /// <summary>A document in the vault that is not in one of the app's own folders, such as _History.</summary>
    private bool IsMain(string full) => IsInside(full, paths.Vault) && VaultPaths.IsDocument(full)
        && !Path.GetRelativePath(paths.Vault, full).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('_'));

    private static bool IsInside(string full, string folder) => VaultPaths.IsInside(full, folder);
}
