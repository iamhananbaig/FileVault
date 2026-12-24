using System.ComponentModel;
using System.Diagnostics;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>Opens a file the way a double-click does.</summary>
public sealed class ShellFileOpener : IFileOpener
{
    public void Open(string path)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Win32Exception error) { throw new IOException($"Windows could not open the file. {error.Message}"); }
    }
}
