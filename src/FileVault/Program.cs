using Avalonia;
using System;
using FileVault.Windows;
using Velopack;

namespace FileVault;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            // Must come first: the installer starts Fincubed Vault for a moment while installing and removing it.
            // An update is never installed here by itself, because another copy may be running in the tray.
            VelopackApp.Build().SetAutoApplyOnStartup(false).OnBeforeUninstallFastCallback(_ =>
            {
                if (OperatingSystem.IsWindows()) InstalledUpdates.BeforeUninstall(Environment.ProcessPath);
            }).Run();
            var updates = new InstalledUpdates(UpdateSource);
            App.Updates = updates;
            using (var instance = SingleInstance.Start("FileVault"))
            {
                if (instance is null) return;
                if (updates.InstallAfterExit(args)) return; // Downloaded earlier. No other copy runs now, so it is safe.
                instance.ShowRequested += () => App.ShowRequested?.Invoke();
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            if (App.UpdateWanted && updates.InstallAfterExit([])) return;
            // Only now is everything released, so the new copy does not mistake this one for a running copy.
            if (App.RestartWanted && Environment.ProcessPath is { } program) System.Diagnostics.Process.Start(program)?.Dispose();
        }
        else
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
    }

    /// <summary>Where new versions come from. Set when building, so nobody can point an installed copy elsewhere.</summary>
    private static string UpdateSource => System.Linq.Enumerable.First(typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false) as System.Reflection.AssemblyMetadataAttribute[] ?? [], a => a.Key == "UpdateSource").Value!;

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
