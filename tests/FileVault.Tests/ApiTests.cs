using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FileVault.Core;
using FileVault.Windows;

namespace FileVault.Tests;

/// <summary>The real Laravel API with its own SQLite database under D:\samba\_Tests.</summary>
public sealed class ApiServer : IDisposable
{
    /// <summary>Made for each test run, so no key is kept in the code.</summary>
    public static readonly (string Public, string Secret) Keys = NewKeys();
    private static readonly string Api = FindApi();
    private readonly string _folder = Path.Combine(new TestVault().Paths.Root, "api");
    private readonly List<Process> _running = [];

    public ApiServer()
    {
        foreach (var part in new[] { "app/backups", "framework/cache", "framework/views", "logs", "tmp" })
            Directory.CreateDirectory(Path.Combine(_folder, part));
        File.WriteAllBytes(Path.Combine(_folder, "db.sqlite"), []);
        using var seed = Process.Start(Php(Path.Combine(AppContext.BaseDirectory, "seed-api.php"), Api, Keys.Public))!;
        var output = seed.StandardOutput.ReadToEnd();
        Assert.True(output.EndsWith("ready"), output + seed.StandardError.ReadToEnd());
        Ports = [FreePort(), FreePort()];
        Start();
    }

    /// <summary>Two servers on one database, because PHP's test server answers one request at a time.</summary>
    public int[] Ports { get; }

    public string Url(int server = 0) => $"http://127.0.0.1:{Ports[server]}";

    public void Start()
    {
        foreach (var port in Ports)
        {
            var info = Php("-S", $"127.0.0.1:{port}", "-t", Path.Combine(Api, "public"),
                Path.Combine(Api, "vendor/laravel/framework/src/Illuminate/Foundation/resources/server.php"));
            info.WorkingDirectory = Path.Combine(Api, "public");
            var process = Process.Start(info)!;
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _running.Add(process);
        }
        foreach (var port in Ports)
            Assert.True(SpinWait.SpinUntil(() =>
            {
                try { using var client = new TcpClient("127.0.0.1", port); return true; }
                catch (SocketException) { return false; }
            }, 10_000), "The API did not start.");
    }

    public void Stop()
    {
        foreach (var process in _running)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
        }
        _running.Clear();
    }

    public void Dispose() => Stop();

    private ProcessStartInfo Php(params string[] arguments)
    {
        var info = new ProcessStartInfo(FindPhp()) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        info.ArgumentList.Add("-d");
        info.ArgumentList.Add("variables_order=EGPCS");
        info.ArgumentList.Add("-d");
        info.ArgumentList.Add($"sys_temp_dir={Path.Combine(_folder, "tmp")}");
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        foreach (var (name, value) in new Dictionary<string, string>
        {
            ["APP_ENV"] = "local", ["APP_DEBUG"] = "true", ["APP_KEY"] = "base64:dGVzdGluZy1rZXktZm9yLXBocHVuaXQtb25seS0zMmI=",
            ["LARAVEL_STORAGE_PATH"] = _folder, ["JWT_SECRET"] = "test-secret-test-secret-test-secret-test-secret",
            ["JWT_ACCESS_TTL"] = "3", // Short, so every test also renews its token.
            ["DB_CONNECTION"] = "sqlite", ["DB_DATABASE"] = Path.Combine(_folder, "db.sqlite"),
            ["DB_BUSY_TIMEOUT"] = "10000", ["DB_TRANSACTION_MODE"] = "IMMEDIATE",
            ["CACHE_STORE"] = "array", ["SESSION_DRIVER"] = "array", ["LOG_CHANNEL"] = "single", ["BCRYPT_ROUNDS"] = "4",
            ["BACKUP_PUBLIC_KEY"] = Keys.Public,
        }) info.Environment[name] = value;
        return info;
    }

    private static (string, string) NewKeys()
    {
        var info = new ProcessStartInfo(FindPhp()) { RedirectStandardOutput = true, CreateNoWindow = true };
        info.ArgumentList.Add("-r");
        info.ArgumentList.Add("$k = sodium_crypto_box_keypair(); echo base64_encode(sodium_crypto_box_publickey($k)), ' ', base64_encode(sodium_crypto_box_secretkey($k));");
        using var php = Process.Start(info)!;
        var keys = php.StandardOutput.ReadToEnd().Split(' ');
        return (keys[0], keys[1]);
    }

    private static string FindPhp()
    {
        if (Environment.GetEnvironmentVariable("PHP_EXE") is { Length: > 0 } set) return set;
        var herd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "herd", "bin");
        return Directory.Exists(herd) ? Directory.GetDirectories(herd, "php8*").Select(d => Path.Combine(d, "php.exe")).Where(File.Exists).Max() ?? "php" : "php";
    }

    private static string FindApi()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "api", "artisan"))) return Path.Combine(folder.FullName, "api");
        throw new DirectoryNotFoundException("The api folder was not found.");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

