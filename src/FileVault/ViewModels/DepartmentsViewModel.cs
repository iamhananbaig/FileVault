using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>A department or type being edited.</summary>
public partial class NameRow(DepartmentsViewModel owner, long id, string code, string name, bool isActive) : ObservableObject
{
    public DepartmentsViewModel Owner { get; } = owner;
    public long Id { get; } = id;
    public string Code { get; } = code;

    [ObservableProperty]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial bool IsActive { get; set; } = isActive;
}

/// <summary>Add, rename and switch off departments and types (F8).</summary>
public partial class DepartmentsViewModel(ApiClient api) : ViewModelBase
{
    private IReadOnlyList<DepartmentInfo> _all = [];

    [ObservableProperty]
    public partial IReadOnlyList<NameRow> Departments { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial NameRow? Selected { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<NameRow> Types { get; set; } = [];

    [ObservableProperty]
    public partial string NewCode { get; set; } = "";

    [ObservableProperty]
    public partial string NewName { get; set; } = "";

    [ObservableProperty]
    public partial string NewType { get; set; } = "";

    public bool HasSelection => Selected is not null;

    public event Action? Loaded;

    /// <summary>What the popup offers.</summary>
    public IReadOnlyList<DepartmentInfo> All => _all;

    partial void OnSelectedChanged(NameRow? value) =>
        Types = _all.FirstOrDefault(d => d.Id == value?.Id)?.Types.Select(t => new NameRow(this, t.Id, t.Code, t.Name, t.IsActive)).ToList() ?? [];

    public Task LoadAsync() => TryAsync(ReloadAsync);

    private async Task ReloadAsync()
    {
        var selected = Selected?.Id;
        _all = await api.DepartmentsAsync(CancellationToken.None);
        Departments = _all.Select(d => new NameRow(this, d.Id, d.Code, d.Name, d.IsActive)).ToList();
        Selected = Departments.FirstOrDefault(d => d.Id == selected) ?? Departments.FirstOrDefault();
        Loaded?.Invoke();
    }

    [RelayCommand]
    private Task AddDepartmentAsync() => TryAsync(async () =>
    {
        await api.AddDepartmentAsync(NewCode, NewName, CancellationToken.None);
        NewCode = NewName = "";
        await ReloadAsync();
    });

    [RelayCommand]
    private Task SaveDepartmentAsync(NameRow row) => TryAsync(async () =>
    {
        await api.UpdateDepartmentAsync(row.Id, row.Name, row.IsActive, CancellationToken.None);
        await ReloadAsync();
    });

    [RelayCommand]
    private Task AddTypeAsync() => TryAsync(async () =>
    {
        await api.AddTypeAsync(Selected!.Id, NewType, CancellationToken.None);
        NewType = "";
        await ReloadAsync();
    });

    [RelayCommand]
    private Task SaveTypeAsync(NameRow row) => TryAsync(async () =>
    {
        await api.UpdateTypeAsync(row.Id, row.Name, row.IsActive, CancellationToken.None);
        await ReloadAsync();
    });
}
