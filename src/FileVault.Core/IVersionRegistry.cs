namespace FileVault.Core;

public sealed record RemoteFile(long Id, int LatestNumber, string LatestSha256);

public sealed record ReservedVersion(long Id, int Number, string RelativePath);

public sealed record FilingRequest(Guid RequestKey, long DocumentTypeId, DateOnly DocDate, string Subject, string Extension);

public sealed record ReservedFile(string RelativePath, ReservedVersion Version);

/// <summary>Gives out names and version numbers. Laravel in real use.</summary>
public interface IVersionRegistry
{
    Task<ReservedFile> ReserveFileAsync(FilingRequest request, CancellationToken cancel);

    /// <summary>Returns null when the file was never filed.</summary>
    Task<RemoteFile?> FindAsync(string relativePath, CancellationToken cancel);

    /// <summary>Asking again after the same number returns the same reservation.</summary>
    Task<ReservedVersion> ReserveVersionAsync(long fileId, int after, CancellationToken cancel);

    Task ConfirmAsync(long versionId, string sha256, long size, CancellationToken cancel);
}
