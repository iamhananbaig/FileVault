using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record VaultFileRow(FileInfoRow File, FilesViewModel Owner)
{
    public string Name => Path.GetFileName(File.RelativePath);
    /// <summary>The subject comes first, because file names all start alike and get cut off.</summary>
    public string Title => File.RelativePath.Split('/') is { Length: > 2 } parts ? $"{File.Subject} · {parts[1]}" : File.Subject;
    public string StarHint => File.IsFavourite ? "Remove from favourites" : "Add to favourites";
    public bool IsFinal => File.FinalVersion is not null;
    public bool IsMissing => File.Status == "missing";
    public string Status => File.Status == "missing" ? "Missing"
        : File.OpenBy.Count > 0 ? $"Open: {string.Join(", ", File.OpenBy)}" : $"Version {File.CurrentVersion}";
}

/// <summary>A choice in a filter. No Id means everything.</summary>
public sealed record FilterChoice(long? Id, string Name);

public sealed record VersionRow(VersionInfo Version)
{
    public string Title => Version.BasedOn is { } from ? $"{Version.VersionNo}, based on {from}" : $"{Version.VersionNo}";
    public string When => Version.StoredAt?.LocalDateTime.ToString("d MMM yyyy, HH:mm") ?? "";
    public string Changelog => Version.Changelog ?? "Add changelog";
}

public sealed record DraftRow(FilesViewModel Owner, Guid Key, string Text, string? Message, bool CanAct, bool CanFinish, bool NeedsAnswer);

/// <summary>Finds filed documents and works with their versions (V5 to V12).</summary>
public partial class FilesViewModel : ViewModelBase
{
    private static readonly FilterChoice AnyDepartment = new(null, "All departments");
    private static readonly FilterChoice AnyType = new(null, "All types");
    private readonly VaultEngine _engine;
    private readonly DepartmentsViewModel _departments;
    private int _searchNumber;
    private int _loadNumber;
    private Task _latestLoad = Task.CompletedTask;
    private int _versionsNumber;
    private Task _latestVersions = Task.CompletedTask;
    private bool _reloading;

    public FilesViewModel(VaultEngine engine, DepartmentsViewModel departments) => (_engine, _departments) = (engine, departments);

