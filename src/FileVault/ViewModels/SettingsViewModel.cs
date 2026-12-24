using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public partial class SettingsViewModel(VaultEngine engine) : ViewModelBase
{
    [ObservableProperty]
    public partial IReadOnlyList<DeviceInfo> Devices { get; set; } = [];

    [ObservableProperty]
    public partial DeviceInfo? BackupPc { get; set; }

    [ObservableProperty]
    public partial string BackupTime { get; set; } = "22:00";

    [ObservableProperty]
    public partial string? Saved { get; set; }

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