public sealed class MemoryTokenStore : ITokenStore
{
    private readonly Dictionary<string, string> _tokens = [];
    public string? Read(string server) => _tokens.GetValueOrDefault(server);
    public void Write(string server, string token) => _tokens[server] = token;
    public void Clear(string server) => _tokens.Remove(server);
}

/// <summary>Loses the reply to chosen requests after the server has handled them.</summary>
public sealed class LossyHandler() : DelegatingHandler(new HttpClientHandler())
{
    public string? LoseNext { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var response = await base.SendAsync(request, cancel);
        if (LoseNext is null || !request.RequestUri!.AbsolutePath.EndsWith(LoseNext)) return response;
        LoseNext = null;
        throw new HttpRequestException("The connection dropped.");
    }
}

[Trait("Needs", "Api")]
public sealed class ApiTests(ApiServer server) : IClassFixture<ApiServer>
{
    private readonly TestVault _vault = new();
    private readonly MemoryTokenStore _tokens = new();
    private readonly LossyHandler _network = new();

    private async Task<ApiClient> SignIn(int at = 0)
    {
        var client = new ApiClient(new HttpClient(), new MemoryTokenStore());
        await client.LoginAsync(server.Url(at), "admin@test.local", "password12", Guid.NewGuid(), default);
        return client;
    }

    private VaultEngine NewEngine()
    {
        var engine = new VaultEngine(_vault.Paths, new ExcelWorkbookProbe(), new ApiClient(new HttpClient(_network, false), _tokens),
            null, new TestOpener(), _ => [], TestVault.Fast, TimeProvider.System);
        engine.Start();
        return engine;
    }

    private static async Task<long> ReplyType(ApiClient api) => (await api.DepartmentsAsync(default)).Single(d => d.Code == "TAX").Types.Single(t => t.Code == "Reply").Id;

    private static string Fingerprint() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private static FilingRequest Request(long type, string subject) => new(Guid.NewGuid(), type, new DateOnly(2026, 12, 23), subject, "xlsx");

    [Fact]
    public async Task Files_a_download_and_versions_it()
    {
        await using var engine = NewEngine();
        var found = "";
        engine.Downloads.Found += path => found = path;
        await engine.LoginAsync(server.Url(), "admin@test.local", "password12");
        await Task.Delay(300);
        _vault.Download("Book1.xlsx", "100");
        await TestVault.Until(() => found.Length > 0, "the popup");
        engine.File(found, await ReplyType(engine.Api), new DateOnly(2026, 12, 23), "PRA Notice");
        await TestVault.Until(() => engine.Queue.Items[0].State == FilingState.Filed, "filed");

        var main = Path.Combine(_vault.Paths.Vault, @"TAX\Reply\2026\2026-12-23_TAX_Reply_PRA-Notice.xlsx");
        Assert.Equal("100", File.ReadAllText(main));
        Assert.True(File.Exists(Path.Combine(_vault.Paths.Recovery, "Book1.xlsx")));

        File.WriteAllText(main, "150!");
        await TestVault.Until(() => _vault.History(main).Length == 2, "version 2");
        await TestVault.Until(() => engine.Versions.Files is [{ State: WatchState.Closed, Version: 2 }], "version 2 confirmed");
        Assert.Equal(["100", "150!"], _vault.History(main).Select(File.ReadAllText));
        Assert.Null(engine.Fault);
    }

