using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>Shown when an admin gave the user a temporary password.</summary>
public partial class NewPasswordViewModel(VaultEngine engine) : ViewModelBase
{
    [ObservableProperty]
    public partial string Current { get; set; } = "";

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial string Confirmation { get; set; } = "";

    [RelayCommand]
    private Task SaveAsync() => TryAsync(() => engine.Api.ChangePasswordAsync(Current, Password, Confirmation, CancellationToken.None));
}
