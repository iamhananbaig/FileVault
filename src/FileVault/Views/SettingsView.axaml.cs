using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private FoldersViewModel? Folders => (DataContext as SettingsViewModel)?.Folders;

    private async void BrowseVault(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync("Choose the vault folder") is { } folder && Folders is { } folders) folders.Vault = folder;
    }

    private async void AddWatched(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync("Choose a folder to watch") is { } folder) Folders?.AddWatched(folder);
    }

    private async Task<string?> PickAsync(string title)
    {
        var picked = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return picked.Count == 0 ? null : picked[0].TryGetLocalPath();
    }
}
