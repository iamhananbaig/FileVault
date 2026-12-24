using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileVault.Core;

/// <summary>Keeps the refresh token between runs. Windows Credential Manager in real use.</summary>
public interface ITokenStore
{
    string? Read(string server);
    void Write(string server, string token);
    void Clear(string server);
}

/// <summary>Status 0 means the server could not be reached.</summary>
public sealed class ApiException(int status, string message, string? code = null) : Exception(message)
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
    public bool IsTemporary => Status is 0 or 401 or 403 or 408 or 409 or 429 or >= 500;
}

public sealed record UserInfo(long Id, string Name, string Email, string Role, bool MustChangePassword)
{
    public bool IsAdmin => Role == "admin";
}

public sealed record DocumentTypeInfo(long Id, long DepartmentId, string Code, string Name, bool IsActive);

public sealed record DepartmentInfo(long Id, string Code, string Name, bool IsActive, IReadOnlyList<DocumentTypeInfo> Types);

public sealed record DeviceInfo(long Id, string Name, bool IsActive);

public sealed record SettingsInfo(long? BackupDeviceId, string BackupTime, DateTimeOffset? LastBackupAt);

/// <summary>What to look for (S1, S2). List is "recent" or "favourites" for the user's own lists.</summary>
public sealed record FileQuery(string? Search = null, string? List = null, bool MissingOnly = false, long? DepartmentId = null,
    long? TypeId = null, DateOnly? From = null, DateOnly? To = null);

public sealed record FileInfoRow(long Id, string RelativePath, string Subject, string Status, int CurrentVersion, bool IsFavourite, IReadOnlyList<string> OpenBy);

public sealed record BackupInfo(long Id, string FileName, string Sha256, long Size, string Status);

