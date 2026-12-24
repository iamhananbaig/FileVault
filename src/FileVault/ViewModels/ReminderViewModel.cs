using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;

namespace FileVault.ViewModels;

/// <summary>The daily reminder of files put off with Later (F5).</summary>
public partial class ReminderViewModel(MainViewModel main) : ViewModelBase
{
    private const int FilingTab = 1;

    public event Action? Closed;
    public event Action? ShowRequested;

    public string Heading { get; } = main.Unfiled.Count == 1 ? "1 file is still not filed" : $"{main.Unfiled.Count} files are still not filed";
    public IReadOnlyList<string> Names { get; } = main.Unfiled.Take(8).Select(f => f.Name)
        .Concat(main.Unfiled.Count > 8 ? [$"and {main.Unfiled.Count - 8} more"] : []).ToList();

    [RelayCommand]
    private void Show()
    {
        main.Tab = FilingTab;
        ShowRequested?.Invoke();
        Closed?.Invoke();
    }

    [RelayCommand]
    private void Tomorrow() => Closed?.Invoke();
}
