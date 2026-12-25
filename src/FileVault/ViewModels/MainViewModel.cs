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

public enum Page { Home, Cases, Calendar, Files, Filing, Activity, History, People, Departments, Settings }

public sealed record QueueRow(Guid Id, string Name, string State, string? Detail, bool CanRetry)
{
    public bool IsFiled => State == "Filed";
    public bool IsFailed => State == "Failed";
}

public sealed record UnfiledRow(string Path, string Name, string Folder);

public sealed record FileRow(string Name, string State, string Version);

public partial class MainViewModel : ViewModelBase
{
    private static readonly string[] Themes = ["System", "Light", "Dark"];
    private readonly VaultEngine? _engine;
    private readonly SynchronizationContext? _screen = SynchronizationContext.Current;
    private readonly Queue<object> _toAsk = [];
    private int _refreshWaiting;
    private bool _asking;
    private bool _noticesShown;
    private FilingViewModel? _popup;
    private long? _signedInAs;
    private bool _signedOut;
    private int _signInAsk;

    /// <summary>Used by the designer, and when Fincubed Vault cannot start.</summary>
    public MainViewModel(string problem = "Fincubed Vault needs Windows and Excel.") => Problem = problem;

    /// <summary>A PC where no folders were chosen yet.</summary>
    public MainViewModel(FoldersViewModel setup)
    {
        Setup = setup;
        setup.RestartRequested += () => RestartRequested?.Invoke();
    }

