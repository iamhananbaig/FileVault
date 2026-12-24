using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public partial class SignInViewModel(VaultEngine engine) : ViewModelBase
{
    [ObservableProperty]
    public partial string Server { get; set; } = engine.Settings.Server;

    [ObservableProperty]
    public partial string Email { get; set; } = engine.Settings.Email;

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [RelayCommand]
    private async Task SignInAsync()
    {
        await TryAsync(() => engine.LoginAsync(Server, Email, Password));
        Password = "";
    }
}
