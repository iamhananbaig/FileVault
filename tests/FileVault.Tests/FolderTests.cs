using FileVault.Core;
using FileVault.Windows;
using Microsoft.Win32;

namespace FileVault.Tests;

public class FolderTests
{
    private readonly TestVault _vault = new();
    private string Root => _vault.Paths.Root;

    private string Folder(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private VaultEngine Engine() => new(FolderSettings.Load(Root) ?? _vault.Paths, _vault.Probe, new ApiClient(new HttpClient(), new MemoryTokenStore()),
        null, _vault.Opener, _ => [], TestVault.Fast, TimeProvider.System);

    [Fact]
    public async Task Chosen_folders_are_used_from_the_next_start()
    {
        var chosen = new FolderSettings(Folder("Share"), [Folder("Mine"), Folder("Table")]);
        await using (var engine = Engine()) Assert.Null(engine.SaveFolders(chosen with { Vault = chosen.Vault + @"\" }, agreed: false));
        var paths = FolderSettings.Load(Root)!;
        Assert.Equal(chosen.Vault, paths.Vault);
        Assert.Equal(chosen.Watched, paths.WatchFolders);

        var writer = new GuardedWriter(paths);
        Assert.Equal(Path.Combine(chosen.Watched[0], "a.pdf"), writer.SaveDropped("a.pdf", _ => { }));
        Assert.StartsWith(paths.Recovery, writer.MoveToRecovery(Path.Combine(chosen.Watched[0], "a.pdf")));
        Assert.Throws<UnauthorizedAccessException>(() => writer.MoveToRecovery(_vault.Download("b.pdf", "x"))); // No longer watched.
        Assert.Throws<UnauthorizedAccessException>(() => writer.Resolve(Path.GetFullPath(Path.Combine(Root, "..", "elsewhere.txt"))));
        Assert.Throws<UnauthorizedAccessException>(() => writer.CreateOwnFile(Path.Combine(chosen.Watched[1], "a.xlsx")));
        Assert.Throws<UnauthorizedAccessException>(() => writer.CreateOwnFile(Path.Combine(chosen.Watched[1], "a.xlsx.partial")));
    }

    [Fact]
    public void Refuses_folders_that_cannot_work()
    {
        var paths = _vault.Paths;
        var (share, mine) = (Folder("Share"), Folder("Mine"));
        void Refused(string vault, params string[] watched) => Assert.Throws<InvalidDataException>(() => new FolderSettings(vault, watched).Check(paths));
        Refused(share);
        Refused("Share", mine);
        Refused(share + "2", mine);
        Refused(share, Path.Combine(Root, "gone"));
        Refused(share, share);
        Refused(share, Folder(@"Share\In"));
        Refused(Folder(@"Mine\In"), mine);
        Refused(Root, mine);
        Refused(Path.GetDirectoryName(Root)!, mine);
        Refused(paths.Queue, mine);
        Refused(share, Folder("Recovery"));
        Refused(share, Root); // Contains Recovery and the queue.
        Assert.Single(new FolderSettings(share, [mine, mine.ToUpperInvariant() + @"\"]).Check(paths).Watched);
        new FolderSettings(paths.Vault, paths.WatchFolders.Select(f => { Directory.CreateDirectory(f); return f; }).ToList()).Check(paths);
    }

    [Fact]
    public async Task Asks_before_using_a_vault_without_the_filed_documents()
    {
        var book = _vault.Filed("Book1.xlsx", "one");
        await _vault.Versioner.StoreAsync(book, default);
        var other = new FolderSettings(Folder("Share"), [Folder("Mine")]);
        await using var engine = Engine();
        Assert.Contains("1 of 1 filed document is not in", engine.SaveFolders(other, agreed: false));
        Assert.Null(FolderSettings.Load(Root));
        File.Copy(book, Path.Combine(other.Vault, "Book1.xlsx"));
        Assert.Null(engine.SaveFolders(other, agreed: false));
    }

    [Fact]
    public async Task A_vault_that_is_gone_is_never_made_again()
    {
        var share = Folder("Share");
        await using (var engine = Engine()) engine.SaveFolders(new FolderSettings(share, [Folder("Mine")]), agreed: false);
        Directory.Move(share, share + "-unplugged");
        await using (var engine = Engine())
        {
            engine.Start();
            await TestVault.Until(() => engine.Versions.Status.Contains("Cannot reach"), "the warning");
            Assert.Null(engine.Fault);
        }
        Assert.Throws<DirectoryNotFoundException>(() => new GuardedWriter(FolderSettings.Load(Root)!).CreateOwnFile(Path.Combine(share, "a.xlsx.partial")));
        Assert.False(Directory.Exists(share));
    }

    [Fact]
    public async Task Files_already_in_a_new_folder_are_left_alone_and_new_ones_are_asked_about()
    {
        var (mine, share) = (Folder("Mine"), Folder("Share"));
        File.WriteAllText(Path.Combine(mine, "old.xlsx"), "old");
        await LookAsync([mine], "new.xlsx");
        await LookAsync([Folder("Table")], null);
        File.WriteAllText(Path.Combine(mine, "while away.xlsx"), "x"); // Came while the folder was not watched.
        await LookAsync([mine], "newer.xlsx");
        Assert.True(File.Exists(Path.Combine(mine, "old.xlsx")));

        async Task LookAsync(string[] watched, string? expected)
        {
            var paths = new VaultPaths(Root, new FolderSettings(share, watched));
            var watcher = new DownloadWatcher(paths, new GuardedWriter(paths), _vault.Probe, TestVault.Fast.Poll, TimeProvider.System);
            var found = new List<string?>();
            watcher.Found += path => found.Add(Path.GetFileName(path));
            await using var running = new Running<DownloadWatcher>(watcher, watcher.RunAsync);
            await Task.Delay(500);
            if (expected is not null)
            {
                File.WriteAllText(Path.Combine(watched[0], expected), "new");
                await TestVault.Until(() => found.Contains(expected), expected);
                watcher.Mark(Path.Combine(watched[0], expected), SeenState.Ignored);
            }
            Assert.Equal(expected is null ? [] : [expected], found);
        }
    }

    [Fact]
    public void A_new_pc_has_no_folders_until_the_first_choice_is_saved()
    {
        var own = Path.Combine(Root, "New PC");
        Assert.Null(FolderSettings.Load(own));
        Assert.Throws<InvalidDataException>(() => FolderSettings.SaveFirst(own, FolderSettings.Suggested)); // The vault must be chosen.
        Assert.False(Directory.Exists(own));
        FolderSettings.SaveFirst(own, new FolderSettings(Folder("Share"), [Folder("Mine")]));
        Assert.Equal(Path.Combine(Root, "Share"), FolderSettings.Load(own)!.Vault);
    }

    [Fact]
    public void The_own_folder_is_private_to_the_windows_user() =>
        Assert.Equal(Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "FileVault"), VaultPaths.OwnFolder);

    [Fact]
    public void Unreadable_folder_settings_stop_the_start()
    {
        Directory.CreateDirectory(_vault.Paths.Queue);
        File.WriteAllText(_vault.Paths.FolderRecord, "{broken");
        Assert.Throws<IOException>(() => FolderSettings.Load(Root));
    }

    /// <summary>Uses a temporary registry key of its own, never the real list of startup apps.</summary>
    [Fact]
    public void Starting_with_windows_can_be_switched_on_and_off()
    {
        var key = $@"Software\FileVaultTest-{Guid.NewGuid():N}";
        Registry.CurrentUser.CreateSubKey(key, true, RegistryOptions.Volatile).Dispose();
        try
        {
            var startup = new WindowsStartup(@"C:\Program Files\Fincubed Vault\FileVault.exe", key);
            Assert.False(startup.IsOn);
            startup.Set(true);
            Assert.True(startup.IsOn);
            using (var run = Registry.CurrentUser.OpenSubKey(key)!) Assert.Equal("\"C:\\Program Files\\Fincubed Vault\\FileVault.exe\" --tray", run.GetValue("Fincubed Vault"));
            startup.Set(false);
            Assert.False(startup.IsOn);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(key);
        }
    }
}
