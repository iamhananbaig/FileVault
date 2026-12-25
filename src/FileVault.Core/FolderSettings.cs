namespace FileVault.Core;

/// <summary>The folders chosen on this PC. The first watched folder also receives files dropped on the app.</summary>
public sealed record FolderSettings(string Vault, IReadOnlyList<string> Watched)
{
    /// <summary>The folders used for development, or null on a PC that does not have them.</summary>
    public static FolderSettings? Test => Directory.Exists(VaultPaths.TestFolder)
        ? new(Path.Combine(VaultPaths.TestFolder, "Vault"), [Path.Combine(VaultPaths.TestFolder, "_TestPC", "Downloads"), Path.Combine(VaultPaths.TestFolder, "_TestPC", "Desktop")])
        : null;

    /// <summary>What the first screen offers. Nothing is used until the user saves it.</summary>
    public static FolderSettings Suggested => new("", new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
    }.Where(Directory.Exists).ToList());

    /// <summary>Reads the folders chosen on this PC, or null when none were chosen yet.</summary>
    public static VaultPaths? Load(string root)
    {
        var standard = new VaultPaths(root);
        var record = Record(standard, new GuardedWriter(standard));
        if (record.All.Count > 0) return new VaultPaths(root, record.All[0]);
        // Falling back to other folders without a word could hide every filed document.
        if (File.Exists(standard.FolderRecord)) throw new IOException($"The folder settings in {standard.FolderRecord} cannot be read.");
        return null;
    }

    /// <summary>Saves the first choice, made before anything else runs.</summary>
    public static void SaveFirst(string root, FolderSettings wanted)
    {
        var paths = new VaultPaths(root);
        var writer = new GuardedWriter(paths);
        var folders = wanted.Check(paths);
        writer.CreateOwnFolder();
        Record(paths, writer).Save(folders);
    }

    internal static RecordFile<FolderSettings> Record(VaultPaths paths, GuardedWriter writer) => new(paths.FolderRecord, writer, _ => "folders");

    /// <summary>Returns the same folders written in full, or throws InvalidDataException saying what is wrong.</summary>
    public FolderSettings Check(VaultPaths current)
    {
        var vault = Full(Vault, "the vault");
        var watched = Watched.Select(f => Full(f, "a watched folder")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (watched.Count == 0) throw new InvalidDataException("Choose at least one folder to watch.");
        string[] owned = [current.Recovery, current.Queue, current.Opened, current.Trial];
        if (owned.Any(own => Overlap(vault, own)))
            throw new InvalidDataException("The vault cannot be a folder that Fincubed Vault keeps its own records in.");
        foreach (var folder in watched)
        {
            if (Overlap(folder, vault)) throw new InvalidDataException($"{folder} and the vault are inside one another. Choose separate folders.");
            if (owned.Any(own => Overlap(folder, own)))
                throw new InvalidDataException($"{folder} holds Fincubed Vault's own files, so it cannot be watched.");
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