    [Fact]
    public async Task Two_pcs_never_get_the_same_name_or_number()
    {
        var pcs = new[] { await SignIn(0), await SignIn(1) };
        var type = await ReplyType(pcs[0]);
        var files = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => pcs[i % 2].ReserveFileAsync(Request(type, "Same name"), default)));
        Assert.Equal(20, files.Select(f => f.RelativePath).Distinct().Count());

        await pcs[0].ConfirmAsync(files[0].Version.Id, new string('a', 64), 1, default);
        var file = (await pcs[0].FindAsync(files[0].RelativePath, default))!;
        for (var round = 0; round < 8; round++)
        {
            var latest = file.LatestNumber;
            var both = await Task.WhenAll(pcs.Select(pc => pc.ReserveVersionAsync(file.Id, latest, Fingerprint(), null, true, default)));
            Assert.Equal([latest + 1, latest + 2], both.Select(v => v.Number).Order());
            foreach (var version in both) await pcs[0].ConfirmAsync(version.Id, Fingerprint(), 1, default);
            file = (await pcs[0].FindAsync(files[0].RelativePath, default))!;
        }
    }

    [Fact]
    public async Task A_lost_reply_does_not_make_a_second_file_or_version()
    {
        await using var engine = NewEngine();
        await engine.LoginAsync(server.Url(), "admin@test.local", "password12");
        _network.LoseNext = "/files";
        engine.File(_vault.Download("Book1.xlsx", "100"), await ReplyType(engine.Api), new DateOnly(2026, 12, 23), "Lost reply");
        await TestVault.Until(() => engine.Queue.Items[0].State == FilingState.Filed, "filed");
        var main = _vault.Paths.FromRelative(engine.Queue.Items[0].Reserved!.RelativePath);
        Assert.EndsWith("_Lost-reply.xlsx", main);

        _network.LoseNext = "/versions";
        File.WriteAllText(main, "150!");
        await TestVault.Until(() => engine.Versions.Files is [{ State: WatchState.Closed, Version: 2 }], "version 2");
        Assert.Equal(2, _vault.History(main).Length);
    }

    [Fact]
    public async Task Restores_drafts_and_changelogs_work_with_the_real_api()
    {
        await using var engine = NewEngine();
        await engine.LoginAsync(server.Url(), "admin@test.local", "password12");
        engine.File(_vault.Download("Book1.xlsx", "one"), await ReplyType(engine.Api), new DateOnly(2026, 12, 23), "History");
        await TestVault.Until(() => engine.Queue.Items[0].State == FilingState.Filed, "filed");
        var relative = engine.Queue.Items[0].Reserved!.RelativePath;
        var main = _vault.Paths.FromRelative(relative);
        File.WriteAllText(main, "two");
        await TestVault.Until(() => engine.Versions.Files is [{ State: WatchState.Closed, Version: 2 }], "version 2");

        var row = (await engine.Api.FilesAsync(new FileQuery("history"), default)).Single(f => f.RelativePath == relative);
        var versions = await engine.Api.VersionsAsync(row.Id, default);
        _network.LoseNext = "/restore";
        await Assert.ThrowsAsync<ApiException>(() => engine.History.RestoreAsync(relative, versions[1], default));
        Assert.Equal("two", File.ReadAllText(main));
        var restored = await engine.History.RestoreAsync(relative, versions[1], default);
        Assert.Equal("one", File.ReadAllText(main));

        await engine.History.StartDraftAsync(relative, versions[0], default);
        var draft = _vault.Paths.FromRelative(engine.History.Drafts[0].RelativePath);
        File.WriteAllText(draft, "two, edited");
        await TestVault.Until(() => engine.History.Drafts.Count == 0, "the draft to finish");
        Assert.Equal("two, edited", File.ReadAllText(main));

        versions = await engine.Api.VersionsAsync(row.Id, default);
        Assert.Equal((restored + 1, 2), (versions[0].VersionNo, versions[0].BasedOn!.Value));
        Assert.Equal((1, "Restored from 1", "Test Admin"), (versions[1].RestoredFrom!.Value, versions[1].Changelog, versions[1].UserName));
        await engine.Api.SetChangelogAsync(versions[0].Id, "Corrected input tax", default);
        Assert.Single(await engine.Api.FilesAsync(new FileQuery("corrected input"), default));
        await engine.Api.SetFavouriteAsync(row.Id, true, default);
        Assert.True(Assert.Single(await engine.Api.FilesAsync(new FileQuery(List: "favourites"), default)).IsFavourite);
        Assert.Contains(await engine.Api.FilesAsync(new FileQuery(List: "recent"), default), f => f.Id == row.Id);
        var day = new DateOnly(2026, 12, 23);
        Assert.Contains(await engine.Api.FilesAsync(new FileQuery(TypeId: await ReplyType(engine.Api), From: day, To: day), default), f => f.Id == row.Id);
        Assert.Empty(await engine.Api.FilesAsync(new FileQuery("history", From: day.AddDays(1)), default));
        Assert.Null(engine.Fault);
    }

    [Fact]
    public async Task Many_requests_together_renew_an_expired_token_once()
    {
        var api = await SignIn();
        for (var round = 0; round < 2; round++)
        {
            await Task.Delay(3500);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => api.DepartmentsAsync(default)));
        }
        Assert.NotNull(api.User);
    }

    [Fact]
    public async Task The_chosen_pc_stores_the_nightly_backup()
    {
        await using var engine = NewEngine();
        await engine.LoginAsync(server.Url(), "admin@test.local", "password12");
        await TestVault.Until(() => engine.Backup.Status is not null, "the backup check");
        Assert.True(engine.Backup.IsLate);
        Assert.False(Directory.Exists(_vault.Paths.Backups));

        await engine.Api.UpdateSettingsAsync(engine.Api.DeviceId, "22:00", default);
        engine.Backup.WakeUp();
        await TestVault.Until(() => !engine.Backup.IsLate, "the backup");
        var file = Assert.Single(Directory.GetFiles(_vault.Paths.Backups));
        Assert.EndsWith("_vault-db.sql.gz.enc", file);
        Assert.NotNull((await engine.Api.SettingsAsync(default)).LastBackupAt);
    }

    [Fact]
    public async Task Refuses_plain_http_to_another_computer()
    {
        var error = await Assert.ThrowsAsync<ApiException>(() =>
            new ApiClient(new HttpClient(), _tokens).LoginAsync("http://192.168.1.5", "a@b.c", "x", Guid.NewGuid(), default));
        Assert.Contains("https://", error.Message);
    }

    [Fact]
    public void Credential_manager_keeps_and_clears_a_token()
    {
        var store = new CredentialTokenStore("FileVault-Test");
        var name = Guid.NewGuid().ToString();
        try
        {
            Assert.Null(store.Read(name));
            store.Write(name, "first");
            store.Write(name, "second");
            Assert.Equal("second", store.Read(name));
        }
        finally
        {
            store.Clear(name);
        }
        Assert.Null(store.Read(name));
    }
}

