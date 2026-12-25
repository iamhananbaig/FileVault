namespace FileVault.Core;

/// <summary>Whether Fincubed Vault starts when this user signs in to Windows. Off until the user switches it on.</summary>
public interface IStartup
{
    /// <summary>Starts in the tray, without opening the window.</summary>
    public const string TrayArgument = "--tray";

    bool IsOn { get; }
    void Set(bool on);
}
