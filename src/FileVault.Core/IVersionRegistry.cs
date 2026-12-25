namespace FileVault.Core;

public sealed record RemoteFile(long Id, int LatestNumber, string LatestSha256);

public sealed record ReservedVersion(long Id, int Number, string RelativePath);

public sealed record FilingRequest(Guid RequestKey, long DocumentTypeId, DateOnly DocDate, string Subject, string Extension, CaseLink? Case = null);

public sealed record ReservedFile(string RelativePath, ReservedVersion Version);

public sealed record VersionInfo(long Id, long FileId, int VersionNo, string RelativePath, string Sha256, long Size,
    int? RestoredFrom, int? BasedOn, string? Changelog, DateTimeOffset? StoredAt, string? UserName);

public sealed record DraftInfo(long Id, int BasedOn, int LatestVersion, string RelativePath);

/// <summary>Gives out names and version numbers. Laravel in real use.</summary>
public interface IVersionRegistry
{
    Task<ReservedFile> ReserveFileAsync(FilingRequest request, CancellationToken cancel);

    /// <summary>Returns null when the file was never filed.</summary>
    Task<RemoteFile?> FindAsync(string relativePath, CancellationToken cancel);

    /// <summary>Asking again after the same number, or for the same draft, returns the same reservation. EditedHere is false when who made the change is not known.</summary>
    Task<ReservedVersion> ReserveVersionAsync(long fileId, int after, string sha256, long? draftId, bool editedHere, CancellationToken cancel);

    Task<ReservedVersion> ReserveRestoreAsync(long fileId, Guid key, int from, CancellationToken cancel);

    Task ConfirmAsync(long versionId, string sha256, long size, CancellationToken cancel);

    Task<DraftInfo> StartDraftAsync(long fileId, Guid key, int basedOn, CancellationToken cancel);

    Task DiscardDraftAsync(long draftId, CancellationToken cancel);

    Task ReportMissingAsync(string relativePath, bool missing, CancellationToken cancel);

    /// <summary>Tells the other PC which files are open in Excel here.</summary>
    Task ReportOpenAsync(IReadOnlyCollection<string> relativePaths, CancellationToken cancel);
}
