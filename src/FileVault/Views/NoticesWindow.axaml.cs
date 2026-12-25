using Avalonia.Controls;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class NoticesWindow : Window
{
    public NoticesWindow() => InitializeComponent();

    public NoticesWindow(NoticesViewModel notices) : this()
    {
        DataContext = notices;
        var seen = false;
        notices.Closed += () =>
        {
            if (seen) return;
            seen = true;
            Close();
        };
        // Closing the window any other way also counts as seen.
        Closing += (_, _) =>
        {
            if (seen) return;
            seen = true;
            notices.CloseCommand.Execute(null);
        };
    }
}
