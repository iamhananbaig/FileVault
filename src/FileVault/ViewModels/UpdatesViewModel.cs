using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>Says when a new version is ready. It is installed when the user chooses to, or the next time Fincubed Vault starts.</summary>
public partial class UpdatesViewModel(IUpdates? updates, TrialLogs? logs = null) : ViewModelBase
{
    public static string CurrentVersion { get; } = typeof(UpdatesViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    /// <summary>Raised when the user chose to install it now.</summary>
    public event Action? InstallRequested;

    public string Current => $"This is version {CurrentVersion}.";
    public bool CanCheck => updates?.IsInstalled == true;
    public bool IsReady => Ready is not null;
    public string? ReadyText => Ready is null ? null : $"Version {Ready} of Fincubed Vault is ready. Installing it takes a moment, and your open files stay open.";

    /// <summary>The downloaded version, if there is one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady), nameof(ReadyText))]
    public partial string? Ready { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Looks for a new version now and then. No connection is not a problem worth showing.</summary>
    public async Task KeepCheckingAsync(TimeSpan every, CancellationToken cancel = default)
    {
        while (CanCheck && !cancel.IsCancellationRequested)
        {
            await CheckAsync();
            Error = null;
            try { await Task.Delay(every, cancel); }
            catch (OperationCanceledException) { return; }
        }
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (!CanCheck || IsBusy) return;
        (IsBusy, Error, Status) = (true, null, "Looking for a new version…");
        try
        {
            Ready = await Task.Run(() => updates!.DownloadAsync(CancellationToken.None));
            Status = IsReady ? null : "This is the newest version.";
        }
        catch (Exception error) // Whatever goes wrong with an update must never stop the work.
        {
            (Status, Error) = (null, "Could not look for a new version. It is tried again later.");
            logs?.Note($"Update: {error.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Install() => InstallRequested?.Invoke();
}
