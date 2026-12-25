using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>One date in a day of the calendar.</summary>
public sealed record CalendarEntry(DueRow Row)
{
    public bool IsDone => Row.Info.IsDone;
    public bool IsLate => !IsDone && Row.Due.IsLate;
    public bool IsSoon => !IsDone && Row.Due.IsSoon;
    public string? Time => Row.Info.StartsAt?.ToString("HH:mm");
    public string Title => Time is null ? Row.Info.Title : $"{Time} {Row.Info.Title}";
    /// <summary>In words too, so colour is never the only sign.</summary>
    public string State => IsDone ? "Done" : Row.Due.Text;
    public string Tip => $"{Title}\n{Row.Who}\n{State}";
}

/// <summary>One square of the month.</summary>
public sealed partial class CalendarDay(DateOnly date, bool isThisMonth, IReadOnlyList<CalendarEntry> entries) : ObservableObject
{
    private const int Fits = 2;

    public DateOnly Date => date;
    public string Number => date.Day.ToString();
    public bool IsOtherMonth => !isThisMonth;
    public bool IsToday => date == DateOnly.FromDateTime(DateTime.Today);
    public IReadOnlyList<CalendarEntry> Entries => entries;
    public IReadOnlyList<CalendarEntry> Shown { get; } = entries.Take(entries.Count > Fits + 1 ? Fits : Fits + 1).ToList();
    public string? More => entries.Count > Shown.Count ? $"{entries.Count - Shown.Count} more" : null;
    public string Heading => date.ToString("dddd, d MMMM yyyy");
    public string Spoken => $"{Heading}, {(entries.Count == 0 ? "nothing" : entries.Count == 1 ? "1 date" : $"{entries.Count} dates")}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>Replies, hearings, payments, stays and other dates, a month at a time.</summary>
public partial class CalendarViewModel : ViewModelBase
{
    private static readonly PersonInfo Everyone = new(0, "Everyone");
    private readonly ApiClient _api;
    private int _loadNumber;
    private bool _reloading;

    public CalendarViewModel(ApiClient api, CasesViewModel cases)
    {
        (_api, Cases) = (api, cases);
        Month = FirstOf(Today);
        Person = Everyone;
        Show([], Today);
    }

    /// <summary>Someone wants to see the case that a date belongs to.</summary>
    public event Action<DueRow>? CaseRequested;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Marks dates as done, and shows a problem with that.</summary>
    public CasesViewModel Cases { get; }

    public IReadOnlyList<string> WeekDays { get; } = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial DateOnly Month { get; set; }

    /// <summary>Six weeks, from Monday.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<CalendarDay> Days { get; set; } = [];

    [ObservableProperty]
    public partial CalendarDay? Selected { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<PersonInfo> People { get; set; } = [Everyone];

    [ObservableProperty]
    public partial PersonInfo? Person { get; set; }

    public string Title => Month.ToString("MMMM yyyy");

    partial void OnPersonChanged(PersonInfo? value)
    {
        if (!_reloading && value is not null && Days.Count > 0) _ = LoadAsync();
    }

    /// <summary>Also asks for the people, who can change on another PC.</summary>
    public async Task OpenAsync()
    {
        try
        {
            var people = await _api.PeopleAsync(CancellationToken.None);
            var chosen = Person?.Id;
            _reloading = true;
            People = [Everyone, .. people];
            Person = People.FirstOrDefault(p => p.Id == chosen) ?? Everyone;
        }
        catch (ApiException error) { Error = error.Message; }
        finally { _reloading = false; }
        await LoadAsync();
    }

    /// <summary>Loads the month again and keeps the chosen day. Only the newest answer is shown.</summary>
    public async Task LoadAsync()
    {
        var number = ++_loadNumber;
        var first = FirstShown(Month);
        try
        {
            var rows = await _api.CalendarAsync(first, first.AddDays(41), Person is { Id: > 0 } person ? person.Id : null, CancellationToken.None);
            if (number != _loadNumber) return;
            Error = null;
            Show(rows, Selected?.Date ?? Today);
        }
        catch (ApiException error)
        {
            if (number == _loadNumber) Error = error.Message;
        }
    }

    private void Show(IReadOnlyList<DueDateInfo> rows, DateOnly chosen)
    {
        var first = FirstShown(Month);
        var byDay = rows.OrderBy(r => r.StartsAt is null).ThenBy(r => r.StartsAt).ToLookup(r => r.DueOn, r => new CalendarEntry(new DueRow(r, Cases)));
        Days = Enumerable.Range(0, 42).Select(first.AddDays).Select(d => new CalendarDay(d, d.Month == Month.Month, byDay[d].ToList())).ToList();
        Select(Days.FirstOrDefault(d => d.Date == chosen) ?? Days.First(d => !d.IsOtherMonth));
    }

    [RelayCommand]
    private void Select(CalendarDay day)
    {
        if (Selected is not null) Selected.IsSelected = false;
        Selected = day;
        day.IsSelected = true;
    }

    [RelayCommand]
    private void OpenCase(DueRow due) => CaseRequested?.Invoke(due);

    [RelayCommand]
    private Task PreviousAsync() => GoAsync(Month.AddMonths(-1), null);

    [RelayCommand]
    private Task NextAsync() => GoAsync(Month.AddMonths(1), null);

    [RelayCommand]
    private Task TodayAsync() => GoAsync(FirstOf(Today), Today);

    private Task GoAsync(DateOnly month, DateOnly? day)
    {
        Month = month;
        Show([], day ?? month); // At once, so the old month's dates never show under the new name.
        return LoadAsync();
    }

    private static DateOnly FirstOf(DateOnly day) => new(day.Year, day.Month, 1);

    private static DateOnly FirstShown(DateOnly month) => month.AddDays(-(((int)month.DayOfWeek + 6) % 7));
}
