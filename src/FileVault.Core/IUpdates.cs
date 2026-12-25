namespace FileVault.Core;

/// <summary>Finds and installs new versions of Fincubed Vault itself.</summary>
public interface IUpdates
{
    /// <summary>False for a copy that was not installed, such as one started by a developer. It cannot be updated.</summary>
    bool IsInstalled { get; }

    /// <summary>Downloads a newer version if there is one, and returns its number. Installs nothing yet.</summary>
    Task<string?> DownloadAsync(CancellationToken cancel);
}
