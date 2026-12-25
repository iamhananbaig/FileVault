namespace FileVault.Core;

/// <summary>Where a new document belongs. Sent with it, so the file, case and round are saved together.</summary>
public sealed record CaseLink(string Label)
{
    public long? CaseId { get; init; }
    public long? RoundId { get; init; }
    public long? HearingId { get; init; }

    /// <summary>The order whose own document this is.</summary>
    public long? OrderId { get; init; }

    /// <summary>The reply or notice this file is an annex to.</summary>
    public long? AnnexOf { get; init; }
    public NewCase? NewCase { get; init; }
    public NewRound? NewRound { get; init; }
}

public sealed record NewCase(string Title, string ShortCode, string? Authority = null, string? TaxType = null, string? TaxPeriod = null, string? ReferenceNo = null);

public sealed record NewRound(string? NoticeNo, DateOnly ReceivedOn, DateOnly DueOn);

public sealed record RoundRef(long Id, int RoundNo, bool IsSubmitted);

public record CaseInfo(long Id, string Title, string ShortCode, string? Authority, string? TaxType, string? TaxPeriod, string? ReferenceNo,
    string OwnerName, string Status, DateOnly? NextDueOn, IReadOnlyList<RoundRef> Rounds)
{
    /// <summary>Where an appeal is heard.</summary>
    public string? Forum { get; init; }
    public long? ParentCaseId { get; init; }
}

public sealed record CaseFileInfo(long LinkId, string Label, FileInfoRow File, VersionInfo? SubmittedVersion = null);

public sealed record AnnexInfo(long Id, long ParentFileId, string Letter, string Title, FileInfoRow File, VersionInfo? SubmittedVersion);

public sealed record RoundInfo(long Id, int RoundNo, string? NoticeNo, DateOnly ReceivedOn, DateOnly? SubmittedOn, long? ReplyFileId,
    VersionInfo? ReplyVersion, IReadOnlyList<CaseFileInfo> Files, IReadOnlyList<AnnexInfo> Annexes, string Kind = "notice");

public sealed record HearingInfo(long Id, int HearingNo, DateTime StartsAt, string? Place, string? Officer, string? Attendees, string? Result, string? Notes,
    DateTime? NextStartsAt, DateOnly? SubmittedOn, IReadOnlyList<CaseFileInfo> Files, IReadOnlyList<AnnexInfo> Annexes);

public sealed record OrderInfo(long Id, string OrderNo, DateOnly OrderDate, DateOnly ReceivedOn, string Result, decimal? Amount, string? NextStep,
    long? FileId, long? AppealCaseId, bool NeedsNextStep);

public sealed record NewHearing(string StartsAt, string? Place, string? Officer, string? Attendees);

public sealed record NewOrder(string OrderNo, DateOnly OrderDate, DateOnly ReceivedOn, string Result, decimal? Amount, long? FileId, DateOnly? RoundDueOn);

public sealed record NewAppeal(string Title, string ShortCode, string Forum, string? ReferenceNo, DateOnly DueOn, IReadOnlyList<long> FileIds);

/// <summary>A case in the chain from the first notice to the latest appeal (H8).</summary>
public sealed record ChainInfo(long Id, string Title, string ShortCode, string? Forum, string Status, int Depth);

public sealed record DueDateInfo(long Id, long? CaseId, long? RoundId, string Kind, string Title, string? ChangeReason, long AssignedTo,
    DateOnly OriginalDueOn, DateOnly DueOn, string AssignedName, bool IsDone, string? About, DateTime? StartsAt = null);

public sealed record CaseDetails(long Id, string Title, string ShortCode, string? Authority, string? TaxType, string? TaxPeriod, string? ReferenceNo,
    string OwnerName, string Status, DateOnly? NextDueOn, IReadOnlyList<RoundRef> Rounds,
    IReadOnlyList<CaseFileInfo> Files, IReadOnlyList<DueDateInfo> DueDates, IReadOnlyList<RoundInfo> RoundDetails)
    : CaseInfo(Id, Title, ShortCode, Authority, TaxType, TaxPeriod, ReferenceNo, OwnerName, Status, NextDueOn, Rounds)
{
    public IReadOnlyList<HearingInfo> Hearings { get; init; } = [];
    public IReadOnlyList<OrderInfo> Orders { get; init; } = [];
    public IReadOnlyList<ChainInfo> Chain { get; init; } = [];
}

public sealed record SubmissionPart(string Name, string? Title, VersionInfo? Version);

public sealed record ReminderInfo(DueDateInfo DueDate, DateOnly ScheduledFor);

public sealed record AlertInfo(long Id, long FileId, string Message);

public sealed record Notices(IReadOnlyList<ReminderInfo> Reminders, IReadOnlyList<AlertInfo> Alerts);

public sealed record PersonInfo(long Id, string Name);

public sealed record AuditChange(string Field, string? From, string? To);

/// <summary>One thing that someone did, as the server recorded it.</summary>
public sealed record AuditInfo(long Id, DateTime At, string? UserName, string? DeviceName, string Action, string Description, IReadOnlyList<AuditChange> Changes);

public sealed record AuditPage(IReadOnlyList<AuditInfo> Rows, bool HasMore);

public sealed record AuditQuery(string? Search, string? Area, long? UserId, DateOnly? From, DateOnly? To, long? Before);

public sealed record RoleInfo(long Id, string Name, bool IsAdmin, IReadOnlyList<string> Permissions, int UsersCount);

public sealed record PermissionInfo(string Key, string Name);

public sealed record RolesInfo(IReadOnlyList<RoleInfo> Roles, IReadOnlyList<PermissionInfo> Permissions);

/// <summary>The server checks these too. Here they only decide what the screens offer.</summary>
public static class Permissions
{
    public const string FileDocuments = "files.create";
    public const string Restore = "files.restore";
    public const string MarkFinal = "files.final";
    public const string ManageCases = "cases.manage";
    public const string Submit = "cases.submit";
    public const string ManageDepartments = "departments.manage";
    public const string ManageUsers = "users.manage";
    public const string ManageSettings = "settings.manage";
    public const string SeeHistory = "audit.view";
}
