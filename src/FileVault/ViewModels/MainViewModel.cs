using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record QueueRow(Guid Id, string Name, string State, string? Detail, bool CanRetry);

public sealed record UnfiledRow(string Path, string Name, string Folder);

public sealed record FileRow(string Name, string State, string Version);

public partial class MainViewModel : ViewModelBase
{
    private readonly VaultEngine? _engine;
    private readonly SynchronizationContext? _screen = SynchronizationContext.Current;
    private readonly Queue<object> _toAsk = [];
    private int _refreshWaiting;
    private bool _asking;
    private long? _signedInAs;

    /// <summary>Used by the designer, and when File Vault cannot start.</summary>
    public MainViewModel(string problem = "File Vault needs Windows and Excel.") => Problem = problem;

    public MainViewModel(VaultEngine engine)
    {
        _engine = engine;
        SignIn = new SignInViewModel(engine);
        Departments = new DepartmentsViewModel(engine.Api);
        Files = new FilesViewModel(engine, Departments);
        Departments.Loaded += Files.RefreshChoices;
        Settings = new SettingsViewModel(engine);
        engine.Queue.Changed += RequestRefresh;
        engine.Downloads.Changed += RequestRefresh;
        engine.Versions.Changed += RequestRefresh;
        engine.Logs.Activity.Changed += RequestRefresh;
        engine.Logs.Speeds.Changed += RequestRefresh;
        engine.Backup.Changed += RequestRefresh;
        engine.History.Changed += () => OnScreen(Files.RefreshDrafts);
        engine.Versions.Stored += version => OnScreen(() => AskChangelog(version));
        engine.History.Stored += version => OnScreen(() => AskChangelog(version));
        engine.Faulted += RequestRefresh;
        engine.Api.Changed += () => OnScreen(() => _ = SessionChangedAsync());
        engine.Downloads.ReminderDue += () => OnScreen(() => ReminderRequested?.Invoke(new ReminderViewModel(this)));
        engine.Downloads.Found += path => OnScreen(() =>
        {
            _toAsk.Enqueue(path);
            AskNext();
        });
        Refresh();
    }

    /// <summary>The view shows this popup and disposes of it when Closed is raised.</summary>
    public event Action<FilingViewModel>? AskRequested;

    public event Action<ChangelogViewModel>? ChangelogRequested;

    public event Action<ReminderViewModel>? ReminderRequested;

    /// <summary>Raised when the user chose to close although files are waiting.</summary>
    public event Action? CloseConfirmed;

    public SignInViewModel? SignIn { get; }
    public FilesViewModel? Files { get; }
    public DepartmentsViewModel? Departments { get; }
    public SettingsViewModel? Settings { get; }

    [ObservableProperty]
    public partial NewPasswordViewModel? NewPassword { get; set; }

