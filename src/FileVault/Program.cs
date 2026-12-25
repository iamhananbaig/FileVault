using Avalonia;
using System;
using FileVault.Windows;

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
            using (var instance = SingleInstance.Start("FileVault"))
            {
                if (instance is null) return;
                instance.ShowRequested += () => App.ShowRequested?.Invoke();
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            // Only now is everything released, so the new copy does not mistake this one for a running copy.
            if (App.RestartWanted && Environment.ProcessPath is { } program) System.Diagnostics.Process.Start(program)?.Dispose();
        }
        else
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
    }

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
