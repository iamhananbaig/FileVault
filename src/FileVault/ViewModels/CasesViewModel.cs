using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>The form open on the cases page. Only one at a time, so it is always clear what Save does.</summary>
public enum CaseForm { None, NewCase, AddFiles, Move, Submit, Extend, DueDate, Hearing, HearingDetails, HearingResult, SubmitPapers, Order, NextStep, Appeal, Give, Remove }

/// <summary>Cases, their rounds and due dates (C3 to C5, T1 to T13), with hearings, orders and appeals (H1 to H10). The user enters every date.</summary>
public partial class CasesViewModel(VaultEngine engine, DepartmentsViewModel departments) : ViewModelBase
{
    private int _searchNumber;
    private int _pickNumber;
    private int _annexesWaiting;
    private bool _reloading;
    private RoundRow? _round;
    private CaseFileRow? _file;
    private CasePlace? _place;
    private int _loadNumber;
    private int _detailsNumber;
    private Task _latestLoad = Task.CompletedTask;
    private Task _latestDetails = Task.CompletedTask;
    private long? _shown;
    private DueRow? _due;
    private HearingRow? _hearing;
    private OrderRow? _order;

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

    /// <summary>Rounds, hearings and orders together, newest first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<object> Timeline { get; set; } = [];

    /// <summary>This case and the appeals linked to it. Empty when there are none.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ChainRow> Chain { get; set; } = [];

    /// <summary>Files in the case but in no round or hearing.</summary>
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

    /// <summary>Case files on their way to the vault, or that could not be filed.</summary>
    [ObservableProperty] public partial string? AnnexStatus { get; set; }
    [ObservableProperty] public partial LabelChoice? Label { get; set; }
    [ObservableProperty] public partial IReadOnlyList<RoundChoice> RoundChoices { get; set; } = [];
    [ObservableProperty] public partial RoundChoice? TargetRound { get; set; }

    // Submit
    [ObservableProperty] public partial IReadOnlyList<CaseFileRow> Replies { get; set; } = [];
    [ObservableProperty] public partial CaseFileRow? Reply { get; set; }
    [ObservableProperty] public partial bool LacksProof { get; set; }
    [ObservableProperty] public partial bool SubmitWithoutProof { get; set; }

