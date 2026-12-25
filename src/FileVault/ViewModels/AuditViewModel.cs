using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record AuditRow(AuditInfo Info)
{
    public string Time => Info.At.ToString("d MMM yyyy, HH:mm");
    public string Who => string.Join(" · ", new[] { Info.UserName ?? "The server", Info.DeviceName }.Where(t => t is not null));
    public IReadOnlyList<string> Changes { get; } = Info.Changes.Select(Describe).ToList();
    public bool HasChanges => Changes.Count > 0;

    private static string Describe(AuditChange change) => change switch
    {
        { From: null, To: null } => change.Field,
        { From: null } => $"{change.Field}: {change.To}",
        { To: null } => $"{change.Field}: {change.From} was removed",
        _ => $"{change.Field}: {change.From} → {change.To}",
    };
}

/// <summary>Who did what, on every PC. Read only.</summary>
public partial class AuditViewModel(ApiClient api) : ViewModelBase
{
    private static readonly PersonInfo Everyone = new(0, "Everyone");
    private int _loadNumber;
    private bool _resetting;

    public IReadOnlyList<Choice> Areas { get; } =
        [new("", "Everything"), new("cases", "Cases and dates"), new("files", "Files and versions"), new("people", "People and sign-ins"), new("settings", "Settings and backups")];

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial int AreaIndex { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PersonInfo> People { get; set; } = [Everyone];
    [ObservableProperty] public partial PersonInfo? Person { get; set; } = Everyone;
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<AuditRow> Rows { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty] public partial bool HasMore { get; set; }

    public bool IsEmpty => !IsLoading && Rows.Count == 0;

    partial void OnSearchChanged(string value) => _ = LoadSoonAsync();
    partial void OnAreaIndexChanged(int value) => _ = LoadSoonAsync();
    partial void OnPersonChanged(PersonInfo? value) => _ = LoadSoonAsync();
    partial void OnFromDateChanged(DateTime? value) => _ = LoadSoonAsync();
    partial void OnToDateChanged(DateTime? value) => _ = LoadSoonAsync();

    public async Task OpenAsync()
    {
        try
        {
            var people = await api.PeopleAsync(CancellationToken.None);
            var chosen = Person?.Id;
            _resetting = true;
            People = [Everyone, .. people];
            Person = People.FirstOrDefault(p => p.Id == chosen) ?? Everyone;
        }
        catch (ApiException error) { Error = error.Message; }
        finally { _resetting = false; }
        await LoadAsync(null);
    }

    /// <summary>Waits until the typing stops.</summary>
    private async Task LoadSoonAsync()
    {
        if (_resetting) return;
        var number = ++_loadNumber;
        await Task.Delay(300);
        if (number == _loadNumber) await LoadAsync(null);
    }

    /// <param name="before">Adds the rows older than this one, instead of starting again.</param>
    private async Task LoadAsync(long? before)
    {
        var number = ++_loadNumber;
        IsLoading = true;
        try
        {
            var area = AreaIndex > 0 ? Areas[AreaIndex].Key : null;
            var page = await api.AuditAsync(new AuditQuery(Search, area, Person is { Id: > 0 } person ? person.Id : null, Day(FromDate), Day(ToDate), before), CancellationToken.None);
            if (number != _loadNumber) return;
            var rows = page.Rows.Select(r => new AuditRow(r));
            Rows = before is null ? rows.ToList() : [.. Rows, .. rows];
            HasMore = page.HasMore;
            Error = null;
        }
        catch (ApiException error)
        {
            if (number == _loadNumber) Error = error.Message;
        }
        finally
        {
            if (number == _loadNumber) IsLoading = false;
        }

        static DateOnly? Day(DateTime? date) => date is { } day ? DateOnly.FromDateTime(day) : null;
    }

    [RelayCommand]
    private Task MoreAsync() => Rows.Count == 0 ? Task.CompletedTask : LoadAsync(Rows[^1].Info.Id);

    [RelayCommand]
    private Task ClearAsync()
    {
        _resetting = true;
        (Search, AreaIndex, Person, FromDate, ToDate) = ("", 0, Everyone, null, null);
        _resetting = false;
        return LoadAsync(null);
    }
}
