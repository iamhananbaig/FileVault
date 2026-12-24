using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FileVault.Core;
using FileVault.ViewModels;
using FileVault.Views;
using FileVault.Windows;

namespace FileVault;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var trial = OperatingSystem.IsWindows() ? CreateTrial() : null;
            desktop.MainWindow = new MainWindow
            {
                DataContext = trial is null ? new MainViewModel() : new MainViewModel(trial),
            };
            if (trial is not null)
            {
                trial.Start();
                // An unfinished copy is never counted as a version, so it is safe not to wait for long.
                desktop.Exit += (_, _) => trial.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The one place that joins the screens to the Windows-only project.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static TrialService CreateTrial()
    {
        var paths = new VaultPaths(VaultPaths.TestFolder);
        return new TrialService(paths, new ExcelWorkbookProbe(),
            writer => [new ShareSpeedProbe(paths, writer), new ExcelSpeedProbe(paths, writer)],
            new TrialOptions(), TimeProvider.System);
    }
}
