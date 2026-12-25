namespace FileVault.Core;

/// <summary>Knows where everything lives inside the vault folder.</summary>
public sealed class VaultPaths
{
    /// <summary>Only for development and tests. It stands in for the Samba share and for Downloads and Desktop.</summary>
    public const string TestFolder = @"D:\samba";

    /// <summary>Fincubed Vault's own folder: its records, waiting files, Recovery and opened copies. Private to this Windows user.</summary>
    public static string OwnFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileVault");

    public const string HistoryName = "_History";
    public const string TrialName = "_Trial";

    private static readonly string[] AppFolders = [HistoryName, TrialName, "_Tests", "_TestPC", "_Backup", "_Drafts", "_Submissions"];
    private static readonly string[] DocumentExtensions = [".xlsx", ".xlsm", ".xls", ".docx", ".pdf"];

    public VaultPaths(string root, FolderSettings? folders = null)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Vault = folders?.Vault ?? Path.Combine(Root, "Vault");
        WatchFolders = folders?.Watched ?? [Downloads, Desktop];
        IsStandard = folders is null;
    }

    /// <summary>True only in tests, where the vault and watched folders are inside the own folder.</summary>
    public bool IsStandard { get; }

    /// <summary>New files here are asked about.</summary>
    public IReadOnlyList<string> WatchFolders { get; }

    /// <summary>Where files dropped on the app are saved.</summary>
    public string DropFolder => WatchFolders[0];

    public string Root { get; }

    /// <summary>Filed documents. Paths from Laravel are relative to this folder.</summary>
    public string Vault { get; }
    public string Backups => Path.Combine(Vault, "_Backup", "Laravel");

    /// <summary>Copies ready to upload or print. Nothing here is a filed document.</summary>
    public string Submissions => Path.Combine(Vault, "_Submissions");

    public string Downloads => Path.Combine(Root, "Downloads");
    public string Desktop => Path.Combine(Root, "Desktop");
    public string Recovery => Path.Combine(Root, "Recovery");
    public string Queue => Path.Combine(Root, "Queue");
    public string QueueRecord => Path.Combine(Queue, "queue.jsonl");
    public string FolderRecord => Path.Combine(Queue, "folders.jsonl");
    public string SeenRecord => Path.Combine(Queue, "seen.jsonl");
    public string OpenRecord => Path.Combine(Queue, "open.jsonl");
    public string DraftRecord => Path.Combine(Queue, "drafts.jsonl");
    public string ReplacementRecord => Path.Combine(Queue, "replacements.jsonl");

    /// <summary>Edits closed while the server could not be reached. Each becomes a version later.</summary>
    public string HeldRecord => Path.Combine(Queue, "held.jsonl");
    public string HeldFile(HeldVersion held) => Path.Combine(Queue, "Held", held.Key + Path.GetExtension(held.File));

    /// <summary>Read-only copies of old versions that someone opened to look at.</summary>
    public string Opened => Path.Combine(Root, "Opened");
    public string SettingsRecord => Path.Combine(Queue, "settings.jsonl");

    public string Trial => Path.Combine(Root, "Records");

    /// <summary>In the vault, because that is the drive or share to measure.</summary>
    public string Probe => Path.Combine(Vault, TrialName, "Probe");
    public string Journal => Path.Combine(Trial, "versions.jsonl");
    public string ActivityLog => Path.Combine(Trial, "activity.log");
    public string SpeedLog => Path.Combine(Trial, "speeds.csv");
    public string InstanceLock => Path.Combine(Trial, "trial.lock");

    /// <summary>A path inside the vault, written the way Laravel stores it.</summary>
    public string Relative(string path) => Path.GetRelativePath(Vault, path).Replace('\\', '/');

    /// <summary>Turns a path from Laravel into a full path. The guard still checks it before any write.</summary>
    public string FromRelative(string relative) =>
        Path.GetFullPath(Path.Combine(Vault, relative.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>The extension stays in the folder name, so Book1.xls and Book1.xlsx keep separate histories.</summary>
    public string HistoryFolder(string workbook) =>
        Path.Combine(Path.GetDirectoryName(workbook)!, HistoryName, Path.GetFileName(workbook));

    public string HistoryFile(string workbook, int number) =>
        Path.Combine(HistoryFolder(workbook), $"v{number:D4}{Path.GetExtension(workbook)}");

    public static bool IsInside(string full, string folder) => full.StartsWith(
        Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool IsDocument(string path)
    {
        var name = Path.GetFileName(path);
        return !name.StartsWith("~$", StringComparison.Ordinal)
            && DocumentExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Finds documents, skipping the app's own folders and anything reached through a link.</summary>
    public IEnumerable<string> FindDocuments()
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        var pending = new Stack<string>([Vault]);
        while (pending.TryPop(out var folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
                if (IsDocument(file)) yield return file;
            foreach (var child in Directory.EnumerateDirectories(folder, "*", options))
                if (!AppFolders.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase)) pending.Push(child);
        }
    }
}