    // Hearings
    [ObservableProperty] public partial TimeSpan? Time { get; set; }
    [ObservableProperty] public partial string Place { get; set; } = "";
    [ObservableProperty] public partial string Officer { get; set; } = "";
    [ObservableProperty] public partial string Attendees { get; set; } = "";
    [ObservableProperty] public partial string Notes { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAdjourned), nameof(AsksDocuments))] public partial Choice? Result { get; set; }

    // Orders and appeals
    [ObservableProperty] public partial string OrderNo { get; set; } = "";
    [ObservableProperty] public partial DateTime? OrderDate { get; set; }
    [ObservableProperty] public partial DateTime? ReceivedOn { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AsksRoundDue))] public partial Choice? OrderResult { get; set; }
    [ObservableProperty] public partial string Amount { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<CaseFileRow> OrderFiles { get; set; } = [];
    [ObservableProperty] public partial CaseFileRow? OrderFile { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AsksStepDate))] public partial Choice? Step { get; set; }
    [ObservableProperty] public partial string Forum { get; set; } = "";
    [ObservableProperty] public partial bool IsStay { get; set; }

    /// <summary>False while a recorded order is being corrected.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AsksRoundDue))] public partial bool IsNewOrder { get; set; } = true;
    [ObservableProperty] public partial bool AsksHearingDate { get; set; }
    [ObservableProperty] public partial bool ChoosesLabel { get; set; } = true;

    /// <summary>What is about to be removed, in words.</summary>
    [ObservableProperty] public partial string RemoveText { get; set; } = "";

    // Dates
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string Reason { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PersonInfo> People { get; set; } = [];
    [ObservableProperty] public partial PersonInfo? Person { get; set; }

    public event Action? FormOpened;

    public bool IsEmpty => !HasDetails && !HasForm;
    public IReadOnlyList<LabelChoice> Labels => LabelChoice.All;
    /// <summary>Files dropped on the window go into the form then, instead of each opening a popup.</summary>
    public bool TakesFiles => Form == CaseForm.AddFiles || (Form == CaseForm.Order && IsNewOrder);

    public IReadOnlyList<Choice> Results { get; } = [new("adjourned", "Adjourned to another date"), new("documents", "More documents asked for"), new("awaited", "Order awaited")];
    public IReadOnlyList<Choice> OrderResults { get; } = new[] { "for us", "partly", "against us", "sent back" }.Select(r => new Choice(r, OrderRow.Name(r))).ToList();
    public IReadOnlyList<Choice> Steps { get; } = [new("pay", "Pay"), new("appeal", "Appeal"), new("close", "Close the case")];
    public bool IsAdjourned => Result?.Key == "adjourned";
    public bool AsksDocuments => Result?.Key == "documents";
    public bool AsksStepDate => Step?.Key is "pay" or "appeal";

    /// <summary>An appeal order that sends the matter back starts a new round in the original case (H9).</summary>
    public bool AsksRoundDue => IsNewOrder && OrderResult?.Key == "sent back" && Details?.Info.ParentCaseId is not null;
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

    /// <summary>
    /// Loads everything again, keeping the selection and any form being filled in. When a newer load starts
    /// meanwhile, this one waits for it, so the screen is up to date whenever this ends.
    /// </summary>
    public Task LoadAsync() => _latestLoad = LoadListAsync();

    private async Task LoadListAsync()
    {
        try
        {
            OnPropertyChanged(nameof(CanManage));
            var number = ++_loadNumber;
            var cases = await engine.Api.CasesAsync(Search, OpenOnly, CancellationToken.None);
            var due = await engine.Api.DueDatesAsync(CancellationToken.None);
            if (number != _loadNumber)
            {
                await _latestLoad;
                return;
            }
            DueDates = due.Select(d => new DueRow(d, this)).ToList();
            var id = _shown;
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

    private Task LoadDetailsAsync(long? id) => _latestDetails = LoadCaseAsync(id);

    private async Task LoadCaseAsync(long? id)
    {
        var number = ++_detailsNumber;
        _shown = id;
        if (id is null)
        {
            Details = null;
            return;
        }
        try
        {
            var details = await engine.Api.CaseAsync(id.Value, CancellationToken.None);
            if (number != _detailsNumber)
            {
                await _latestDetails; // Asked again meanwhile, so this answer may be older, or for another case.
                return;
            }
            CaseDueDates = details.DueDates.Select(d => new DueRow(d, this)).ToList();
            Rounds = details.RoundDetails.Select(r => new RoundRow(r, CaseDueDates.FirstOrDefault(d => d.Info.RoundId == r.Id && !d.Info.IsDone), CanManage, MaySubmit, this)).ToList();
            OtherFiles = details.Files.Select(f => new CaseFileRow(f, null, null, CanManage, this)).ToList();
            var files = details.Files.Concat(details.RoundDetails.SelectMany(r => r.Files)).Concat(details.Hearings.SelectMany(h => h.Files)).ToList();
            Timeline = Rounds.Select(r => (At: r.Info.ReceivedOn.ToDateTime(TimeOnly.MinValue), Row: (object)r))
                .Concat(details.Hearings.Select(h => (h.StartsAt, (object)new HearingRow(h, CanManage, MaySubmit, this))))
                // An order comes after a hearing on the same day.
                .Concat(details.Orders.Select(o => (o.ReceivedOn.ToDateTime(TimeOnly.MaxValue), (object)new OrderRow(o, files.FirstOrDefault(f => f.File.Id == o.FileId), CanManage, this))))
                .OrderByDescending(e => e.Item1).Select(e => e.Item2).ToList();
            Chain = details.Chain.Count < 2 ? [] : details.Chain.Select(c => new ChainRow(c, c.Id == details.Id, this)).ToList();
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

    /// <summary>Adds new or vault files to the case itself.</summary>
    [RelayCommand]
    private void AddFiles() => OpenFiles(null, null, "other", "Add files to this case");

    [RelayCommand]
    private void AddRoundFiles(RoundRow round) => OpenFiles(new CasePlace("", round.Info.Id, null, "", false, []), null, "other", $"Add files to round {round.Info.RoundNo}");

    [RelayCommand]
    private void AddProof(RoundRow round)
    {
        OpenFiles(new CasePlace("", round.Info.Id, null, "", false, []), null, "proof", $"Add proof to round {round.Info.RoundNo}");
        ChoosesLabel = false;
    }

    [RelayCommand]
    private void AddPapers(HearingRow hearing) => OpenFiles(new CasePlace("", null, hearing.Info.Id, "", false, []), null, "hearing paper", $"Add papers to hearing {hearing.Info.HearingNo}");

    [RelayCommand]
    private void AddAnnexes(CaseFileRow file) => OpenFiles(file.Place, file, "other", $"Add annexes to {file.Name}");

    private void OpenFiles(CasePlace? place, CaseFileRow? annexesOf, string label, string title)
    {
        (_place, _file) = (place, annexesOf);
        PicksAreAnnexes = annexesOf is not null;
        ChoosesLabel = !PicksAreAnnexes;
        Label = LabelChoice.All.First(l => l.Key == label);
        PrepareNewFiles(annexesOf is not null ? "Annex" : label.Split(' ')[0]);
        Open(CaseForm.AddFiles, title);
        PickSearch = "";
        _ = FindPicksAsync();
    }

    private void PrepareNewFiles(string type)
    {
        NewAnnexes.Clear();
        Date = DateTime.Today;
        AnnexTypes = departments.All.Where(d => d.IsActive).SelectMany(d => d.Types.Where(t => t.IsActive).Select(t => new TypeChoice(t.Id, d.Code, t.Name))).ToList();
        // The department the case already uses, with a type of that name if there is one.
        var used = Rounds.SelectMany(r => r.Files).Concat(OtherFiles).FirstOrDefault()?.Info.File.RelativePath.Split('/')[0];
        var own = AnnexTypes.Where(t => t.Department == used).ToList();
        AnnexType = own.FirstOrDefault(t => t.Name.StartsWith(type, StringComparison.OrdinalIgnoreCase)) ?? (PicksAreAnnexes ? own.FirstOrDefault(t => t.Name == "Working") : null);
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
    private Task SaveFilesAsync() => SaveAsync(NewAnnexes.Count > 0 ? null : "Files added.", async () =>
    {
        var ids = Picks.Where(p => p.IsPicked).Select(p => p.File.Id).ToList();
        if (ids.Count + NewAnnexes.Count == 0) throw new InvalidDataException("Choose new files, or tick files in the vault.");
        CheckNewFiles();
        if (ids.Count > 0)
        {
            if (PicksAreAnnexes) await engine.Api.AddAnnexesAsync(_place!.Path, _file!.Info.File.Id, ids, CancellationToken.None);
            else await engine.Api.AddCaseFilesAsync(Details!.Info.Id, _place?.RoundId, _place?.HearingId, Label!.Key, ids, CancellationToken.None);
            foreach (var pick in Picks) pick.IsPicked = false; // So pressing Add again after a problem does not add them twice.
        }
        FileNew(new CaseLink(PicksAreAnnexes ? "other" : Label!.Key)
        {
            CaseId = Details!.Info.Id, RoundId = _place?.RoundId, HearingId = _place?.HearingId, AnnexOf = _file?.Info.File.Id,
        });
    });

    private void CheckNewFiles()
    {
        if (NewAnnexes.Count == 0) return;
        if (AnnexType is null) throw new InvalidDataException("Choose a type for the new files.");
        Day();
        if (NewAnnexes.FirstOrDefault(a => !a.Title.Any(char.IsLetterOrDigit)) is { } untitled) throw new InvalidDataException($"Enter a title for {untitled.FileName}.");
        if (NewAnnexes.FirstOrDefault(a => !File.Exists(a.Path)) is { } gone) throw new InvalidDataException($"{gone.FileName} is no longer there.");
    }

    /// <summary>The queue files them one by one in this order, so annex letters follow it.</summary>
    private void FileNew(CaseLink link)
    {
        foreach (var annex in NewAnnexes.ToList())
        {
            engine.File(annex.Path, AnnexType!.Id, Day(), annex.Title.Trim(), link);
            NewAnnexes.Remove(annex);
        }
    }

    /// <summary>Called on the screen's thread when the queue changed. New annexes show as soon as they are filed.</summary>
    public void ShowQueue(IReadOnlyList<FilingItem> items)
    {
        var annexes = items.Where(i => i.Case is not null).ToList();
        var waiting = annexes.Count(IsUnfinished);
        var failed = annexes.Count(i => i.State == FilingState.Failed);
        AnnexStatus = waiting + failed == 0 ? null : string.Join(" ", new[]
        {
            waiting == 0 ? null : $"{waiting} file{(waiting == 1 ? " is" : "s are")} still being filed.",
            failed == 0 ? null : $"{failed} file{(failed == 1 ? "" : "s")} could not be filed. See To file.",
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
        TargetRound = RoundChoices.FirstOrDefault(r => r.Id == file.Place?.RoundId) ?? RoundChoices[^1];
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
        var order = annex.Place.Annexes.Where(a => a.ParentFileId == annex.Info.ParentFileId).Select(a => a.Id).ToList();
        var (from, to) = (order.IndexOf(annex.Info.Id), order.IndexOf(annex.Info.Id) + step);
        if (to < 0 || to >= order.Count) return Task.CompletedTask;
        (order[from], order[to]) = (order[to], order[from]);
        return SaveAsync(null, () => engine.Api.OrderAnnexesAsync(annex.Place.Path, annex.Info.ParentFileId, order, CancellationToken.None));
    }

    [RelayCommand]
    private Task RemoveAnnexAsync(AnnexRow annex) => SaveAsync("Annex removed. The file is still in the vault.", () => engine.Api.RemoveAnnexAsync(annex.Info.Id, CancellationToken.None));

    [RelayCommand]
    private void StartSubmit(RoundRow round)
    {
        _round = round;
        Replies = round.Files.Where(f => f.Info.Label is "reply" or "appeal").ToList();
        Reply = Replies.LastOrDefault();
        LacksProof = round.Info.Files.All(f => f.Label != "proof");
        SubmitWithoutProof = false;
        Date = DateTime.Today;
        Open(CaseForm.Submit, $"Submit round {round.Info.RoundNo}");
    }

    [RelayCommand]
    private Task SaveSubmitAsync() => SaveAsync("Round submitted. It is now locked, and the reply is marked Final.", () =>
    {
        CheckNothingWaits();
        return engine.Api.SubmitRoundAsync(_round!.Info.Id, Day(), Reply!.Info.File.Id, SubmitWithoutProof, CancellationToken.None);
    });

    private void CheckNothingWaits()
    {
        if (engine.Versions.HeldCount > 0)
            throw new InvalidDataException("Some edits are still kept on this PC until the server answers. Submit once they are stored, so the right version is recorded.");
        if (engine.Queue.Items.Any(i => IsUnfinished(i) && i.Case?.CaseId == Details!.Info.Id))
            throw new InvalidDataException("Files for this case are still being filed. Submit once they are done, or they would be left out.");
    }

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
        IsStay = false;
        Open(CaseForm.DueDate, "New due date");
        await TryAsync(LoadPeopleAsync);
    }

    /// <summary>Hands a due date to someone else, who then gets its reminders.</summary>
    [RelayCommand]
    private Task GiveDueAsync(DueRow due)
    {
        _due = due;
        Open(CaseForm.Give, $"Who takes over: {due.Info.Title}");
        return TryAsync(LoadPeopleAsync);
    }

    [RelayCommand]
    private Task GiveCaseAsync()
    {
        _due = null;
        Open(CaseForm.Give, "Who takes over this case and its dates?");
        return TryAsync(LoadPeopleAsync);
    }

    [RelayCommand]
    private Task SaveGiveAsync()
    {
        var person = Person;
        return SaveAsync($"{person?.Name} takes over.", () => person is null ? throw new InvalidDataException("Choose a person.")
            : _due is { } due ? engine.Api.GiveDueDateAsync(due.Info.Id, person.Id, CancellationToken.None)
            : engine.Api.GiveCaseAsync(Details!.Info.Id, person.Id, CancellationToken.None));
    }

    private async Task LoadPeopleAsync()
    {
        People = await engine.Api.PeopleAsync(CancellationToken.None);
        Person = People.FirstOrDefault(p => p.Id == engine.Api.User?.Id);
    }

    [RelayCommand]
    private Task SaveDueDateAsync() => SaveAsync("Due date added.", () =>
        engine.Api.AddDueDateAsync(Details!.Info.Id, null, IsStay && Reason.Trim().Length == 0 ? "Stay of recovery ends" : Reason.Trim(), Day(),
            Person?.Id ?? throw new InvalidDataException("Choose who is responsible."), CancellationToken.None, IsStay ? "stay" : "other"));

    [RelayCommand]
    private void AddHearing()
    {
        (Date, Time) = (null, null);
        // The same place and people as last time, which is usually right.
        var last = Timeline.OfType<HearingRow>().FirstOrDefault()?.Info;
        (Place, Officer, Attendees) = (last?.Place ?? "", last?.Officer ?? "", last?.Attendees ?? "");
        Open(CaseForm.Hearing, "New hearing");
    }

    [RelayCommand]
    private Task SaveHearingAsync() => SaveAsync("Hearing added.", () =>
        engine.Api.AddHearingAsync(Details!.Info.Id, new NewHearing(Moment(), Text(Place), Text(Officer), Text(Attendees)), CancellationToken.None));

    [RelayCommand]
    private void EditHearing(HearingRow hearing)
    {
        _hearing = hearing;
        AsksHearingDate = hearing.Info.Result is null;
        (Date, Time) = (hearing.Info.StartsAt.Date, hearing.Info.StartsAt.TimeOfDay);
        (Place, Officer, Attendees) = (hearing.Info.Place ?? "", hearing.Info.Officer ?? "", hearing.Info.Attendees ?? "");
        Open(CaseForm.HearingDetails, $"Change hearing {hearing.Info.HearingNo}");
    }

    [RelayCommand]
    private Task SaveHearingDetailsAsync() => SaveAsync("Hearing changed.", () => engine.Api.UpdateHearingAsync(_hearing!.Info.Id, AsksHearingDate ? Moment() : null, Text(Place), Text(Officer), Text(Attendees), CancellationToken.None));

    [RelayCommand]
    private void RecordResult(HearingRow hearing)
    {
        _hearing = hearing;
        (Result, Notes, Date, Time) = (null, "", null, hearing.Info.StartsAt.TimeOfDay);
        Open(CaseForm.HearingResult, $"What happened at hearing {hearing.Info.HearingNo}?");
    }

    [RelayCommand]
    private Task SaveResultAsync() => SaveAsync("Result recorded.", () => engine.Api.SetHearingResultAsync(_hearing!.Info.Id,
        Result?.Key ?? throw new InvalidDataException("Choose what happened."), Text(Notes), IsAdjourned ? Moment() : null, AsksDocuments ? Day() : null, CancellationToken.None));

    [RelayCommand]
    private void StartSubmitPapers(HearingRow hearing)
    {
        _hearing = hearing;
        Date = hearing.Info.StartsAt.Date;
        Open(CaseForm.SubmitPapers, $"Submit the papers of hearing {hearing.Info.HearingNo}");
    }

    [RelayCommand]
    private Task SavePapersAsync() => SaveAsync("Papers submitted. They are now locked.", () =>
    {
        CheckNothingWaits();
        return engine.Api.SubmitHearingAsync(_hearing!.Info.Id, Day(), CancellationToken.None);
    });

    [RelayCommand]
    private void AddOrder()
    {
        (OrderNo, Amount, OrderDate, ReceivedOn, OrderResult, RoundDue) = ("", "", null, DateTime.Today, null, null);
        OrderFiles = OtherFiles.Concat(Rounds.SelectMany(r => r.Files)).OrderByDescending(f => f.Info.Label == "order").ToList();
        OrderFile = OrderFiles.LastOrDefault(f => f.Info.Label == "order" && Timeline.OfType<OrderRow>().All(o => o.Info.FileId != f.Info.File.Id));
        PicksAreAnnexes = false;
        IsNewOrder = true;
        PrepareNewFiles("Order");
        Open(CaseForm.Order, "Record an order");
    }

    [RelayCommand]
    private void EditOrder(OrderRow order)
    {
        _order = order;
        var info = order.Info;
        (OrderNo, Amount) = (info.OrderNo, info.Amount?.ToString("0.##", CultureInfo.CurrentCulture) ?? "");
        (OrderDate, ReceivedOn) = (info.OrderDate.ToDateTime(TimeOnly.MinValue), info.ReceivedOn.ToDateTime(TimeOnly.MinValue));
        OrderResult = OrderResults.First(r => r.Key == info.Result);
        IsNewOrder = false;
        Open(CaseForm.Order, $"Change order {info.OrderNo}");
    }

    [RelayCommand]
    private void AskRemoveHearing(HearingRow hearing)
    {
        (_hearing, _order) = (hearing, null);
        RemoveText = $"Hearing {hearing.Info.HearingNo} on {hearing.When} was a mistake? If an earlier hearing was adjourned to it, that one asks for its result again.";
        Open(CaseForm.Remove, $"Remove hearing {hearing.Info.HearingNo}");
    }

    [RelayCommand]
    private void AskRemoveOrder(OrderRow order)
    {
        (_hearing, _order) = (null, order);
        RemoveText = $"Order {order.Info.OrderNo} was recorded by mistake? Its reminders go too. Its file stays in the case.";
        Open(CaseForm.Remove, $"Remove order {order.Info.OrderNo}");
    }

    [RelayCommand]
    private Task ConfirmRemoveAsync() => SaveAsync(_hearing is not null ? "Hearing removed." : "Order removed.", () =>
        _hearing is not null ? engine.Api.RemoveHearingAsync(_hearing.Info.Id, CancellationToken.None) : engine.Api.RemoveOrderAsync(_order!.Info.Id, CancellationToken.None));

    [ObservableProperty] public partial DateTime? RoundDue { get; set; }

    [RelayCommand]
    private Task SaveOrderAsync() => SaveAsync(IsNewOrder ? "Order recorded." : "Order changed.", async () =>
    {
        if (IsNewOrder)
        {
            if (NewAnnexes.Count > 1) throw new InvalidDataException("Choose one file for the order. Other papers can be added to the case afterwards.");
            CheckNewFiles();
        }
        decimal? amount = null;
        if (Amount.Trim().Length > 0)
            amount = decimal.TryParse(Amount, NumberStyles.Number, CultureInfo.CurrentCulture, out var number) ? number : throw new InvalidDataException("Enter the amount as a number.");
        var order = new NewOrder(OrderNo.Trim(), Day(OrderDate, "the order date"), Day(ReceivedOn, "the date received"),
            OrderResult?.Key ?? throw new InvalidDataException("Choose the result."), amount, NewAnnexes.Count > 0 ? null : OrderFile?.Info.File.Id,
            AsksRoundDue ? Day(RoundDue, "the reply due date for the original case") : null);
        if (!IsNewOrder)
        {
            await engine.Api.UpdateOrderAsync(_order!.Info.Id, order, CancellationToken.None);
            return;
        }
        var id = await engine.Api.AddOrderAsync(Details!.Info.Id, order, CancellationToken.None);
        FileNew(new CaseLink("order") { CaseId = Details!.Info.Id, OrderId = id });
    });

    [RelayCommand]
    private void ChooseStep(OrderRow order)
    {
        _order = order;
        (Step, Date) = (null, null);
        Open(CaseForm.NextStep, $"Next step for order {order.Info.OrderNo}");
    }

    [RelayCommand]
    private Task SaveStepAsync() => SaveAsync("Next step saved.", () => engine.Api.SetNextStepAsync(_order!.Info.Id,
        Step?.Key ?? throw new InvalidDataException("Choose the next step."), AsksStepDate ? Day() : null, CancellationToken.None));

    [RelayCommand]
    private void StartAppeal(OrderRow order)
    {
        _order = order;
        var info = Details!.Info;
        (NewTitle, NewCode, NewReference, Forum, Date) = ($"Appeal: {info.Title}", $"{info.ShortCode}-A", "", "", null);
        // The case's own files are offered first, because most appeals use them again.
        Picks = Rounds.SelectMany(r => r.Files).Concat(OtherFiles).Where(f => f.Info.File.Id != order.Info.FileId).Select(f => new PickRow(f.Info.File)).ToList();
        Open(CaseForm.Appeal, $"Appeal order {order.Info.OrderNo}");
    }

    [RelayCommand]
    private Task SaveAppealAsync() => SaveAsync("Appeal opened as a case of its own.", async () =>
    {
        var id = await engine.Api.AppealAsync(_order!.Info.Id, new NewAppeal(NewTitle.Trim(), NewCode.Trim(), Forum.Trim(), Text(NewReference), Day(),
            Picks.Where(p => p.IsPicked).Select(p => p.File.Id).ToList()), CancellationToken.None);
        await LoadAsync();
        await ShowAsync(id);
    });

    [RelayCommand]
    private Task OpenOrderAsync(OrderRow order) => OpenAsync(order.File!.File.RelativePath, null);

    [RelayCommand]
    private Task ShowAppealAsync(OrderRow order) => ShowAsync(order.Info.AppealCaseId!.Value);

    [RelayCommand]
    private Task ShowChainAsync(ChainRow row) => ShowAsync(row.Info.Id);

    private string Moment() => $"{Day():yyyy-MM-dd} {Time ?? throw new InvalidDataException("Choose a time."):hh\\:mm}";

    private static DateOnly Day(DateTime? date, string what) => DateOnly.FromDateTime(date ?? throw new InvalidDataException($"Enter {what}."));

    private DateOnly Day() => DateOnly.FromDateTime(Date ?? throw new InvalidDataException("Choose a date."));

    private static string? Text(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Saves, closes the form and shows the result. When it fails, the form stays as it is.</summary>
    private async Task SaveAsync(string? done, Func<Task> action)
    {
        Done = null;
        var (closed, shown) = (IsClosed && done != "Case reopened.", _shown);
        if (!await TryAsync(action)) return;
        Form = CaseForm.None;
        await LoadAsync();
        Done = closed && !IsClosed && shown == _shown ? $"{done} This opened the case again." : done;
    }

    private Task TryDoneAsync(Func<Task<string>> action)
    {
        Done = null;
        return TryAsync(async () => Done = await action());
    }
}
