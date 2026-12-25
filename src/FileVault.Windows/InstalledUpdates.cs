using System.Runtime.Versioning;
using FileVault.Core;
using Velopack;
using Velopack.Sources;

namespace FileVault.Windows;

/// <summary>
/// Updates through Velopack, from the releases on GitHub or from a folder. An update is only installed while
/// Fincubed Vault is closed, so it never interrupts storing a version. Velopack checks every download's fingerprint.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class InstalledUpdates : IUpdates
{
    /// <summary>Given to the new copy, so that an update that fails is not tried again and again.</summary>
    private const string UpdatedArgument = "--updated";

    private readonly UpdateManager _manager;

    public InstalledUpdates(string source) => _manager = new UpdateManager(source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        ? new GithubSource(source, null, prerelease: false)
        : new SimpleFileSource(new DirectoryInfo(source)));

    /// <summary>Windows would otherwise keep trying to start a program that is gone.</summary>
    public static void BeforeUninstall(string? program)
    {
        if (program is not null && new WindowsStartup(program) is { IsOn: true } startup) startup.Set(false);
    }

    public bool IsInstalled => _manager.IsInstalled;

    public async Task<string?> DownloadAsync(CancellationToken cancel)
    {
        if (await _manager.CheckForUpdatesAsync() is { } update) await _manager.DownloadUpdatesAsync(update, null, cancel);
        return _manager.UpdatePendingRestart?.Version.ToString();
    }

    /// <summary>
    /// Installs a downloaded update as soon as this program has ended, then starts the new version.
    /// Returns false when there is nothing to install. Call it only when no other copy runs.
    /// </summary>
    public bool InstallAfterExit(string[] arguments)
    {
        if (!IsInstalled || arguments.Contains(UpdatedArgument) || _manager.UpdatePendingRestart is not { } update) return false;
        _manager.WaitExitThenApplyUpdates(update, silent: false, restart: true, [.. arguments, UpdatedArgument]);
        return true;
    }
}