/// <summary>Has its own server, because it stops it.</summary>
[Trait("Needs", "Api")]
public sealed class ApiOutageTests
{
    [Fact]
    public async Task Files_wait_through_an_outage_and_a_restart_then_finish()
    {
        using var server = new ApiServer();
        var vault = new TestVault();
        var tokens = new MemoryTokenStore();
        VaultEngine NewEngine()
        {
            var engine = new VaultEngine(vault.Paths, new ExcelWorkbookProbe(), new ApiClient(new HttpClient(), tokens), null, new TestOpener(), _ => [], TestVault.Fast, TimeProvider.System);
            engine.Start();
            return engine;
        }

        await using (var first = NewEngine())
        {
            await first.LoginAsync(server.Url(), "admin@test.local", "password12");
            var type = (await first.Api.DepartmentsAsync(default))[0].Types.Single(t => t.Code == "Reply").Id;
            server.Stop();
            foreach (var name in new[] { "A", "B" }) first.File(vault.Download(name + ".xlsx", name), type, new DateOnly(2026, 12, 23), name);
            await TestVault.Until(() => first.Queue.Items.All(i => i.Message is not null), "both to wait");
            Assert.Equal(2, first.Queue.Unfinished);
        }

        await using var second = NewEngine();
        await Assert.ThrowsAsync<ApiException>(second.ResumeAsync);
        server.Start();
        Assert.True(await second.ResumeAsync());
        await TestVault.Until(() => second.Queue.Items.All(i => i.State == FilingState.Filed), "both filed");
        Assert.Equal(["A", "B"], Directory.GetFiles(Path.Combine(vault.Paths.Vault, @"TAX\Reply\2026")).Order().Select(File.ReadAllText));
    }
}
