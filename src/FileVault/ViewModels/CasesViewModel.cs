using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>The form open on the cases page. Only one at a time, so it is always clear what Save does.</summary>
public enum CaseForm { None, NewCase, AddFiles, Move, Submit, Extend, DueDate }

/// <summary>Cases, their rounds and due dates (C3 to C5, T1 to T13). The user enters every date.</summary>
public partial class CasesViewModel(VaultEngine engine, DepartmentsViewModel departments) : ViewModelBase
{
    private int _searchNumber;
    private int _pickNumber;
    private int _annexesWaiting;
    private bool _reloading;
    private RoundRow? _round;
    private CaseFileRow? _file;
    private DueRow? _due;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial bool OpenOnly { get; set; } = true;

    [ObservableProperty]
    public partial IReadOnlyList<CaseRow> Cases { get; set; } = [];

    [ObservableProperty]
    public partial CaseRow? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails), nameof(IsEmpty), nameof(IsClosed), nameof(CloseText))]
    public partial CaseRow? Details { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<RoundRow> Rounds { get; set; } = [];

    /// <summary>Files in the case but in no round.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<CaseFileRow> OtherFiles { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DueRow> CaseDueDates { get; set; } = [];

    /// <summary>Everything not done yet, for the Home page.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<DueRow> DueDates { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForm), nameof(IsEmpty))]
    public partial CaseForm Form { get; set; }

    [ObservableProperty]
    public partial string FormTitle { get; set; } = "";

    [ObservableProperty]
    public partial string? Done { get; set; }

    // New case
    [ObservableProperty] public partial string NewTitle { get; set; } = "";
    [ObservableProperty] public partial string NewCode { get; set; } = "";
    [ObservableProperty] public partial string NewAuthority { get; set; } = "";
    [ObservableProperty] public partial string NewTaxType { get; set; } = "";
    [ObservableProperty] public partial string NewTaxPeriod { get; set; } = "";
    [ObservableProperty] public partial string NewReference { get; set; } = "";

    // Add files and move
    [ObservableProperty] public partial string PickSearch { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PickRow> Picks { get; set; } = [];
    [ObservableProperty] public partial bool PicksAreAnnexes { get; set; }

    // New files added as annexes, all with the same type and date
    public ObservableCollection<NewAnnexRow> NewAnnexes { get; } = [];
    [ObservableProperty] public partial IReadOnlyList<TypeChoice> AnnexTypes { get; set; } = [];
    [ObservableProperty] public partial TypeChoice? AnnexType { get; set; }

    /// <summary>Annexes on their way to the vault, or that could not be filed.</summary>
    [ObservableProperty] public partial string? AnnexStatus { get; set; }
    [ObservableProperty] public partial LabelChoice? Label { get; set; }
    [ObservableProperty] public partial IReadOnlyList<RoundChoice> RoundChoices { get; set; } = [];
    [ObservableProperty] public partial RoundChoice? TargetRound { get; set; }

    // Submit
    [ObservableProperty] public partial IReadOnlyList<CaseFileRow> Replies { get; set; } = [];
    [ObservableProperty] public partial CaseFileRow? Reply { get; set; }
    [ObservableProperty] public partial bool LacksProof { get; set; }
    [ObservableProperty] public partial bool SubmitWithoutProof { get; set; }

    // Dates
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string Reason { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PersonInfo> People { get; set; } = [];
    [ObservableProperty] public partial PersonInfo? Person { get; set; }

    public event Action? FormOpened;

    public bool IsEmpty => !HasDetails && !HasForm;
    public IReadOnlyList<LabelChoice> Labels => LabelChoice.All;
    /// <summary>Files dropped on the window go into the form then, instead of each opening a popup.</summary>
    public bool IsAddingAnnexes => Form == CaseForm.AddFiles && PicksAreAnnexes;
    public bool HasForm => Form != CaseForm.None;
    public bool HasDetails => Details is not null;
    public bool IsClosed => Details?.Info.Status == "Closed";
    public string CloseText => IsClosed ? "Reopen case" : "Close case";
    public bool CanManage => engine.Api.User?.Can(Permissions.ManageCases) == true;
    private bool MaySubmit => engine.Api.User?.Can(Permissions.Submit) == true;

    partial void OnSearchChanged(string value) => _ = SearchSoonAsync();
    partial void OnOpenOnlyChanged(bool value) => _ = SearchSoonAsync();
    partial void OnPickSearchChanged(string value) => _ = FindPicksAsync();

    partial void OnSelectedChanged(CaseRow? value)
    {
        if (_reloading) return;
        Form = CaseForm.None;
        _ = LoadDetailsAsync(value?.Info.Id);
    }

    private async Task SearchSoonAsync()
    {
        var number = ++_searchNumber;
        await Task.Delay(300);
        if (number == _searchNumber) await LoadAsync();
    }

    /// <summary>Loads everything again, keeping the selection and any form being filled in.</summary>
    public async Task LoadAsync()
    {
        try
        {
            OnPropertyChanged(nameof(CanManage));
            var number = ++_searchNumber;
            var cases = await engine.Api.CasesAsync(Search, OpenOnly, CancellationToken.None);
            var due = await engine.Api.DueDatesAsync(CancellationToken.None);
            if (number != _searchNumber) return;
            DueDates = due.Select(d => new DueRow(d, this)).ToList();
            var id = Details?.Info.Id;
            _reloading = true;
            Cases = cases.Select(c => new CaseRow(c)).ToList();
            Selected = Cases.FirstOrDefault(c => c.Info.Id == id);
            _reloading = false;
            await LoadDetailsAsync(id);
        }
        catch (ApiException error)
        {
            Error = error.Message;
        }
    }

    private async Task LoadDetailsAsync(long? id)
    {
        if (id is null)
        {
            Details = null;
            return;
        }
        try
        {
            var details = await engine.Api.CaseAsync(id.Value, CancellationToken.None);
            if (Selected is not null && Selected.Info.Id != id) return; // Another case was chosen meanwhile.
            CaseDueDates = details.DueDates.Select(d => new DueRow(d, this)).ToList();
            Rounds = details.RoundDetails.Select(r => new RoundRow(r, CaseDueDates.FirstOrDefault(d => d.Info.RoundId == r.Id && !d.Info.IsDone), CanManage, MaySubmit, this)).ToList();
            OtherFiles = details.Files.Select(f => new CaseFileRow(f, null, CanManage, this)).ToList();
            Details = new CaseRow(details);
        }
        catch (ApiException error)
        {
            Error = error.Message;
        }
    }

    /// <summary>Shows one case, for example from the Home page.</summary>
    public Task ShowAsync(long id)
    {
        Form = CaseForm.None;
        _reloading = true;
        Selected = Cases.FirstOrDefault(c => c.Info.Id == id);
        _reloading = false;
        return LoadDetailsAsync(id);
    }

    private void Open(CaseForm form, string title)
    {
        (Error, Done) = (null, null);
        (Form, FormTitle) = (form, title);
        FormOpened?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => (Form, Error) = (CaseForm.None, null);

    [RelayCommand]
    private void StartNewCase()
    {
        NewTitle = NewCode = NewAuthority = NewTaxType = NewTaxPeriod = NewReference = "";
        Open(CaseForm.NewCase, "New case");
    }

    [RelayCommand]
    private Task SaveNewCaseAsync() => SaveAsync("Case added.", async () =>
    {
        var id = await engine.Api.AddCaseAsync(new NewCase(NewTitle.Trim(), NewCode.Trim(), Text(NewAuthority), Text(NewTaxType), Text(NewTaxPeriod), Text(NewReference)), CancellationToken.None);
        await LoadAsync();
        await ShowAsync(id);
    });

    [RelayCommand]
    private Task ToggleClosedAsync() => SaveAsync(IsClosed ? "Case reopened." : "Case closed.", () => engine.Api.CloseCaseAsync(Details!.Info.Id, !IsClosed, CancellationToken.None));

    /// <summary>Adds vault files to a round, or to the case itself when no round is given.</summary>
    [RelayCommand]
    private void AddFiles(RoundRow? round)
    {
        (_round, _file) = (round, null);
        PicksAreAnnexes = false;
        Label = LabelChoice.All[^1];
        Open(CaseForm.AddFiles, round is null ? "Add files to this case" : $"Add files to round {round.Info.RoundNo}");
        PickSearch = "";
        _ = FindPicksAsync();
    }

    [RelayCommand]
    private void AddAnnexes(CaseFileRow file)
    {
        _file = file;
        PicksAreAnnexes = true;
        NewAnnexes.Clear();
        Date = DateTime.Today;
        AnnexTypes = departments.All.Where(d => d.IsActive).SelectMany(d => d.Types.Where(t => t.IsActive).Select(t => new TypeChoice(t.Id, d.Code, t.Name))).ToList();
        // The same department as the reply, with a type meant for annexes if there is one.
        var own = AnnexTypes.Where(t => file.Info.File.RelativePath.StartsWith(t.Department + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        AnnexType = own.FirstOrDefault(t => t.Name.StartsWith("Annex", StringComparison.OrdinalIgnoreCase)) ?? own.FirstOrDefault(t => t.Name == "Working");
        Open(CaseForm.AddFiles, $"Add annexes to {file.Name}");
        PickSearch = "";
        _ = FindPicksAsync();
    }

    private async Task FindPicksAsync()
    {
        var number = ++_pickNumber;
        await Task.Delay(200);
        if (number != _pickNumber) return;
        try
        {
            var found = await engine.Api.FilesAsync(new FileQuery(PickSearch), CancellationToken.None);
            // What was ticked stays, even when the next search does not find it.
            var kept = Picks.Where(p => p.IsPicked && PickSearch.Length > 0).ToList();
            if (number == _pickNumber) Picks = [.. kept, .. found.Where(f => kept.All(k => k.File.Id != f.Id)).Select(f => new PickRow(f))];
        }
        catch (ApiException error)
        {
            Error = error.Message;
        }
    }

    /// <summary>Adds chosen or dropped files to the form, in that order.</summary>
    public void AddNewAnnexes(IEnumerable<string> paths)
    {
        var refused = new List<string>();
        foreach (var path in paths)
        {
            if (!VaultPaths.IsDocument(path)) refused.Add(Path.GetFileName(path));
            else if (NewAnnexes.All(a => !a.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) NewAnnexes.Add(new NewAnnexRow(path, this));
        }
        Error = refused.Count == 0 ? null : $"Only Excel, Word and PDF files can be added. Left out: {string.Join(", ", refused)}.";
    }

    [RelayCommand]
    private void RemoveNewAnnex(NewAnnexRow row) => NewAnnexes.Remove(row);

    [RelayCommand]
    private Task SaveFilesAsync() => SaveAsync(NewAnnexes.Count > 0 && PicksAreAnnexes ? null : "Files added.", async () =>
    {
        var ids = Picks.Where(p => p.IsPicked).Select(p => p.File.Id).ToList();
        if (!PicksAreAnnexes)
        {
            if (ids.Count == 0) throw new InvalidDataException("Tick at least one file.");
            await engine.Api.AddCaseFilesAsync(Details!.Info.Id, _round?.Info.Id, Label!.Key, ids, CancellationToken.None);
            return;
        }

        if (ids.Count + NewAnnexes.Count == 0) throw new InvalidDataException("Choose new files, or tick files in the vault.");
        if (NewAnnexes.Count > 0 && AnnexType is null) throw new InvalidDataException("Choose a type for the new files.");
        var date = NewAnnexes.Count > 0 ? Day() : default;
        if (NewAnnexes.FirstOrDefault(a => !a.Title.Any(char.IsLetterOrDigit)) is { } untitled) throw new InvalidDataException($"Enter a title for {untitled.FileName}.");
        if (NewAnnexes.FirstOrDefault(a => !File.Exists(a.Path)) is { } gone) throw new InvalidDataException($"{gone.FileName} is no longer there.");
        var link = new CaseLink("other") { CaseId = Details!.Info.Id, RoundId = _file!.Round!.Id, AnnexOf = _file.Info.File.Id };
        if (ids.Count > 0)
        {
            await engine.Api.AddAnnexesAsync(link.RoundId.Value, link.AnnexOf.Value, ids, CancellationToken.None);
            foreach (var pick in Picks) pick.IsPicked = false; // So pressing Add again after a problem does not add them twice.
        }
        // The queue files them one by one in this order, so the letters follow it.
        foreach (var annex in NewAnnexes.ToList())
        {
            engine.File(annex.Path, AnnexType!.Id, date, annex.Title.Trim(), link);
            NewAnnexes.Remove(annex);
        }
    });

    /// <summary>Called on the screen's thread when the queue changed. New annexes show as soon as they are filed.</summary>
    public void ShowQueue(IReadOnlyList<FilingItem> items)
    {
        var annexes = items.Where(i => i.Case?.AnnexOf is not null).ToList();
        var waiting = annexes.Count(IsUnfinished);
        var failed = annexes.Count(i => i.State == FilingState.Failed);
        AnnexStatus = waiting + failed == 0 ? null : string.Join(" ", new[]
        {
            waiting == 0 ? null : $"{waiting} annex{(waiting == 1 ? " is" : "es are")} still being filed.",
            failed == 0 ? null : $"{failed} annex{(failed == 1 ? "" : "es")} could not be filed. See To file.",
        }.Where(t => t is not null));
        if (waiting < _annexesWaiting && !HasForm) _ = LoadAsync();
        _annexesWaiting = waiting;
    }

    private static bool IsUnfinished(FilingItem item) => item.State is FilingState.Waiting or FilingState.Copying;

    [RelayCommand]
    private void Move(CaseFileRow file)
    {
        _file = file;
        RoundChoices = [new RoundChoice(null, "No round"), .. Rounds.Where(r => r.IsOpen).Select(r => new RoundChoice(r.Info.Id, r.Title))];
        TargetRound = RoundChoices.FirstOrDefault(r => r.Id == file.Round?.Id) ?? RoundChoices[^1];
        Label = LabelChoice.All.FirstOrDefault(l => l.Key == file.Info.Label);
        Open(CaseForm.Move, $"Move {file.Name}");
    }

    [RelayCommand]
    private Task SaveMoveAsync() => SaveAsync("File moved.", () => engine.Api.MoveCaseFileAsync(_file!.Info.LinkId, TargetRound!.Id, Label!.Key, CancellationToken.None));

    /// <summary>Only ends the link to the case. The file stays in the vault.</summary>
    [RelayCommand]
    private Task RemoveAsync(CaseFileRow file) => SaveAsync($"{file.Name} is no longer in this case. It is still in the vault.",
        () => engine.Api.RemoveCaseFileAsync(file.Info.LinkId, CancellationToken.None));

    [RelayCommand]
    private Task AnnexUpAsync(AnnexRow annex) => MoveAnnexAsync(annex, -1);

    [RelayCommand]
    private Task AnnexDownAsync(AnnexRow annex) => MoveAnnexAsync(annex, 1);

    private Task MoveAnnexAsync(AnnexRow annex, int step)
    {
        var order = annex.Round.Annexes.Where(a => a.ParentFileId == annex.Info.ParentFileId).Select(a => a.Id).ToList();
        var (from, to) = (order.IndexOf(annex.Info.Id), order.IndexOf(annex.Info.Id) + step);
        if (to < 0 || to >= order.Count) return Task.CompletedTask;
        (order[from], order[to]) = (order[to], order[from]);
        return SaveAsync(null, () => engine.Api.OrderAnnexesAsync(annex.Round.Id, annex.Info.ParentFileId, order, CancellationToken.None));
    }

    [RelayCommand]
    private Task RemoveAnnexAsync(AnnexRow annex) => SaveAsync("Annex removed. The file is still in the vault.", () => engine.Api.RemoveAnnexAsync(annex.Info.Id, CancellationToken.None));

    [RelayCommand]
    private void StartSubmit(RoundRow round)
    {
        _round = round;
        Replies = round.Files.Where(f => f.Info.Label == "reply").ToList();
        Reply = Replies.LastOrDefault();
        LacksProof = round.Info.Files.All(f => f.Label != "proof");
        SubmitWithoutProof = false;
        Date = DateTime.Today;
        Open(CaseForm.Submit, $"Submit round {round.Info.RoundNo}");
    }

    [RelayCommand]
    private Task SaveSubmitAsync() => SaveAsync("Round submitted. It is now locked, and the reply is marked Final.", () =>
        engine.Queue.Items.Any(i => IsUnfinished(i) && i.Case?.CaseId == Details!.Info.Id)
        ? throw new InvalidDataException("Files for this case are still being filed. Submit once they are done, or they would be left out.")
        : engine.Api.SubmitRoundAsync(_round!.Info.Id, Day(), Reply!.Info.File.Id, SubmitWithoutProof, CancellationToken.None));

    [RelayCommand]
    private Task MakeFolderAsync(RoundRow round) => TryDoneAsync(async () =>
    {
        var reply = round.Info.ReplyFileId ?? round.Replies[^1].File.Id;
        var parts = await engine.Api.SubmissionAsync(round.Info.Id, reply, CancellationToken.None);
        var folder = await engine.Submissions.CreateAsync(Details!.Info.ShortCode, round.Info.RoundNo, parts, CancellationToken.None);
        engine.History.ShowFolder(folder);
        return $"Made the folder {Path.GetFileName(folder)} with {parts.Count} file{(parts.Count == 1 ? "" : "s")}.";
    });

    /// <summary>A further reply is a new file that can start as a copy of the last one (T6).</summary>
    [RelayCommand]
    private Task CopyReplyAsync(CaseFileRow file) => TryDoneAsync(async () =>
    {
        var version = file.Sent ?? (await engine.Api.VersionsAsync(file.Info.File.Id, CancellationToken.None))[0];
        await engine.StartFromCopyAsync(version, $"{Details!.Info.ShortCode} further reply{Path.GetExtension(file.Name)}");
        return "A copy was made. Choose where to file it in the popup.";
    });

    [RelayCommand]
    private Task OpenFileAsync(CaseFileRow file) => OpenAsync(file.Info.File.RelativePath, file.Sent);

    /// <summary>In a submitted round, this is the version that was sent, whatever happened to the file later (T12).</summary>
    [RelayCommand]
    private Task OpenAnnexAsync(AnnexRow annex) => OpenAsync(annex.Info.File.RelativePath, annex.Info.SubmittedVersion);

    private Task<bool> OpenAsync(string path, VersionInfo? sent) => TryAsync(() =>
    {
        if (sent is not null) return engine.History.OpenCopyAsync(path, sent, CancellationToken.None);
        engine.History.OpenMain(path, folder: false);
        return Task.CompletedTask;
    });

    [RelayCommand]
    private void Extend(DueRow due)
    {
        _due = due;
        Date = null;
        Reason = "";
        Picks = [];
        PickSearch = "";
        _ = FindPicksAsync();
        Open(CaseForm.Extend, $"Extend: {due.Info.Title}");
    }

    [RelayCommand]
    private Task SaveExtendAsync() => SaveAsync("Due date extended.", () =>
        engine.Api.ExtendDueDateAsync(_due!.Info.Id, Day(), Reason.Trim(), Picks.FirstOrDefault(p => p.IsPicked)?.File.Id, CancellationToken.None));

    [RelayCommand]
    private Task FinishDueAsync(DueRow due) => SaveAsync("Marked as done.", () => engine.Api.FinishDueDateAsync(due.Info.Id, CancellationToken.None));

    [RelayCommand]
    private async Task AddDueDateAsync()
    {
        Date = null;
        Reason = "";
        Open(CaseForm.DueDate, "New due date");
        await TryAsync(LoadPeopleAsync);
    }

    private async Task LoadPeopleAsync()
    {
        People = await engine.Api.PeopleAsync(CancellationToken.None);
        Person = People.FirstOrDefault(p => p.Id == engine.Api.User?.Id);
    }

    [RelayCommand]
    private Task SaveDueDateAsync() => SaveAsync("Due date added.", () =>
        engine.Api.AddDueDateAsync(Details!.Info.Id, null, Reason.Trim(), Day(), Person?.Id ?? throw new InvalidDataException("Choose who is responsible."), CancellationToken.None));

    private DateOnly Day() => DateOnly.FromDateTime(Date ?? throw new InvalidDataException("Choose a date."));

    private static string? Text(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Saves, closes the form and shows the result. When it fails, the form stays as it is.</summary>
    private async Task SaveAsync(string? done, Func<Task> action)
    {
        Done = null;
        if (!await TryAsync(action)) return;
        Form = CaseForm.None;
        await LoadAsync();
        Done = done;
    }

    private Task TryDoneAsync(Func<Task<string>> action)
    {
        Done = null;
        return TryAsync(async () => Done = await action());
    }
}
