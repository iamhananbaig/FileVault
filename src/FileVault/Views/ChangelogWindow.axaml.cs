using Avalonia.Controls;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class ChangelogWindow : Window
{
    public ChangelogWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ChangelogBox.Focus();
    }

    public ChangelogWindow(ChangelogViewModel popup) : this()
    {
        DataContext = popup;
        var answered = false;
        popup.Closed += () =>
        {
            if (answered) return;
            answered = true;
            Close();
        };
        Closing += (_, _) =>
        {
            if (answered) return;
            answered = true;
            popup.SkipCommand.Execute(null);
        };
    }
}
