using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record BackupRow(StoredBackup Info, SettingsViewModel Owner)
{
    public string When => Info.Written.ToString("d MMM yyyy, HH:mm");
    public string Details => $"{(Info.FileName.Contains("_manual_") ? "Made by hand" : "Nightly")} · {System.Math.Max(1, Info.Size / 1024):N0} KB";
}

public partial class SettingsViewModel(VaultEngine engine, IStartup? startup = null) : ViewModelBase
{
    public FoldersViewModel Folders { get; } = new(engine);

    /// <summary>Set by the main window, which also shows when an update is ready.</summary>
    public UpdatesViewModel? Updates { get; set; }

    public bool CanStartWithWindows => startup is not null;

    [ObservableProperty]
    public partial bool StartsWithWindows { get; set; } = startup?.IsOn == true;

    partial void OnStartsWithWindowsChanged(bool value)
    {
        if (startup is null || startup.IsOn == value) return;
        try { startup.Set(value); }
        catch (System.Exception error) when (error is System.IO.IOException or System.UnauthorizedAccessException or System.Security.SecurityException) { Error = error.Message; }
    }

    /// <summary>The folders belong to this PC, so everyone sees them. The backup needs a permission.</summary>
    [ObservableProperty]
    public partial bool CanManageBackup { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DeviceInfo> Devices { get; set; } = [];

    [ObservableProperty]
    public partial DeviceInfo? BackupPc { get; set; }

    [ObservableProperty]
    public partial string BackupTime { get; set; } = "22:00";

    [ObservableProperty]
    public partial string? Saved { get; set; }

    // Backups made by hand, and restoring one
    [ObservableProperty] public partial IReadOnlyList<BackupRow> Backups { get; set; } = [];
    [ObservableProperty] public partial string? BackupDone { get; set; }
    [ObservableProperty] public partial string? BackupError { get; set; }

    /// <summary>Only for admins, because it replaces everything for everyone.</summary>
    [ObservableProperty] public partial bool CanRestore { get; set; }

    /// <summary>The backup whose restore form is open.</summary>
    [ObservableProperty] public partial BackupRow? Restoring { get; set; }
    [ObservableProperty] public partial string SecretKey { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool Understood { get; set; }

    public async Task LoadBackupsAsync()
    {
        try { Backups = (await engine.Backup.ListAsync()).Select(b => new BackupRow(b, this)).ToList(); }
        catch (System.Exception error) when (error is System.IO.IOException or System.UnauthorizedAccessException) { BackupError = error.Message; }
    }

    /// <summary>Like TryAsync, but shows the problem beside the backups.</summary>
    private async Task<bool> TryBackupAsync(System.Func<Task> action)
    {
        BackupError = BackupDone = null;
        var worked = await TryAsync(action);
        (BackupError, Error) = (Error, null);
        return worked;
    }

    [RelayCommand]
    private async Task BackUpNowAsync()
    {
        if (!await TryBackupAsync(async () => BackupDone = $"Stored {await engine.Backup.BackUpNowAsync(CancellationToken.None)}")) return;
        await LoadBackupsAsync();
    }

    [RelayCommand]
    private void AskRestore(BackupRow backup)
    {
        CancelRestore();
        Restoring = backup;
    }

    [RelayCommand]
    private void CancelRestore()
    {
        (Restoring, Understood, BackupError, BackupDone) = (null, false, null, null);
        SecretKey = Password = ""; // Never kept longer than needed.
    }

    /// <summary>Signs this PC out when it worked. The sign-in page then says why.</summary>
    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (!await TryBackupAsync(async () =>
            {
                if (SecretKey.Trim().Length == 0 || Password.Length == 0) throw new System.IO.InvalidDataException("Enter the secret key and your password.");
                if (!Understood) throw new System.IO.InvalidDataException("Tick the box to confirm.");
                await engine.RestoreDatabaseAsync(Restoring!.Info.FileName, SecretKey.Trim(), Password);
            }))
        {
            await LoadBackupsAsync(); // The backup of how it is now was probably stored.
            return;
        }
        CancelRestore();
        await LoadBackupsAsync();
    }

    public Task LoadAsync() => TryAsync(async () =>
    {
        var settings = await engine.Api.SettingsAsync(CancellationToken.None);
        Devices = (await engine.Api.DevicesAsync(CancellationToken.None)).Where(d => d.IsActive || d.Id == settings.BackupDeviceId).ToList();
        BackupPc = Devices.FirstOrDefault(d => d.Id == settings.BackupDeviceId);
        BackupTime = settings.BackupTime;
    });

    [RelayCommand]
    private async Task SaveAsync()
    {
        Saved = null;
        if (!await TryAsync(() => engine.Api.UpdateSettingsAsync(BackupPc?.Id, BackupTime.Trim(), CancellationToken.None))) return;
        Saved = "Saved";
        engine.Backup.WakeUp();
    }
}
