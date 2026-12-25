using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using FileVault.Core;
using FileVault.ViewModels;
using FileVault.Views;
using FileVault.Windows;

namespace FileVault;

public partial class App : Application
{
    /// <summary>Set while the app runs. Starting Fincubed Vault a second time calls it, on a background thread.</summary>
    internal static Action? ShowRequested { get; private set; }

    /// <summary>Set when an update must be installed after Fincubed Vault has fully closed.</summary>
    internal static bool UpdateWanted { get; private set; }

    /// <summary>Set at the start, on Windows.</summary>
    internal static IUpdates? Updates { get; set; }

    /// <summary>Set when Fincubed Vault must start again after it has fully closed.</summary>
    internal static bool RestartWanted { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; // Closing the window only hides it.
            VaultEngine? engine = null;
            MainViewModel main;
            try
            {
                var paths = OperatingSystem.IsWindows() ? FolderSettings.Load(VaultPaths.OwnFolder) : null;
                engine = OperatingSystem.IsWindows() && paths is not null ? CreateEngine(paths, desktop.Args?.Contains(IStartup.SpeedTestArgument) == true) : null;
                main = !OperatingSystem.IsWindows() ? new MainViewModel() : engine is null ? new MainViewModel(new FoldersViewModel(VaultPaths.OwnFolder)) : new MainViewModel(engine, OperatingSystem.IsWindows() && Environment.ProcessPath is { } program ? new WindowsStartup(program) : null, Updates);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                main = new MainViewModel($"{error.Message} Close Fincubed Vault and start it again.");
            }

            if (engine is not null)
            {
                UseTheme(engine.Settings.Theme);
                main.ThemeChanged += UseTheme;
            }
            var window = new MainWindow { DataContext = main };
            // Started by Windows, so stay in the tray until someone opens the window. A problem is always shown.
            var inTray = engine is not null && desktop.Args?.Contains(IStartup.TrayArgument) == true;
            if (!inTray) desktop.MainWindow = window;
            if (engine is not null) Run(engine, main, window, desktop);
            else
            {
                window.Closed += (_, _) => desktop.Shutdown();
                main.RestartRequested += () =>
                {
                    RestartWanted = true;
                    window.Close();
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void UseTheme(string theme) => RequestedThemeVariant = theme switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    private void Run(VaultEngine engine, MainViewModel main, Window window, IClassicDesktopStyleApplicationLifetime desktop)
    {
        main.AskRequested += popup => new FilingWindow(popup).Show();
        main.ReminderRequested += reminder =>
        {
            reminder.ShowRequested += ShowWindow;
            new ReminderWindow(reminder).Show();
        };
        main.NoticesRequested += notices => new NoticesWindow(notices).Show();
        if (OperatingSystem.IsWindows()) AcceptDrops(main, window);
        main.ChangelogRequested += popup => new ChangelogWindow(popup).Show();

        // Closing the window only hides it: files are versioned as long as Fincubed Vault runs in the tray.
        var quitting = false;
        window.Closing += (_, e) =>
        {
            if (quitting || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return;
            e.Cancel = true;
            window.Hide();
        };
        // Covers quitting from the tray, and Windows shutting down (P9).
        desktop.ShutdownRequested += (_, e) =>
        {
            if (quitting || main.CanClose()) return;
            e.Cancel = true;
            ShowWindow();
        };
        var tray = new TrayIcon { Icon = window.Icon, ToolTipText = "Fincubed Vault" };
        var open = new NativeMenuItem("Open Fincubed Vault");
        open.Click += (_, _) => ShowWindow();
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) =>
        {
            if (main.CanClose()) Quit();
            else ShowWindow(); // It says how many files are waiting.
        };
        tray.Menu = [open, quit];
        tray.Clicked += (_, _) => ShowWindow();
        // Signed out, new versions only wait on this PC, so say so even when the window is hidden.
        main.SignInNeeded += ShowWindow;
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(main.User)) tray.ToolTipText = main.User is null ? "Fincubed Vault: sign in to store new versions" : "Fincubed Vault";
        };
        TrayIcon.SetIcons(this, [tray]);
        main.CloseConfirmed += Quit;
        main.RestartRequested += () =>
        {
            RestartWanted = true;
            Quit();
        };
        main.UpdateRequested += () =>
        {
            UpdateWanted = true;
            Quit();
        };
        ShowRequested = () => Dispatcher.UIThread.Post(ShowWindow);

        void ShowWindow()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        void Quit()
        {
            quitting = true;
            tray.IsVisible = false; // Otherwise Windows leaves the icon there until the mouse passes over it.
            desktop.Shutdown();
        }

        // An unfinished copy is never counted as a version, so it is safe not to wait for long.
        // On another thread, because this one is blocked until it ends.
        desktop.Exit += (_, _) => System.Threading.Tasks.Task.Run(() => engine.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));

        engine.Start();
        _ = main.ConnectAsync();
        _ = main.Updates!.KeepCheckingAsync(TimeSpan.FromHours(4));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AcceptDrops(MainViewModel main, Window window)
    {
        var target = new FileDropTarget(files => _ = main.AcceptDropAsync(files), problem => main.Error = problem);
        window.Opened += (_, _) =>
        {
            if (window.TryGetPlatformHandle() is { } handle) target.Attach(handle.Handle);
        };
    }

    /// <summary>The one place that joins the screens to the Windows-only project.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static VaultEngine CreateEngine(VaultPaths paths, bool measure)
    {
        var http = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan }; // ApiClient sets its own limits.
        return new VaultEngine(paths, new ExcelWorkbookProbe(), new ApiClient(http, new CredentialTokenStore()), new WindowsPowerGuard(), new ShellFileOpener(),
            writer => !measure ? [] : [new ShareSpeedProbe(paths, writer), new ExcelSpeedProbe(paths, writer)],
            new EngineOptions(), TimeProvider.System);
    }
}
