using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class CasesView : UserControl
{
    public CasesView()
    {
        InitializeComponent();
        // A form opens at the top, so bring it into view when its button was further down.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CasesViewModel cases) cases.FormOpened += () => Scroller.Offset = default;
        };
    }

    private async void ChooseAnnexes(object? sender, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the annexes",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Excel, Word and PDF") { Patterns = ["*.xlsx", "*.xlsm", "*.xls", "*.docx", "*.pdf"] }],
        });
        (DataContext as CasesViewModel)?.AddNewAnnexes(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }
}