/// <summary>Talks to Laravel. Renews the 15-minute access token by itself, using the refresh token.</summary>
public sealed class ApiClient(HttpClient http, ITokenStore tokens) : IVersionRegistry
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private Uri? _server;
    private Guid _device;
    private volatile string? _access;

    private sealed record TokenReply(string AccessToken, string RefreshToken, UserInfo? User, long? DeviceId);
    private sealed record ErrorReply(string? Message, string? Code);
    private sealed record FileReply(long Id, string RelativePath, int CurrentVersion);
    private sealed record VersionReply(long Id, int VersionNo, string RelativePath, string? Sha256);
    private sealed record ReserveReply(FileReply File, VersionReply Version);
    private sealed record FilePage(IReadOnlyList<FileInfoRow> Data);
    private sealed record Page(IReadOnlyList<FileReply> Data);

    /// <summary>Raised on any thread when someone signs in or out, or the session ends.</summary>
    public event Action? Changed;

    public UserInfo? User { get; private set; }
    public long? DeviceId { get; private set; }

    /// <summary>Only https is allowed, except on this PC while testing.</summary>
    public static Uri ParseServer(string address)
    {
        if (!Uri.TryCreate(address.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new ApiException(422, "Enter the server address, starting with https://");
        return uri;
    }

    public async Task LoginAsync(string server, string email, string password, Guid device, CancellationToken cancel)
    {
        var uri = ParseServer(server);
        var reply = await SendOnceAsync<TokenReply>(HttpMethod.Post, new Uri(uri, "api/v1/auth/login"), new
        {
            email, password, device_id = device, device_name = Environment.MachineName,
            app_version = typeof(ApiClient).Assembly.GetName().Version?.ToString(3),
        }, null, cancel);
        _server = uri;
        _device = device;
        Accept(reply!);
    }

    /// <summary>Signs in with the stored refresh token. Returns false when a password is needed.</summary>
    public async Task<bool> ResumeAsync(string server, Guid device, long? deviceId, CancellationToken cancel)
    {
        _server = ParseServer(server);
        _device = device;
        DeviceId = deviceId;
        if (tokens.Read(_server.Authority) is null) return false;
        try
        {
            User = await SendAsync<UserInfo>(HttpMethod.Get, "auth/me", null, cancel);
        }
        catch (ApiException error) when (error.Status == 401)
        {
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    public async Task LogoutAsync(CancellationToken cancel)
    {
        try { await SendAsync<object>(HttpMethod.Post, "auth/logout", null, cancel); }
        catch (ApiException) { } // Signing out here must work even when the server cannot be reached.
        EndSession();
    }

    public async Task ChangePasswordAsync(string current, string password, string confirmation, CancellationToken cancel) =>
        Accept((await SendAsync<TokenReply>(HttpMethod.Put, "auth/password",
            new { current_password = current, password, password_confirmation = confirmation }, cancel))!);

    public async Task<IReadOnlyList<DepartmentInfo>> DepartmentsAsync(CancellationToken cancel) =>
        (await SendAsync<List<DepartmentInfo>>(HttpMethod.Get, "departments", null, cancel))!;

    public Task AddDepartmentAsync(string code, string name, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, "departments", new { code, name }, cancel);

    public Task UpdateDepartmentAsync(long id, string name, bool isActive, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"departments/{id}", new { name, is_active = isActive }, cancel);

    public Task AddTypeAsync(long departmentId, string name, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, "document-types", new { department_id = departmentId, name }, cancel);

    public Task UpdateTypeAsync(long id, string name, bool isActive, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"document-types/{id}", new { name, is_active = isActive }, cancel);

    public async Task<IReadOnlyList<DeviceInfo>> DevicesAsync(CancellationToken cancel) =>
        (await SendAsync<List<DeviceInfo>>(HttpMethod.Get, "devices", null, cancel))!;

    public async Task<SettingsInfo> SettingsAsync(CancellationToken cancel) =>
        (await SendAsync<SettingsInfo>(HttpMethod.Get, "settings", null, cancel))!;

    public Task UpdateSettingsAsync(long? backupDeviceId, string backupTime, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, "settings",
            new Dictionary<string, object?> { ["backup_device_id"] = backupDeviceId, ["backup_time"] = backupTime }, cancel);

    public async Task<BackupInfo> CreateBackupAsync(DateOnly date, CancellationToken cancel) =>
        (await SendAsync<BackupInfo>(HttpMethod.Post, "backups", new { backup_date = date }, cancel))!;

    public Task ConfirmBackupAsync(long id, string sha256, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"backups/{id}/confirm", new { sha256 }, cancel);

    public async Task DownloadBackupAsync(long id, Stream target, CancellationToken cancel)
    {
        using var response = await SendRawAsync(HttpMethod.Get, $"backups/{id}/file", null, cancel);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var buffer = new byte[81920];
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            while (true)
            {
                stall.CancelAfter(TimeSpan.FromSeconds(60)); // No progress, rather than total time (P4).
                var read = await source.ReadAsync(buffer, stall.Token);
                if (read == 0) return;
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            }
        }
        catch (Exception error) when (error is HttpRequestException or HttpIOException || (error is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new ApiException(0, "The backup download stopped.");
        }
    }

    public async Task<ReservedFile> ReserveFileAsync(FilingRequest request, CancellationToken cancel)
    {
        var reply = (await SendAsync<ReserveReply>(HttpMethod.Post, "files", request, cancel))!;
        return new ReservedFile(reply.File.RelativePath, Reserved(reply.Version));
    }

    public async Task<RemoteFile?> FindAsync(string relativePath, CancellationToken cancel)
    {
        var page = await SendAsync<Page>(HttpMethod.Get, $"files?path={Uri.EscapeDataString(relativePath)}", null, cancel);
        if (page!.Data.FirstOrDefault() is not { } file) return null;
        var versions = await SendAsync<List<VersionReply>>(HttpMethod.Get, $"files/{file.Id}/versions", null, cancel);
        return versions!.FirstOrDefault() is { } latest ? new RemoteFile(file.Id, latest.VersionNo, latest.Sha256!) : null;
    }

    public async Task<ReservedVersion> ReserveVersionAsync(long fileId, int after, string sha256, long? draftId, CancellationToken cancel)
    {
        // Built from who is asking and for what, so a retry gets the same number even after a restart.
        var what = draftId is null ? $"after {after}" : $"draft {draftId}";
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes($"{_device}|{User?.Id}|{fileId}|{what}"));
        return Reserved((await SendAsync<VersionReply>(HttpMethod.Post, $"files/{fileId}/versions",
            new { request_key = new Guid(seed.AsSpan(0, 16)), sha256, draft_id = draftId }, cancel))!);
    }

    public async Task<ReservedVersion> ReserveRestoreAsync(long fileId, Guid key, int from, CancellationToken cancel) =>
        Reserved((await SendAsync<VersionReply>(HttpMethod.Post, $"files/{fileId}/restore", new { request_key = key, version_no = from }, cancel))!);

    public async Task<DraftInfo> StartDraftAsync(long fileId, Guid key, int basedOn, CancellationToken cancel) =>
        (await SendAsync<DraftInfo>(HttpMethod.Post, $"files/{fileId}/drafts", new { request_key = key, based_on = basedOn }, cancel))!;

    public Task DiscardDraftAsync(long draftId, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"drafts/{draftId}", new { status = "discarded" }, cancel);

    public Task ReportMissingAsync(string relativePath, bool missing, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, "files/presence", new { path = relativePath, missing }, cancel);

    public Task ReportOpenAsync(IReadOnlyCollection<string> relativePaths, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Put, "sessions", new { paths = relativePaths }, cancel);

    /// <summary>The newest 50 files that match, from Laravel rather than by listing the share (P7).</summary>
    public async Task<IReadOnlyList<FileInfoRow>> FilesAsync(FileQuery query, CancellationToken cancel)
    {
        var parts = new (string Name, string? Value)[]
        {
            ("search", query.Search), ("list", query.List), ("status", query.MissingOnly ? "missing" : null),
            ("department_id", query.DepartmentId?.ToString()), ("document_type_id", query.TypeId?.ToString()),
            ("from", query.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("to", query.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        };
        var text = string.Join('&', parts.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}"));
        return (await SendAsync<FilePage>(HttpMethod.Get, "files?" + text, null, cancel))!.Data;
    }

    public Task SetFavouriteAsync(long fileId, bool favourite, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Put, $"files/{fileId}/favourite", new { favourite }, cancel);

    public async Task<IReadOnlyList<VersionInfo>> VersionsAsync(long fileId, CancellationToken cancel) =>
        (await SendAsync<List<VersionInfo>>(HttpMethod.Get, $"files/{fileId}/versions", null, cancel))!;

    public Task SetChangelogAsync(long versionId, string changelog, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"versions/{versionId}", new { changelog }, cancel);

    public Task ConfirmAsync(long versionId, string sha256, long size, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"versions/{versionId}/confirm", new { sha256, size }, cancel);

    private static ReservedVersion Reserved(VersionReply version) => new(version.Id, version.VersionNo, version.RelativePath);

    private void Accept(TokenReply reply)
    {
        tokens.Write(_server!.Authority, reply.RefreshToken);
        _access = reply.AccessToken;
        if (reply.DeviceId is { } id) DeviceId = id;
        if (reply.User is null) return;
        User = reply.User;
        Changed?.Invoke();
    }

    private void EndSession()
    {
        _access = null;
        if (_server is not null) tokens.Clear(_server.Authority);
        if (User is null) return;
        User = null;
        Changed?.Invoke();
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancel) where T : class
    {
        using var response = await SendRawAsync(method, path, body, cancel);
        return await ReadAsync<T>(response, cancel);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, CancellationToken cancel)
    {
        if (_server is null) throw new ApiException(401, "Sign in first.");
        var uri = new Uri(_server, "api/v1/" + path);
        var used = _access ?? await RefreshAsync(null);
        var response = await SendRequestAsync(method, uri, body, used, cancel);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            response = await SendRequestAsync(method, uri, body, await RefreshAsync(used), cancel);
        }
        await ThrowIfFailedAsync(response, cancel);
        return response;
    }

    /// <summary>
    /// Only one refresh runs at a time, because using a refresh token twice ends the session. It takes no
    /// cancellation, since a reply that is thrown away would lose the new token.
    /// </summary>
    private async Task<string> RefreshAsync(string? used)
    {
        await _refreshing.WaitAsync();
        try
        {
            if (_access is { } current && current != used) return current;
            if (tokens.Read(_server!.Authority) is not { } refresh) throw new ApiException(401, "Sign in first.");
            try
            {
                Accept((await SendOnceAsync<TokenReply>(HttpMethod.Post, new Uri(_server, "api/v1/auth/refresh"),
                    new { refresh_token = refresh }, null, CancellationToken.None))!);
                return _access!;
            }
            catch (ApiException error) when (error.Status is 401 or 422)
            {
                EndSession();
                throw new ApiException(401, "Your session has ended. Sign in again.");
            }
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private async Task<T?> SendOnceAsync<T>(HttpMethod method, Uri uri, object? body, string? token, CancellationToken cancel) where T : class
    {
        using var response = await SendRequestAsync(method, uri, body, token, cancel);
        await ThrowIfFailedAsync(response, cancel);
        return await ReadAsync<T>(response, cancel);
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, Uri uri, object? body, string? token, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        // Making a backup is the one slow request.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(uri.AbsolutePath.EndsWith("/backups", StringComparison.Ordinal) ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(30));
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new ApiException(0, "Cannot reach the File Vault server.");
        }
    }

    private static async Task ThrowIfFailedAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        if (response.IsSuccessStatusCode) return;
        using (response)
        {
            ErrorReply? error = null;
            try { error = await response.Content.ReadFromJsonAsync<ErrorReply>(Json, cancel); }
            catch (Exception e) when (e is JsonException or HttpRequestException or InvalidOperationException) { }
            throw new ApiException((int)response.StatusCode, error?.Message is { Length: > 0 } message ? message
                : $"The server answered with error {(int)response.StatusCode}.", error?.Code);
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancel) where T : class
    {
        if (typeof(T) == typeof(object) || response.StatusCode == HttpStatusCode.NoContent) return null;
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, cancel);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException)
        {
            throw new ApiException(0, "The File Vault server sent an answer the app cannot read.");
        }
    }
}
