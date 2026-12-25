using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using FileVault.Core;
using FileVault.ViewModels;

namespace FileVault.Views;

public partial class FilingWindow : Window
{
    public FilingWindow()
    {
        InitializeComponent();
        SetUpSearch(DepartmentBox, item => ((DepartmentInfo)item).Name);
        SetUpSearch(TypeBox, item => ((DocumentTypeInfo)item).Name);
        SetUpSearch(CaseBox, item => ((CaseChoice)item).Name);
        Opened += (_, _) => DepartmentBox.Focus();
    }

    public FilingWindow(FilingViewModel popup) : this()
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
            popup.LaterCommand.Execute(null);
        };
    }

    private static void SetUpSearch(AutoCompleteBox box, Func<object, string> name)
    {
        // Show the whole list on focus, so it works as a dropdown as well as a search box.
        box.GotFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (string.IsNullOrEmpty(box.Text)) box.IsDropDownOpen = true;
        });
        // Typing enough to leave one match, then moving on, chooses it.
        box.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (box.IsKeyboardFocusWithin || box.SelectedItem is not null || string.IsNullOrWhiteSpace(box.Text) || box.ItemsSource is null) return;
            var text = box.Text.Trim();
            var items = box.ItemsSource.Cast<object>().ToList();
            var match = items.Where(i => name(i).Equals(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (match.Count == 0) match = items.Where(i => name(i).Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (match.Count == 1) box.SelectedItem = match[0];
        });
    }
}
