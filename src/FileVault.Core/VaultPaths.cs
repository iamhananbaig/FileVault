namespace FileVault.Core;

/// <summary>Knows where everything lives inside the vault folder.</summary>
public sealed class VaultPaths
{
    /// <summary>The only place the test folder is defined. It stands in for the Samba share.</summary>
    public const string TestFolder = @"D:\samba";

    public const string HistoryName = "_History";
    public const string TrialName = "_Trial";

    private static readonly string[] AppFolders = [HistoryName, TrialName, "_Tests", "_Backup"];
    private static readonly string[] WorkbookExtensions = [".xlsx", ".xlsm", ".xls"];

    public VaultPaths(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string Root { get; }
    public string Trial => Path.Combine(Root, TrialName);
    public string Probe => Path.Combine(Trial, "Probe");
    public string Journal => Path.Combine(Trial, "versions.jsonl");
    public string ActivityLog => Path.Combine(Trial, "activity.log");
    public string SpeedLog => Path.Combine(Trial, "speeds.csv");
    public string InstanceLock => Path.Combine(Trial, "trial.lock");

    public string Relative(string path) => Path.GetRelativePath(Root, path);

    /// <summary>The extension stays in the folder name, so Book1.xls and Book1.xlsx keep separate histories.</summary>
    public string HistoryFolder(string workbook) =>
        Path.Combine(Path.GetDirectoryName(workbook)!, HistoryName, Path.GetFileName(workbook));

    public string HistoryFile(string workbook, int number) =>
        Path.Combine(HistoryFolder(workbook), $"v{number:D4}{Path.GetExtension(workbook)}");

    /// <summary>Highest version number already on disk, whether or not the journal knows about it.</summary>
    public int HighestOnDisk(string workbook)
    {
        var folder = HistoryFolder(workbook);
        if (!Directory.Exists(folder)) return 0;
        var highest = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "v*" + Path.GetExtension(workbook)))
            if (int.TryParse(Path.GetFileNameWithoutExtension(file).AsSpan(1), out var number))
                highest = Math.Max(highest, number);
        return highest;
    }

    public static bool IsWorkbook(string path)
    {
        var name = Path.GetFileName(path);
        return !name.StartsWith("~$", StringComparison.Ordinal)
            && WorkbookExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Finds workbooks, skipping the app's own folders and anything reached through a link.</summary>
    public IEnumerable<string> FindWorkbooks()
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        var pending = new Stack<string>([Root]);
        while (pending.TryPop(out var folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
                if (IsWorkbook(file)) yield return file;
            foreach (var child in Directory.EnumerateDirectories(folder, "*", options))
                if (!AppFolders.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase)) pending.Push(child);
        }
    }
}
