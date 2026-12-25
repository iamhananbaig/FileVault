using Avalonia.Controls;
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
}
