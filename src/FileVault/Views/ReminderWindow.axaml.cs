using Avalonia.Controls;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class ReminderWindow : Window
{
    public ReminderWindow() => InitializeComponent();

    public ReminderWindow(ReminderViewModel reminder) : this()
    {
        DataContext = reminder;
        reminder.Closed += Close;
    }
}
