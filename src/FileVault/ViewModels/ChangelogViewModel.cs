using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>Asks what changed. The version is already stored, so skipping loses nothing (V11, V12).</summary>
public partial class ChangelogViewModel(ApiClient api, StoredVersion version) : ViewModelBase
{
    public event Action? Closed;

    public string FileName => version.Name;
    public string Question => $"What changed in version {version.Number}?";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Text { get; set; } = "";

    private bool HasText => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(HasText))]
    private async Task SaveAsync()
    {
        if (await TryAsync(() => api.SetChangelogAsync(version.VersionId, Text.Trim(), CancellationToken.None))) Closed?.Invoke();
    }

    [RelayCommand]
    private void Skip() => Closed?.Invoke();
}