    [ObservableProperty]
    public partial string? Problem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignIn))]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignIn), nameof(IsReady), nameof(IsAdmin))]
    public partial UserInfo? User { get; set; }

    [ObservableProperty]
    public partial int Tab { get; set; }

    [ObservableProperty]
    public partial string VersionStatus { get; set; } = "";

    [ObservableProperty]
    public partial string? BackupStatus { get; set; }

    [ObservableProperty]
    public partial bool IsBackupLate { get; set; }

    [ObservableProperty]
    public partial string? CloseWarning { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<QueueRow> Queue { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<UnfiledRow> Unfiled { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<FileRow> Watched { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> Activity { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> Speeds { get; set; } = [];

    public bool ShowSignIn => _engine is not null && User is null && !IsConnecting;
    public bool IsReady => User is { MustChangePassword: false };
    public bool IsAdmin => IsReady && User!.IsAdmin;

    /// <summary>Signs in with the saved session. Keeps trying while the server cannot be reached.</summary>
    public async Task ConnectAsync()
    {
        IsConnecting = true;
        while (User is null)
        {
            try
            {
                await _engine!.ResumeAsync();
                break;
            }
            catch (ApiException error) when (error.Status is 0 or >= 500 or 429)
            {
                Error = $"{error.Message} Trying again. Files stay in the queue until then.";
                await Task.Delay(TimeSpan.FromSeconds(10));
            }
            catch (ApiException error)
            {
                Error = error.Message;
                break;
            }
        }
        IsConnecting = false;
    }

    /// <summary>Returns true when it is fine to close now. Otherwise shows how many files are waiting (P9).</summary>
    public bool CanClose()
    {
        var waiting = _engine?.Queue.Unfinished ?? 0;
        if (waiting == 0) return true;
        CloseWarning = $"{waiting} file{(waiting == 1 ? " is" : "s are")} still waiting to be filed. They will continue when File Vault next starts.";
        return false;
    }

    [RelayCommand]
    private void KeepRunning() => CloseWarning = null;

    [RelayCommand]
    private void CloseAnyway() => CloseConfirmed?.Invoke();

    [RelayCommand]
    private Task SignOutAsync() => TryAsync(() => _engine!.Api.LogoutAsync(CancellationToken.None));

    [RelayCommand]
    private void Retry(Guid id) => _engine!.Queue.TryAgain(id);

    /// <summary>Takes files dropped on the window. Saving them happens off the screen's thread.</summary>
    public async Task AcceptDropAsync(IReadOnlyList<DroppedFile> files) => Error = await Task.Run(() => _engine!.Downloads.Accept(files));

    /// <summary>Leaves the file where it is, but takes it off the list (F5).</summary>
    [RelayCommand]
    private void Dismiss(string path) => _engine!.Downloads.Mark(path, SeenState.Ignored);

    [RelayCommand]
    private void FileNow(string path)
    {
        if (_toAsk.Contains(path)) return;
        _toAsk.Enqueue(path);
        AskNext();
    }

    private async Task SessionChangedAsync()
    {
        User = _engine!.Api.User;
        NewPassword = User?.MustChangePassword == true ? NewPassword ?? new NewPasswordViewModel(_engine) : null;
        if (!IsReady)
        {
            _signedInAs = null;
            return;
        }
        if (_signedInAs == User!.Id) return;
        _signedInAs = User.Id;
        Error = null;
        await Departments!.LoadAsync();
        if (IsAdmin) await Settings!.LoadAsync();
        Files!.RefreshDrafts();
        _ = KeepFilesFreshAsync(User.Id);
        AskNext();
    }

    /// <summary>Picks up what happened on the other PC, such as a file going missing.</summary>
    private async Task KeepFilesFreshAsync(long user)
    {
        while (_signedInAs == user)
        {
            await Files!.LoadAsync();
            await Task.Delay(TimeSpan.FromMinutes(1));
        }
    }

    private void AskChangelog(StoredVersion version)
    {
        _ = Files!.LoadAsync();
        _toAsk.Enqueue(version);
        AskNext();
    }

    /// <summary>One popup at a time. They wait until someone has signed in.</summary>
    private async void AskNext()
    {
        if (_asking || !IsReady || !_toAsk.TryDequeue(out var next)) return;
        _asking = true;
        if (next is StoredVersion version)
        {
            var changelog = new ChangelogViewModel(_engine!.Api, version);
            changelog.Closed += () => _ = Files!.LoadAsync();
            changelog.Closed += Answered;
            ChangelogRequested?.Invoke(changelog);
        }
        else if (next is string path && File.Exists(path))
        {
            await Departments!.LoadAsync(); // Picks up changes made on the other PC. If it fails, the last list is used.
            var popup = new FilingViewModel(_engine!, path, Departments.All);
            popup.Closed += Answered;
            AskRequested?.Invoke(popup);
        }
        else
        {
            Answered();
        }

        void Answered()
        {
            _asking = false;
            AskNext();
        }
    }

    private void OnScreen(Action action)
    {
        if (_screen is null) action();
        else _screen.Post(_ => action(), null);
    }

    private void RequestRefresh()
    {
        // Many changes can arrive together, so queue only one refresh at a time.
        if (Interlocked.Exchange(ref _refreshWaiting, 1) == 0) OnScreen(Refresh);
    }

    private void Refresh()
    {
        Interlocked.Exchange(ref _refreshWaiting, 0);
        var engine = _engine!;
        Problem = engine.Fault;
        VersionStatus = engine.Versions.Status;
        BackupStatus = engine.Backup.Status;
        IsBackupLate = engine.Backup.IsLate && BackupStatus is not null;
        Queue = engine.Queue.Items.Take(100).Select(i => new QueueRow(i.Id, Path.GetFileName(i.Original), i.State.ToString(),
            i.Message ?? i.Reserved?.RelativePath, i.State == FilingState.Failed)).ToList();
        Unfiled = engine.Downloads.Unfiled.Select(p => new UnfiledRow(p, Path.GetFileName(p), Path.GetFileName(Path.GetDirectoryName(p)!))).ToList();
        Watched = engine.Versions.Files.Select(f => new FileRow(f.Name, Describe(f.State), f.Version == 0 ? "" : $"Version {f.Version}")).ToList();
        Activity = engine.Logs.Activity.Recent;
        Speeds = engine.Logs.Speeds.Recent;
    }

    private static string Describe(WatchState state) => state switch
    {
        WatchState.Open => "Open here",
        WatchState.OpenElsewhere => "Open on another PC",
        WatchState.Storing => "Storing version",
        WatchState.Retrying => "Waiting to retry",
        WatchState.Missing => "Not found",
        WatchState.NotFiled => "Not filed",
        _ => "Closed",
    };
}
