namespace FileVault.Core;

/// <summary>Whether Fincubed Vault starts when this user signs in to Windows. Off until the user switches it on.</summary>
public interface IStartup
{
    /// <summary>Starts in the tray, without opening the window.</summary>
    public const string TrayArgument = "--tray";

    /// <summary>Measures the drive or share every hour. Only for the trial, because it starts Excel and writes about 19 MB each time.</summary>
    public const string SpeedTestArgument = "--speed-test";

    bool IsOn { get; }
    void Set(bool on);
}
