using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class NewFiles : UserControl
{
    public NewFiles() => InitializeComponent();

    private async void ChooseAnnexes(object? sender, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the files",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Excel, Word and PDF") { Patterns = ["*.xlsx", "*.xlsm", "*.xls", "*.docx", "*.pdf"] }],
        });
        (DataContext as CasesViewModel)?.AddNewAnnexes(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }
}
