using System.Runtime.Versioning;
using FileVault.Core;
using Microsoft.Win32;

namespace FileVault.Windows;

/// <summary>Uses the list of startup apps for this user, which Task Manager also shows. It needs no admin rights.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsStartup(string program, string key = @"Software\Microsoft\Windows\CurrentVersion\Run") : IStartup
{
    private const string Name = "Fincubed Vault";

    private string Command => $"\"{program}\" {IStartup.TrayArgument}";

    public bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(key);
            return run?.GetValue(Name) as string == Command;
        }
    }

    public void Set(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(key);
        if (on) run.SetValue(Name, Command);
        else run.DeleteValue(Name, throwOnMissingValue: false);
    }
}
