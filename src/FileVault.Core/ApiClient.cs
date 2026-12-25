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

public sealed record UserInfo(long Id, string Name, string Email, long RoleId, string Role, bool IsAdmin, bool IsActive, bool MustChangePassword,
    IReadOnlyList<string> Permissions, DateTimeOffset? LastLoginAt)
{
    public bool Can(string permission) => Permissions.Contains(permission);
}

public sealed record DocumentTypeInfo(long Id, long DepartmentId, string Code, string Name, bool IsActive);

public sealed record DepartmentInfo(long Id, string Code, string Name, bool IsActive, IReadOnlyList<DocumentTypeInfo> Types);

public sealed record DeviceInfo(long Id, string Name, bool IsActive);

public sealed record SettingsInfo(long? BackupDeviceId, string BackupTime, DateTimeOffset? LastBackupAt);

/// <summary>What to look for (S1, S2). List is "recent" or "favourites" for the user's own lists.</summary>
public sealed record FileQuery(string? Search = null, string? List = null, bool MissingOnly = false, long? DepartmentId = null,
    long? TypeId = null, DateOnly? From = null, DateOnly? To = null);

public sealed record FileInfoRow(long Id, string RelativePath, string Subject, string Status, int CurrentVersion, bool IsFavourite, IReadOnlyList<string> OpenBy, int? FinalVersion = null);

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
    private volatile string? _endReason;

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

    /// <summary>Why the last session ended, when there is something to say about it.</summary>
    public string? EndedBecause { get; private set; }
    public long? DeviceId { get; private set; }

    /// <summary>Only https is allowed, except on this PC while testing.</summary>
    public static Uri ParseServer(string address)
    {
        if (!Uri.TryCreate(address.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new ApiException(422, "Enter the server address, starting with https://");
        // Windows tries IPv6 first for this name, which costs two seconds a connection when the server only has IPv4.
        return uri.Host == "localhost" ? new UriBuilder(uri) { Host = "127.0.0.1" }.Uri : uri;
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

    /// <summary>A backup made by hand, which any PC may carry to the vault.</summary>
    public async Task<BackupInfo> CreateManualBackupAsync(CancellationToken cancel) => (await SendAsync<BackupInfo>(HttpMethod.Post, "backups", new { manual = true }, cancel))!;

    /// <summary>Replaces the whole database. Everyone is signed out afterwards, including here.</summary>
    /// <param name="checkOnly">Only finds out whether the password, the key and the backup are right.</param>
    public async Task RestoreDatabaseAsync(string backup, string secretKey, string password, bool checkOnly, CancellationToken cancel)
    {
        // Set first, because another request may notice the ended session before this one is answered.
        if (!checkOnly) _endReason = "The database was restored. Sign in again, with the password you had when that backup was made.";
        try
        {
            await SendRestoreAsync(backup, secretKey, password, checkOnly, cancel);
            if (!checkOnly) EndSession();
        }
        finally
        {
            _endReason = null;
        }
    }

    private async Task SendRestoreAsync(string backup, string secretKey, string password, bool checkOnly, CancellationToken cancel)
    {
        await SendAsync<object>(HttpMethod.Post, "backups/restore", (Func<HttpContent>)(() => new MultipartFormDataContent
        {
            { new StringContent(secretKey), "secret_key" },
            { new StringContent(password), "password" },
            { new StringContent(checkOnly ? "1" : "0"), "check_only" },
            { new StreamContent(File.OpenRead(backup)), "backup", Path.GetFileName(backup) },
        }), cancel);
    }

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

    public async Task<ReservedVersion> ReserveVersionAsync(long fileId, int after, string sha256, long? draftId, bool editedHere, CancellationToken cancel)
    {
        // Built from who is asking and for what, so a retry gets the same number even after a restart.
        var what = draftId is null ? $"after {after}" : $"draft {draftId}";
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes($"{_device}|{User?.Id}|{fileId}|{what}"));
        return Reserved((await SendAsync<VersionReply>(HttpMethod.Post, $"files/{fileId}/versions",
            new { request_key = new Guid(seed.AsSpan(0, 16)), sha256, draft_id = draftId, edited_here = editedHere }, cancel))!);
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

    public Task SetFinalAsync(long fileId, bool final, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Put, $"files/{fileId}/final", new { final }, cancel);

    public async Task<IReadOnlyList<CaseInfo>> CasesAsync(string? search, bool openOnly, CancellationToken cancel) =>
        (await SendAsync<List<CaseInfo>>(HttpMethod.Get, $"cases?open={(openOnly ? 1 : 0)}&search={Uri.EscapeDataString(search ?? "")}", null, cancel))!;

    public async Task<CaseDetails> CaseAsync(long id, CancellationToken cancel) => (await SendAsync<CaseDetails>(HttpMethod.Get, $"cases/{id}", null, cancel))!;

    private sealed record IdReply(long Id);

    public async Task<long> AddCaseAsync(NewCase details, CancellationToken cancel) => (await SendAsync<IdReply>(HttpMethod.Post, "cases", details, cancel))!.Id;

    public Task CloseCaseAsync(long id, bool closed, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"cases/{id}", new { closed }, cancel);

    /// <summary>Also gives them the dates the last owner still had in it.</summary>
    public Task GiveCaseAsync(long id, long personId, CancellationToken cancel) => SendAsync<object>(HttpMethod.Patch, $"cases/{id}", new { owner_id = personId }, cancel);

    public Task GiveDueDateAsync(long id, long personId, CancellationToken cancel) => SendAsync<object>(HttpMethod.Patch, $"due-dates/{id}", new { assigned_to = personId }, cancel);

    public Task AddCaseFilesAsync(long caseId, long? roundId, long? hearingId, string label, IReadOnlyList<long> files, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"cases/{caseId}/files", new { round_id = roundId, hearing_id = hearingId, label, file_ids = files }, cancel);

    public Task MoveCaseFileAsync(long linkId, long? roundId, string label, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"case-files/{linkId}", new Dictionary<string, object?> { ["round_id"] = roundId, ["label"] = label }, cancel);

    public Task RemoveCaseFileAsync(long linkId, CancellationToken cancel) => SendAsync<object>(HttpMethod.Delete, $"case-files/{linkId}", null, cancel);

    /// <param name="place">Such as "rounds/5" or "hearings/2".</param>
    public Task AddAnnexesAsync(string place, long parentFileId, IReadOnlyList<long> files, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"{place}/annexes", new { parent_file_id = parentFileId, file_ids = files }, cancel);

    public Task OrderAnnexesAsync(string place, long parentFileId, IReadOnlyList<long> order, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Put, $"{place}/annexes", new { parent_file_id = parentFileId, order }, cancel);

    public Task RenameAnnexAsync(long id, string title, CancellationToken cancel) => SendAsync<object>(HttpMethod.Patch, $"annexes/{id}", new { title }, cancel);

    public Task RemoveAnnexAsync(long id, CancellationToken cancel) => SendAsync<object>(HttpMethod.Delete, $"annexes/{id}", null, cancel);

    public Task SubmitRoundAsync(long roundId, DateOnly submittedOn, long replyFileId, bool withoutProof, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"rounds/{roundId}/submit", new { submitted_on = submittedOn, reply_file_id = replyFileId, without_proof = withoutProof }, cancel);

    public async Task<IReadOnlyList<SubmissionPart>> SubmissionAsync(long roundId, long replyFileId, CancellationToken cancel) =>
        (await SendAsync<List<SubmissionPart>>(HttpMethod.Get, $"rounds/{roundId}/submission?reply_file_id={replyFileId}", null, cancel))!;

    public Task AddHearingAsync(long caseId, NewHearing hearing, CancellationToken cancel) => SendAsync<object>(HttpMethod.Post, $"cases/{caseId}/hearings", hearing, cancel);

    /// <summary>Corrects a mistake. Null for the date leaves it as it is. A date that was really moved is an adjournment.</summary>
    public Task UpdateHearingAsync(long id, string? startsAt, string? place, string? officer, string? attendees, CancellationToken cancel)
    {
        var body = new Dictionary<string, object?> { ["place"] = place, ["officer"] = officer, ["attendees"] = attendees };
        if (startsAt is not null) body["starts_at"] = startsAt;
        return SendAsync<object>(HttpMethod.Patch, $"hearings/{id}", body, cancel);
    }

    public Task RemoveHearingAsync(long id, CancellationToken cancel) => SendAsync<object>(HttpMethod.Delete, $"hearings/{id}", null, cancel);

    /// <summary>The order's file and a round it started are not changed here.</summary>
    public Task UpdateOrderAsync(long id, NewOrder order, CancellationToken cancel) => SendAsync<object>(HttpMethod.Patch, $"orders/{id}",
        new Dictionary<string, object?> { ["order_no"] = order.OrderNo, ["order_date"] = order.OrderDate, ["received_on"] = order.ReceivedOn, ["result"] = order.Result, ["amount"] = order.Amount }, cancel);

    public Task RemoveOrderAsync(long id, CancellationToken cancel) => SendAsync<object>(HttpMethod.Delete, $"orders/{id}", null, cancel);

    public Task SetHearingResultAsync(long id, string result, string? notes, string? nextStartsAt, DateOnly? documentsDueOn, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"hearings/{id}/result", new { result, notes, next_starts_at = nextStartsAt, documents_due_on = documentsDueOn }, cancel);

    public Task SubmitHearingAsync(long id, DateOnly submittedOn, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"hearings/{id}/submit", new { submitted_on = submittedOn }, cancel);

    public async Task<long> AddOrderAsync(long caseId, NewOrder order, CancellationToken cancel) => (await SendAsync<IdReply>(HttpMethod.Post, $"cases/{caseId}/orders", order, cancel))!.Id;

    public Task SetNextStepAsync(long orderId, string step, DateOnly? dueOn, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, $"orders/{orderId}/next-step", new { next_step = step, due_on = dueOn }, cancel);

    public async Task<long> AppealAsync(long orderId, NewAppeal appeal, CancellationToken cancel) => (await SendAsync<IdReply>(HttpMethod.Post, $"orders/{orderId}/appeal", appeal, cancel))!.Id;

    public async Task<IReadOnlyList<DueDateInfo>> DueDatesAsync(CancellationToken cancel) => (await SendAsync<List<DueDateInfo>>(HttpMethod.Get, "due-dates", null, cancel))!;

    /// <summary>Every date in a period, also those already done.</summary>
    public async Task<IReadOnlyList<DueDateInfo>> CalendarAsync(DateOnly from, DateOnly to, long? personId, CancellationToken cancel) =>
        (await SendAsync<List<DueDateInfo>>(HttpMethod.Get, $"due-dates/calendar?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}{(personId is null ? "" : $"&assigned_to={personId}")}", null, cancel))!;

    /// <summary>What everyone did, newest first.</summary>
    public async Task<AuditPage> AuditAsync(AuditQuery query, CancellationToken cancel)
    {
        (string Name, string? Value)[] parts = [("search", query.Search), ("area", query.Area), ("user_id", query.UserId?.ToString()),
            ("from", query.From?.ToString("yyyy-MM-dd")), ("to", query.To?.ToString("yyyy-MM-dd")), ("before", query.Before?.ToString())];
        var text = string.Join('&', parts.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}"));
        return (await SendAsync<AuditPage>(HttpMethod.Get, $"audit?{text}", null, cancel))!;
    }

    public Task AddDueDateAsync(long? caseId, long? fileId, string title, DateOnly dueOn, long assignedTo, CancellationToken cancel, string kind = "other") =>
        SendAsync<object>(HttpMethod.Post, "due-dates", new { case_id = caseId, file_id = fileId, kind, title, due_on = dueOn, assigned_to = assignedTo }, cancel);

    public Task ExtendDueDateAsync(long id, DateOnly dueOn, string reason, long? letterFileId, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"due-dates/{id}", new { due_on = dueOn, change_reason = reason, extension_file_id = letterFileId }, cancel);

    public Task FinishDueDateAsync(long id, CancellationToken cancel) => SendAsync<object>(HttpMethod.Patch, $"due-dates/{id}", new { done = true }, cancel);

    public async Task<Notices> NoticesAsync(CancellationToken cancel) => (await SendAsync<Notices>(HttpMethod.Get, "notices", null, cancel))!;

    public Task NoticesSeenAsync(Notices seen, CancellationToken cancel) => SendAsync<object>(HttpMethod.Post, "notices/seen", new
    {
        reminders = seen.Reminders.Select(r => new { due_date_id = r.DueDate.Id, scheduled_for = r.ScheduledFor }).ToList(),
        alerts = seen.Alerts.Select(a => a.Id).ToList(),
    }, cancel);

    public async Task<IReadOnlyList<PersonInfo>> PeopleAsync(CancellationToken cancel) => (await SendAsync<List<PersonInfo>>(HttpMethod.Get, "people", null, cancel))!;

    public async Task<IReadOnlyList<UserInfo>> UsersAsync(CancellationToken cancel) => (await SendAsync<List<UserInfo>>(HttpMethod.Get, "users", null, cancel))!;

    public Task AddUserAsync(string name, string email, long roleId, string password, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Post, "users", new { name, email, role_id = roleId, password }, cancel);

    /// <summary>A null password leaves it as it is. A new one is temporary: the user must set their own.</summary>
    /// <param name="handOverTo">Who takes over the cases and due dates of someone who is switched off.</param>
    public Task UpdateUserAsync(long id, string name, long roleId, bool isActive, string? password, long? handOverTo, CancellationToken cancel) =>
        SendAsync<object>(HttpMethod.Patch, $"users/{id}", new { name, role_id = roleId, is_active = isActive, password, hand_over_to = handOverTo }, cancel);

    public async Task<RolesInfo> RolesAsync(CancellationToken cancel) => (await SendAsync<RolesInfo>(HttpMethod.Get, "roles", null, cancel))!;

    public Task SaveRoleAsync(long? id, string name, IReadOnlyList<string> permissions, CancellationToken cancel) =>
        SendAsync<object>(id is null ? HttpMethod.Post : HttpMethod.Patch, id is null ? "roles" : $"roles/{id}", new { name, permissions }, cancel);

    public Task DeleteRoleAsync(long id, CancellationToken cancel) => SendAsync<object>(HttpMethod.Delete, $"roles/{id}", null, cancel);

    /// <summary>Picks up a changed role or name without signing in again.</summary>
    public async Task RefreshUserAsync(CancellationToken cancel)
    {
        var user = await SendAsync<UserInfo>(HttpMethod.Get, "auth/me", null, cancel);
        if (User is null || user is null) return;
        var changed = user.RoleId != User.RoleId || user.Name != User.Name || !user.Permissions.SequenceEqual(User.Permissions);
        User = user;
        if (changed) Changed?.Invoke();
    }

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
        EndedBecause = _endReason ?? (User is null ? EndedBecause : null);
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
        // Made afresh for each try, because sending a file uses it up.
        if (body is Func<HttpContent> make) request.Content = make();
        else if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        // Making and restoring a backup are the slow requests.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(uri.AbsolutePath.EndsWith("/backups", StringComparison.Ordinal) || uri.AbsolutePath.EndsWith("/backups/restore", StringComparison.Ordinal) ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(30));
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new ApiException(0, "Cannot reach the Fincubed Vault server.");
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
            throw new ApiException(0, "The Fincubed Vault server sent an answer the app cannot read.");
        }
    }
}
