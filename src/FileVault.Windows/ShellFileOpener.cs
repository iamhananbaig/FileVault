using System.ComponentModel;
using System.Diagnostics;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>Opens a file the way a double-click does.</summary>
public sealed class ShellFileOpener : IFileOpener
{
    public void Open(string path) => Start(new ProcessStartInfo(path) { UseShellExecute = true });

    // Explorer reads its argument in its own way, so it is quoted here. A Windows path cannot contain a quote.
    public void ShowInFolder(string path) => Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));

    private static void Start(ProcessStartInfo info)
    {
        try { using var _ = Process.Start(info); }
        catch (Win32Exception error) { throw new IOException($"Windows could not open it. {error.Message}"); }
    }
}