    public MainViewModel(VaultEngine engine, IStartup? startup = null, IUpdates? updates = null)
    {
        _engine = engine;
        SignIn = new SignInViewModel(engine);
        Departments = new DepartmentsViewModel(engine.Api);
        Files = new FilesViewModel(engine, Departments);
        Departments.Loaded += Files.RefreshChoices;
        Settings = new SettingsViewModel(engine, startup);
        Settings.Folders.RestartRequested += () => RestartRequested?.Invoke();
        Cases = new CasesViewModel(engine, Departments);
        People = new PeopleViewModel(engine.Api);
        History = new AuditViewModel(engine.Api);
        Calendar = new CalendarViewModel(engine.Api, Cases);
        Calendar.CaseRequested += ShowCase;
        // The due dates are loaded every minute and after each change, so the calendar follows them.
        Cases.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Cases.DueDates) && Page == Page.Calendar && IsReady) _ = Calendar.LoadAsync();
        };
        Updates = new UpdatesViewModel(updates, engine.Logs);
        Updates.PropertyChanged += (_, _) => OnPropertyChanged(nameof(HasMessage));
        Updates.InstallRequested += () =>
        {
            // Files being filed would only wait for the new version, but moving on while they are copied helps nobody.
            if (engine.Queue.Unfinished > 0) Updates.Error = "Files are still being filed. Install the update when they are done.";
            else UpdateRequested?.Invoke();
        };
        Settings.Updates = Updates;
        ThemeIndex = Math.Max(0, Array.IndexOf(Themes, engine.Settings.Theme));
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

    /// <summary>How often the lists and reminders are asked for again.</summary>
    public TimeSpan RefreshEvery { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How often to ask again for a sign-in that ended by itself.</summary>
    public TimeSpan AskSignInEvery { get; init; } = TimeSpan.FromHours(1);

    /// <summary>The session ended, or there was none at the start. The window may be hidden in the tray.</summary>
    public event Action? SignInNeeded;

    /// <summary>The view shows this popup and disposes of it when Closed is raised.</summary>
    public event Action<FilingViewModel>? AskRequested;

    public event Action<ChangelogViewModel>? ChangelogRequested;

    public event Action<ReminderViewModel>? ReminderRequested;

    public event Action<NoticesViewModel>? NoticesRequested;

    /// <summary>The app must start again to use other folders.</summary>
    public event Action? RestartRequested;

    /// <summary>The user wants the downloaded update now, so the app must close.</summary>
    public event Action? UpdateRequested;

    /// <summary>System, Light or Dark.</summary>
    public event Action<string>? ThemeChanged;

    /// <summary>Raised when the user chose to close although files are waiting.</summary>
    public event Action? CloseConfirmed;

    public FoldersViewModel? Setup { get; }
    public SignInViewModel? SignIn { get; }
    public FilesViewModel? Files { get; }
    public DepartmentsViewModel? Departments { get; }
    public SettingsViewModel? Settings { get; }
    public CasesViewModel? Cases { get; }
    public PeopleViewModel? People { get; }
    public CalendarViewModel? Calendar { get; }
    public AuditViewModel? History { get; }
    public UpdatesViewModel? Updates { get; }

    [ObservableProperty]
    public partial NewPasswordViewModel? NewPassword { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Problem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignIn))]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignIn), nameof(IsReady), nameof(CanManageUsers), nameof(CanManageDepartments), nameof(CanManageSettings), nameof(CanFileDocuments), nameof(CanSeeHistory))]
    public partial UserInfo? User { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle), nameof(PageHint))]
    public partial Page Page { get; set; }

    [ObservableProperty]
    public partial int ThemeIndex { get; set; }

    [ObservableProperty]
    public partial string? UnfiledBadge { get; set; }

    [ObservableProperty]
    public partial string VersionStatus { get; set; } = "";

    [ObservableProperty]
    public partial string? BackupStatus { get; set; }

    [ObservableProperty]
    public partial bool IsBackupLate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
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

    public bool HasMessage => (Problem ?? Error ?? CloseWarning ?? Updates?.Ready) is not null;
    public bool ShowSignIn => _engine is not null && User is null && !IsConnecting;
    public bool IsReady => User is { MustChangePassword: false };
    public bool CanFileDocuments => Can(Permissions.FileDocuments);
    public bool CanManageUsers => Can(Permissions.ManageUsers);
    public bool CanManageDepartments => Can(Permissions.ManageDepartments);
    public bool CanManageSettings => Can(Permissions.ManageSettings);
    public bool CanSeeHistory => Can(Permissions.SeeHistory);
    public string PageTitle => Page switch { Page.History => "Activity history", Page.Files => "Files and history", Page.Filing => "To file", Page.People => "People and roles", Page.Departments => "Departments and types", _ => Page.ToString() };
    public string PageHint => Page switch
    {
        Page.Home => "What is due, and the files you use most",
        Page.Cases => "Notices, replies, hearings, orders and appeals",
        Page.Calendar => "Replies, hearings, payments, stays and other dates",
        Page.History => "Who did what, on every PC. Nobody can change this list.",
        Page.Files => "Find a filed document and see every version of it",
        Page.Filing => "New files from the folders you watch. You can also drop files or Outlook attachments on this window.",
        Page.Activity => "What Fincubed Vault is doing on this PC",
        Page.People => "Who can sign in, and what each role allows",
        Page.Departments => "The choices in the filing popup",
        _ => "The folders on this PC, backups and updates",
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Error)) OnPropertyChanged(nameof(HasMessage));
    }

    private bool Can(string permission) => IsReady && User!.Can(permission);

    partial void OnThemeIndexChanged(int value)
    {
        if (value < 0 || value >= Themes.Length || _engine is null) return;
        if (_engine.Settings.Theme != Themes[value]) _engine.SaveTheme(Themes[value]);
        ThemeChanged?.Invoke(Themes[value]);
    }

    [RelayCommand]
    private void Go(Page page)
    {
        Page = page;
        if (page == Page.Calendar) _ = Calendar!.OpenAsync();
        if (page == Page.History) _ = History!.OpenAsync();
        if (page == Page.People) _ = People!.LoadAsync();
        if (page == Page.Settings && CanManageSettings) _ = Settings!.LoadBackupsAsync();
        if (page is Page.Cases or Page.Home) _ = Cases!.LoadAsync();
    }

    [RelayCommand]
    private void ShowCase(DueRow due)
    {
        Page = Page.Cases;
        _ = Cases!.ShowAsync(due.Info.CaseId!.Value);
    }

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
        if (User is null) _ = AskSignInAsync(null);
    }

    private async Task AskSignInAsync(string? why)
    {
        var ask = ++_signInAsk;
        if (why is not null) SignIn!.Error = why;
        while (ask == _signInAsk && User is null)
        {
            SignInNeeded?.Invoke();
            await Task.Delay(AskSignInEvery);
        }
    }

    /// <summary>Returns true when it is fine to close now. Otherwise shows how many files are waiting (P9).</summary>
    public bool CanClose()
    {
        var waiting = _engine?.Queue.Unfinished ?? 0;
        if (waiting == 0) return true;
        CloseWarning = $"{waiting} file{(waiting == 1 ? " is" : "s are")} still waiting to be filed. They will continue when Fincubed Vault next starts.";
        return false;
    }

    [RelayCommand]
    private void KeepRunning() => CloseWarning = null;

    [RelayCommand]
    private void CloseAnyway() => CloseConfirmed?.Invoke();

    [RelayCommand]
    private Task SignOutAsync()
    {
        _signedOut = true; // On purpose, so do not ask to sign in again.
        return TryAsync(() => _engine!.Api.LogoutAsync(CancellationToken.None));
    }

    [RelayCommand]
    private void Retry(Guid id) => _engine!.Queue.TryAgain(id);

    /// <summary>Takes files dropped on the window. Saving them happens off the screen's thread.</summary>
    public async Task AcceptDropAsync(IReadOnlyList<DroppedFile> files) 
    {
        if (Page != Page.Cases || !Cases!.TakesFiles)
        {
            Error = await Task.Run(() => _engine!.Downloads.Accept(files));
            return;
        }
        var saved = new List<string>();
        Error = await Task.Run(() => _engine!.Downloads.Accept(files, saved.Add));
        Cases.AddNewAnnexes(saved);
    }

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
        var wasSignedIn = User is not null;
        User = _engine!.Api.User;
        if (User is not null) _signedOut = false;
        else if (wasSignedIn && !_signedOut) _ = AskSignInAsync(_engine.Api.EndedBecause ?? "Your session has ended. Sign in again. Until then, new versions wait on this PC.");
        NewPassword = User?.MustChangePassword == true ? NewPassword ?? new NewPasswordViewModel(_engine) : null;
        if (!IsReady)
        {
            _signedInAs = null;
            return;
        }
        if ((Page == Page.People && !CanManageUsers) || (Page == Page.History && !CanSeeHistory) || (Page == Page.Departments && !CanManageDepartments)) Page = Page.Home;
        if (_signedInAs == User!.Id) return;
        _signedInAs = User.Id;
        Error = null;
        await Departments!.LoadAsync();
        Settings!.CanManageBackup = CanManageSettings;
        Settings.CanRestore = User.IsAdmin;
        if (CanManageSettings) await Settings!.LoadAsync();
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
            if (!Cases!.HasForm) await Cases.LoadAsync();
            await CheckNoticesAsync();
            await Task.Delay(RefreshEvery);
            try { await _engine!.Api.RefreshUserAsync(CancellationToken.None); }
            catch (ApiException) { } // Shown by the next load, if it lasts.
        }
    }

    /// <summary>Reminders missed while the PC was off show at the next start (C5).</summary>
    private async Task CheckNoticesAsync()
    {
        if (_noticesShown || NoticesRequested is null) return;
        try
        {
            var notices = await _engine!.Api.NoticesAsync(CancellationToken.None);
            if (notices.Reminders.Count + notices.Alerts.Count == 0) return;
            var popup = new NoticesViewModel(_engine.Api, notices);
            popup.Closed += () => _noticesShown = false;
            _noticesShown = true;
            NoticesRequested(popup);
        }
        catch (ApiException) { } // Asked again in a minute.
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
        else if (next is string path && _engine!.Downloads.Unfiled.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            await Departments!.LoadAsync(); // Picks up changes made on the other PC. If it fails, the last list is used.
            var popup = new FilingViewModel(_engine!, path, Departments.All, Page == Page.Cases ? Cases!.Details?.Info.Id : null);
            popup.Closed += Answered;
            _popup = popup;
            _ = popup.LoadCasesAsync();
            AskRequested?.Invoke(popup);
        }
        else
        {
            Answered();
        }

        void Answered()
        {
            _popup = null;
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
        Cases!.ShowQueue(engine.Queue.Items);
        Unfiled = engine.Downloads.Unfiled.Select(p => new UnfiledRow(p, Path.GetFileName(p), Path.GetFileName(Path.GetDirectoryName(p)!))).ToList();
        _popup?.CloseIfDone(engine.Downloads.Unfiled);
        UnfiledBadge = Unfiled.Count == 0 ? null : Unfiled.Count.ToString();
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
        WatchState.Held => "Kept on this PC until the server answers",
        _ => "Closed",
    };
}
