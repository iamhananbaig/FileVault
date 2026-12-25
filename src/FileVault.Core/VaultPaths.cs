namespace FileVault.Core;

/// <summary>Knows where everything lives inside the vault folder.</summary>
public sealed class VaultPaths
{
    /// <summary>The only place the test folder is defined. It stands in for the Samba share.</summary>
    public const string TestFolder = @"D:\samba";

    public const string HistoryName = "_History";
    public const string TrialName = "_Trial";

    private static readonly string[] AppFolders = [HistoryName, TrialName, "_Tests", "_TestPC", "_Backup", "_Drafts", "_Submissions"];
    private static readonly string[] DocumentExtensions = [".xlsx", ".xlsm", ".xls", ".docx", ".pdf"];

    public VaultPaths(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string Root { get; }

    /// <summary>Filed documents. Paths from Laravel are relative to this folder.</summary>
    public string Vault => Path.Combine(Root, "Vault");
    public string Backups => Path.Combine(Vault, "_Backup", "Laravel");

    /// <summary>Copies ready to upload or print. Nothing here is a filed document.</summary>
    public string Submissions => Path.Combine(Vault, "_Submissions");

    /// <summary>Stands in for this PC's own folders, so the real Downloads and Desktop are not touched yet.</summary>
    public string TestPc => Path.Combine(Root, "_TestPC");
    public string Downloads => Path.Combine(TestPc, "Downloads");
    public string Desktop => Path.Combine(TestPc, "Desktop");
    public string Recovery => Path.Combine(TestPc, "Recovery");
    public string Queue => Path.Combine(TestPc, "Queue");
    public string QueueRecord => Path.Combine(Queue, "queue.jsonl");
    public string SeenRecord => Path.Combine(Queue, "seen.jsonl");
    public string OpenRecord => Path.Combine(Queue, "open.jsonl");
    public string DraftRecord => Path.Combine(Queue, "drafts.jsonl");
    public string ReplacementRecord => Path.Combine(Queue, "replacements.jsonl");

    /// <summary>Read-only copies of old versions that someone opened to look at.</summary>
    public string Opened => Path.Combine(TestPc, "Opened");
    public string SettingsRecord => Path.Combine(Queue, "settings.jsonl");

    public string Trial => Path.Combine(Root, TrialName);
    public string Probe => Path.Combine(Trial, "Probe");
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