    [ObservableProperty]
    public partial IReadOnlyList<VaultFileRow> Recent { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<VaultFileRow> Favourites { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> DepartmentChoices { get; set; } = [AnyDepartment];

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> TypeChoices { get; set; } = [AnyType];

    [ObservableProperty]
    public partial FilterChoice? DepartmentFilter { get; set; } = AnyDepartment;

    [ObservableProperty]
    public partial FilterChoice? TypeFilter { get; set; } = AnyType;

    [ObservableProperty]
    public partial DateTime? FromDate { get; set; }

    [ObservableProperty]
    public partial DateTime? ToDate { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<VaultFileRow> Files { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FinalText), nameof(CanMarkFinal), nameof(CanAddDue))]
    public partial VaultFileRow? Selected { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<VersionRow> Versions { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersion))]
    [NotifyCanExecuteChangedFor(nameof(OpenVersionCommand), nameof(EditFromCommand), nameof(AskRestoreCommand), nameof(SaveChangelogCommand))]
    public partial VersionRow? SelectedVersion { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveChangelogCommand))]
    public partial string ChangelogText { get; set; } = "";

    /// <summary>The question shown before a restore.</summary>
    [ObservableProperty]
    public partial string? RestoreQuestion { get; set; }

    [ObservableProperty]
    public partial string? Done { get; set; }

    [ObservableProperty]
    public partial string? MissingText { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DraftRow> Drafts { get; set; } = [];

    // A due date for the chosen file (C4)
    [ObservableProperty] public partial bool IsAddingDue { get; set; }
    [ObservableProperty] public partial string DueTitle { get; set; } = "";
    [ObservableProperty] public partial DateTime? DueOn { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PersonInfo> People { get; set; } = [];
    [ObservableProperty] public partial PersonInfo? Person { get; set; }

    public string FinalText => Selected?.IsFinal == true ? "No longer Final" : "Mark as Final";
    public bool CanMarkFinal => Selected is not null && _engine.Api.User?.Can(Permissions.MarkFinal) == true;
    public bool CanAddDue => _engine.Api.User?.Can(Permissions.ManageCases) == true;
    private bool CanRestore => HasVersion && _engine.Api.User?.Can(Permissions.Restore) == true;
    public bool HasVersion => SelectedVersion is not null;
    private bool CanSaveChangelog => HasVersion && !string.IsNullOrWhiteSpace(ChangelogText) && ChangelogText.Trim() != SelectedVersion!.Version.Changelog;

    partial void OnSearchChanged(string value) => _ = SearchSoonAsync();

    partial void OnDepartmentFilterChanged(FilterChoice? value)
    {
        // Types belong to a department, so they are offered once one is chosen.
        TypeChoices = [AnyType, .. _departments.All.FirstOrDefault(d => d.Id == value?.Id)?.Types.Select(t => new FilterChoice(t.Id, t.Name)) ?? []];
        TypeFilter = AnyType;
        _ = SearchSoonAsync();
    }

    partial void OnTypeFilterChanged(FilterChoice? value) => _ = SearchSoonAsync();
    partial void OnFromDateChanged(DateTime? value) => _ = SearchSoonAsync();
    partial void OnToDateChanged(DateTime? value) => _ = SearchSoonAsync();

    /// <summary>Called when the departments were loaded or changed.</summary>
    public void RefreshChoices()
    {
        List<FilterChoice> choices = [AnyDepartment, .. _departments.All.Select(d => new FilterChoice(d.Id, d.Name))];
        if (choices.SequenceEqual(DepartmentChoices)) return; // Replacing the list would clear the filters.
        var id = DepartmentFilter?.Id;
        DepartmentChoices = choices;
        DepartmentFilter = DepartmentChoices.FirstOrDefault(d => d.Id == id) ?? AnyDepartment;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        Search = "";
        DepartmentFilter = AnyDepartment;
        (FromDate, ToDate) = (null, null);
    }

    [RelayCommand]
    private Task OpenFileAsync(string path) => ActAsync(null, () => { _engine.History.OpenMain(path, folder: false); return Task.CompletedTask; });

    [RelayCommand]
    private Task ShowFolderAsync(string path) => ActAsync(null, () => { _engine.History.OpenMain(path, folder: true); return Task.CompletedTask; });

    [RelayCommand]
    private Task ToggleFavouriteAsync(VaultFileRow row) => ActAsync(null, async () =>
    {
        await _engine.Api.SetFavouriteAsync(row.File.Id, !row.File.IsFavourite, CancellationToken.None);
        await LoadAsync();
    });

    partial void OnSelectedChanged(VaultFileRow? value)
    {
        if (_reloading) return;
        Versions = [];
        SelectedVersion = null;
        IsAddingDue = false;
        _ = LoadVersionsAsync();
    }

    partial void OnSelectedVersionChanged(VersionRow? value)
    {
        ChangelogText = value?.Version.Changelog ?? "";
        RestoreQuestion = null;
    }

    /// <summary>
    /// Loads the lists again, keeping the selection. Problems are shown, but never stop anything. When a newer
    /// load starts meanwhile, this one waits for it, so the screen is up to date whenever this ends.
    /// </summary>
    public Task LoadAsync() => _latestLoad = LoadListsAsync();

    private async Task LoadListsAsync()
    {
        try
        {
            var number = ++_loadNumber;
            var files = await _engine.Api.FilesAsync(new FileQuery(Search, DepartmentId: DepartmentFilter?.Id, TypeId: TypeFilter?.Id,
                From: FromDate is { } from ? DateOnly.FromDateTime(from) : null, To: ToDate is { } to ? DateOnly.FromDateTime(to) : null), CancellationToken.None);
            var missing = await _engine.Api.FilesAsync(new FileQuery(MissingOnly: true), CancellationToken.None);
            var recent = await _engine.Api.FilesAsync(new FileQuery(List: "recent"), CancellationToken.None);
            var favourites = await _engine.Api.FilesAsync(new FileQuery(List: "favourites"), CancellationToken.None);
            if (number != _loadNumber)
            {
                await _latestLoad;
                return;
            }
            MissingText = missing.Count == 0 ? null
                : $"Missing from the vault: {string.Join(", ", missing.Take(3).Select(f => Path.GetFileName(f.RelativePath)))}{(missing.Count > 3 ? $" and {missing.Count - 3} more" : "")}. Restore the last version to bring a file back.";

            Recent = recent.Take(20).Select(f => new VaultFileRow(f, this)).ToList();
            Favourites = favourites.Select(f => new VaultFileRow(f, this)).ToList();

            var file = Selected?.File.Id;
            _reloading = true; // The list box clears its selection when the list is replaced.
            Files = files.Select(f => new VaultFileRow(f, this)).ToList();
            Selected = Files.FirstOrDefault(f => f.File.Id == file);
            _reloading = false;
            if (Selected is null)
            {
                Versions = [];
                return;
            }
            await LoadVersionsAsync();
        }
        catch (ApiException error)
        {
            Error = error.Message;
        }
    }

    /// <summary>Shows drafts from this PC. Called on the screen's thread.</summary>
    public void RefreshDrafts() => Drafts = _engine.History.Drafts.Select(d => new DraftRow(this, d.Key,
        $"Draft of {Path.GetFileName(d.Main)} from version {d.BasedOn}: {Describe(d.State)}", d.Message,
        d.State is DraftState.Open or DraftState.Offered or DraftState.NeedsAnswer, d.State is DraftState.Open or DraftState.Offered,
        d.State == DraftState.NeedsAnswer)).ToList();

    private static string Describe(DraftState state) => state switch
    {
        DraftState.Starting => "getting ready",
        DraftState.Open => "open for editing",
        DraftState.Offered => "saved, not finished",
        DraftState.Finishing => "waiting to become the next version",
        _ => "needs your answer",
    };

    private async Task SearchSoonAsync()
    {
        var number = ++_searchNumber;
        await Task.Delay(300);
        if (number == _searchNumber) await LoadAsync();
    }

    /// <summary>
    /// Shows the versions of the chosen file. Keeps the chosen version, or shows the newest when none is chosen.
    /// </summary>
    private Task LoadVersionsAsync() => _latestVersions = ShowVersionsAsync();

    private async Task ShowVersionsAsync()
    {
        if (Selected is not { } file) return;
        var number = ++_versionsNumber;
        try
        {
            var versions = await _engine.Api.VersionsAsync(file.File.Id, CancellationToken.None);
            if (number != _versionsNumber)
            {
                await _latestVersions;
                return;
            }
            if (Selected?.File.Id != file.File.Id) return;
            // Only looked at now, because the user can choose, type or be asked something while the server answers.
            var (chosen, question) = (SelectedVersion?.Version.Id, RestoreQuestion);
            var typed = CanSaveChangelog ? ChangelogText : null;
            Versions = versions.Select(v => new VersionRow(v)).ToList();
            SelectedVersion = Versions.FirstOrDefault(v => v.Version.Id == chosen) ?? Versions.FirstOrDefault();
            if (chosen is null || SelectedVersion?.Version.Id != chosen) return;
            RestoreQuestion = question;
            if (typed is not null) ChangelogText = typed;
        }
        catch (ApiException error)
        {
            Error = error.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasVersion))]
    private Task OpenVersionAsync() => ActAsync(null, () => _engine.History.OpenCopyAsync(Selected!.File.RelativePath, SelectedVersion!.Version, CancellationToken.None));

    [RelayCommand(CanExecute = nameof(HasVersion))]
    private Task EditFromAsync() => ActAsync(null, () => _engine.History.StartDraftAsync(Selected!.File.RelativePath, SelectedVersion!.Version, CancellationToken.None));

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void AskRestore() =>
        RestoreQuestion = $"Make version {SelectedVersion!.Version.VersionNo} the current content of {Selected!.Name}? The content there now stays in the history.";

    [RelayCommand]
    private void CancelRestore() => RestoreQuestion = null;

    [RelayCommand]
    private Task RestoreAsync() => ActAsync(null, async () =>
    {
        RestoreQuestion = null;
        var from = SelectedVersion!.Version;
        var number = await _engine.History.RestoreAsync(Selected!.File.RelativePath, from, CancellationToken.None);
        SelectedVersion = null; // Show the new version, not the one that was restored.
        await LoadAsync();
        Done = $"Version {from.VersionNo} was restored as version {number}.";
    });

    [RelayCommand(CanExecute = nameof(CanSaveChangelog))]
    private Task SaveChangelogAsync() => ActAsync("Changelog saved.", async () =>
    {
        await _engine.Api.SetChangelogAsync(SelectedVersion!.Version.Id, ChangelogText.Trim(), CancellationToken.None);
        await LoadVersionsAsync();
    });

    /// <summary>Everyone is told if a Final file changes (C2).</summary>
    [RelayCommand]
    private Task ToggleFinalAsync()
    {
        var final = !Selected!.IsFinal;
        return ActAsync(final ? "Marked as Final. Everyone is told if it changes." : "No longer Final.", async () =>
        {
            await _engine.Api.SetFinalAsync(Selected.File.Id, final, CancellationToken.None);
            await LoadAsync();
        });
    }

    [RelayCommand]
    private Task StartDueAsync() => ActAsync(null, async () =>
    {
        (DueTitle, DueOn, IsAddingDue) = ("", null, true);
        People = await _engine.Api.PeopleAsync(CancellationToken.None);
        Person = People.FirstOrDefault(p => p.Id == _engine.Api.User?.Id);
    });

    [RelayCommand]
    private void CancelDue() => IsAddingDue = false;

    [RelayCommand]
    private Task SaveDueAsync() => ActAsync("Due date added. It shows on Home.", async () =>
    {
        if (DueOn is not { } day || Person is null) throw new InvalidDataException("Choose a date and who is responsible.");
        await _engine.Api.AddDueDateAsync(null, Selected!.File.Id, DueTitle.Trim(), DateOnly.FromDateTime(day), Person.Id, CancellationToken.None);
        IsAddingDue = false;
    });

    [RelayCommand]
    private Task ContinueDraftAsync(Guid key) => ActAsync(null, () => _engine.History.ContinueAsync(key, CancellationToken.None));

    [RelayCommand]
    private Task FinishDraftAsync(Guid key) => ActAsync(null, () => _engine.History.FinishAsync(key, false, CancellationToken.None));

    [RelayCommand]
    private Task ReplaceWithDraftAsync(Guid key) => ActAsync(null, () => _engine.History.FinishAsync(key, true, CancellationToken.None));

    [RelayCommand]
    private Task DiscardDraftAsync(Guid key) => ActAsync(null, () => _engine.History.DiscardAsync(key, CancellationToken.None));

    private async Task ActAsync(string? done, Func<Task> action)
    {
        Done = null;
        if (await TryAsync(action) && done is not null) Done = done;
    }
}
