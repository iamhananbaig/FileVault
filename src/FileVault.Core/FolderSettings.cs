namespace FileVault.Core;

/// <summary>The folders chosen on this PC. The first watched folder also receives files dropped on the app.</summary>
public sealed record FolderSettings(string Vault, IReadOnlyList<string> Watched)
{
    /// <summary>Reads the choice made in Settings, or the test folders when none was made.</summary>
    public static VaultPaths Load(string root)
    {
        var standard = new VaultPaths(root);
        var record = Record(standard, new GuardedWriter(standard));
        if (record.All.Count > 0) return new VaultPaths(root, record.All[0]);
        // Falling back to other folders without a word could hide every filed document.
        if (File.Exists(standard.FolderRecord)) throw new IOException($"The folder settings in {standard.FolderRecord} cannot be read.");
        return standard;
    }

    internal static RecordFile<FolderSettings> Record(VaultPaths paths, GuardedWriter writer) => new(paths.FolderRecord, writer, _ => "folders");

    /// <summary>Returns the same folders written in full, or throws InvalidDataException saying what is wrong.</summary>
    public FolderSettings Check(VaultPaths current)
    {
        var vault = Full(Vault, "the vault");
        var watched = Watched.Select(f => Full(f, "a watched folder")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (watched.Count == 0) throw new InvalidDataException("Choose at least one folder to watch.");
        if (Overlap(vault, current.TestPc) || Overlap(vault, current.Trial) || VaultPaths.IsInside(current.Root, vault) || Same(current.Root, vault))
            throw new InvalidDataException("The vault cannot be a folder that File Vault keeps its own records in.");
        foreach (var folder in watched)
        {
            if (Overlap(folder, vault)) throw new InvalidDataException($"{folder} and the vault are inside one another. Choose separate folders.");
            if (new[] { current.Recovery, current.Queue, current.Opened, current.Trial }.Any(own => Overlap(folder, own)))
                throw new InvalidDataException($"{folder} holds File Vault's own files, so it cannot be watched.");
        }
        return new FolderSettings(vault, watched);
    }

    private static string Full(string path, string what)
    {
        path = path.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException($"Choose {what} with its full path, such as D:\\Vault or \\\\server\\share.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Directory.Exists(path) ? path : throw new InvalidDataException($"Cannot find {path}.");
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static bool Overlap(string a, string b) => Same(a, b) || VaultPaths.IsInside(a, b) || VaultPaths.IsInside(b, a);
}
