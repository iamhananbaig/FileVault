using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record UserRow(UserInfo Info)
{
    public string Details => $"{Info.Email} · {Info.Role}";
    public string? State => !Info.IsActive ? "Switched off" : Info.MustChangePassword ? "Has not signed in yet" : null;
}

public sealed record RoleRow(RoleInfo Info)
{
    public string Details => Info.IsAdmin ? $"Every permission · {People}" : $"{Info.Permissions.Count} permission{(Info.Permissions.Count == 1 ? "" : "s")} · {People}";
    private string People => Info.UsersCount == 1 ? "1 person" : $"{Info.UsersCount} people";
}

public partial class PermissionRow(PermissionInfo info, bool isOn, bool canChange) : ObservableObject
{
    public string Key => info.Key;
    public string Name => info.Name;
    public bool CanChange => canChange;

    [ObservableProperty]
    public partial bool IsOn { get; set; } = isOn;
}

/// <summary>Users and roles. Laravel refuses anything the signed-in user may not hand out.</summary>
public partial class PeopleViewModel(ApiClient api) : ViewModelBase
{
    private IReadOnlyList<PermissionInfo> _permissions = [];

    [ObservableProperty] public partial IReadOnlyList<UserRow> Users { get; set; } = [];
    [ObservableProperty] public partial UserRow? SelectedUser { get; set; }
    [ObservableProperty] public partial IReadOnlyList<RoleRow> Roles { get; set; } = [];
    [ObservableProperty] public partial RoleRow? SelectedRole { get; set; }
    [ObservableProperty] public partial string? Done { get; set; }

    // The person being added or changed
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsNewUser), nameof(UserTitle), nameof(PasswordHint), nameof(IsSelf))] public partial long? UserId { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Email { get; set; } = "";
    [ObservableProperty] public partial RoleRow? Role { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AsksHandOver))] public partial bool IsActive { get; set; } = true;

    /// <summary>Who takes over the cases and due dates of someone who is being switched off.</summary>
    [ObservableProperty] public partial UserRow? HandOverTo { get; set; }
    [ObservableProperty] public partial IReadOnlyList<UserRow> Others { get; set; } = [];
    public bool AsksHandOver => SelectedUser is { Info.IsActive: true } && !IsActive;
    [ObservableProperty] public partial string Password { get; set; } = "";

    // The role being added or changed
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RoleTitle))] public partial long? RoleId { get; set; }
    [ObservableProperty] public partial string RoleName { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PermissionRow> RolePermissions { get; set; } = [];
    [ObservableProperty] public partial bool CanChangeRole { get; set; } = true;
    [ObservableProperty] public partial bool CanDeleteRole { get; set; }

    public bool IsNewUser => UserId is null;
    public bool IsSelf => UserId == api.User?.Id;
    public string UserTitle => IsNewUser ? "Add a person" : "Change this person";
    public string RoleTitle => RoleId is null ? "Add a role" : "Change this role";
    public string PasswordHint => IsNewUser ? "Temporary password" : "New temporary password (leave empty to keep the old one)";

    partial void OnSelectedUserChanged(UserRow? value)
    {
        UserId = value?.Info.Id;
        Name = value?.Info.Name ?? "";
        Email = value?.Info.Email ?? "";
        Role = Roles.FirstOrDefault(r => r.Info.Id == value?.Info.RoleId);
        IsActive = value?.Info.IsActive ?? true;
        Password = "";
        HandOverTo = null;
        Others = Users.Where(u => u.Info.IsActive && u.Info.Id != UserId).ToList();
    }

    partial void OnSelectedRoleChanged(RoleRow? value)
    {
        RoleId = value?.Info.Id;
        RoleName = value?.Info.Name ?? "";
        CanChangeRole = value is null || (!value.Info.IsAdmin && value.Info.Id != api.User?.RoleId);
        CanDeleteRole = value is { Info: { IsAdmin: false, UsersCount: 0 } };
        // Nobody can hand out what they do not have.
        RolePermissions = _permissions.Select(p => new PermissionRow(p, value?.Info.Permissions.Contains(p.Key) == true,
            CanChangeRole && api.User?.Can(p.Key) == true)).ToList();
    }

    public Task LoadAsync() => TryAsync(ReloadAsync);

    private async Task ReloadAsync()
    {
        var (user, role) = (SelectedUser?.Info.Id, SelectedRole?.Info.Id);
        var roles = await api.RolesAsync(CancellationToken.None);
        var users = await api.UsersAsync(CancellationToken.None);
        _permissions = roles.Permissions;
        Roles = roles.Roles.Select(r => new RoleRow(r)).ToList();
        SelectedRole = Roles.FirstOrDefault(r => r.Info.Id == role);
        if (SelectedRole is null) OnSelectedRoleChanged(null);
        Users = users.Select(u => new UserRow(u)).ToList();
        SelectedUser = Users.FirstOrDefault(u => u.Info.Id == user);
    }

    [RelayCommand]
    private void NewUser()
    {
        SelectedUser = null;
        OnSelectedUserChanged(null);
        Done = Error = null;
    }

    [RelayCommand]
    private void NewRole()
    {
        SelectedRole = null;
        OnSelectedRoleChanged(null);
        Done = Error = null;
    }

    [RelayCommand]
    private Task SaveUserAsync() => SaveAsync(IsNewUser ? $"{Name.Trim()} was added. They choose their own password when they first sign in." : "Saved.", async () =>
    {
        if (Role is null) throw new System.IO.InvalidDataException("Choose a role.");
        if (UserId is { } id) await api.UpdateUserAsync(id, Name.Trim(), Role.Info.Id, IsActive, Password.Length == 0 ? null : Password, AsksHandOver ? HandOverTo?.Info.Id : null, CancellationToken.None);
        else await api.AddUserAsync(Name.Trim(), Email.Trim(), Role.Info.Id, Password, CancellationToken.None);
        SelectedUser = null;
        OnSelectedUserChanged(null);
    });

    [RelayCommand]
    private Task SaveRoleAsync() => SaveAsync("Role saved.", async () =>
    {
        await api.SaveRoleAsync(RoleId, RoleName.Trim(), RolePermissions.Where(p => p.IsOn).Select(p => p.Key).ToList(), CancellationToken.None);
        SelectedRole = null;
    });

    [RelayCommand]
    private Task DeleteRoleAsync() => SaveAsync("Role deleted.", async () =>
    {
        await api.DeleteRoleAsync(RoleId!.Value, CancellationToken.None);
        SelectedRole = null;
    });

    private async Task SaveAsync(string done, System.Func<Task> action)
    {
        Done = null;
        if (await TryAsync(async () =>
            {
                await action();
                await ReloadAsync();
            })) Done = done;
    }
}
