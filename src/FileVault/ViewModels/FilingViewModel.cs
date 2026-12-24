using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>The popup for one file (F2).</summary>
public partial class FilingViewModel : ViewModelBase
{
    private readonly VaultEngine _engine;
    private readonly string _path;

    public FilingViewModel(VaultEngine engine, string path, IReadOnlyList<DepartmentInfo> departments)
    {
        _engine = engine;
        _path = path;
        FileName = Path.GetFileName(path);
        Departments = departments.Where(d => d.IsActive).ToList();
    }

    public event Action? Closed;

    public string FileName { get; }
    public IReadOnlyList<DepartmentInfo> Departments { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial DepartmentInfo? Department { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DocumentTypeInfo> Types { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial DocumentTypeInfo? Type { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial DateTime? Date { get; set; } = DateTime.Today;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial string Subject { get; set; } = "";

    partial void OnDepartmentChanged(DepartmentInfo? value)
    {
        Type = null;
        Types = value?.Types.Where(t => t.IsActive).ToList() ?? [];
    }

    private bool CanFile => Department is not null && Type is not null && Date is not null && Subject.Any(char.IsLetterOrDigit);

    [RelayCommand(CanExecute = nameof(CanFile))]
    private void File()
    {
        try
        {
            _engine.File(_path, Type!.Id, DateOnly.FromDateTime(Date!.Value), Subject.Trim());
            Closed?.Invoke();
        }
        catch (IOException error)
        {
            Error = error.Message;
        }
    }

    [RelayCommand]
    private void Later()
    {
        MarkLater();
        Closed?.Invoke();
    }

    /// <summary>Closing the popup any other way means the same as Later.</summary>
    public void MarkLater() => _engine.Downloads.Mark(_path, SeenState.Later);
}
