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

/// <summary>An open case offered in the popup.</summary>
public sealed record CaseChoice(CaseInfo Info)
{
    public string Name => $"{Info.ShortCode}: {Info.Title}";
}

/// <summary>The popup for one file (F2). It also asks for the case when the type calls for one (T4, T5).</summary>
public partial class FilingViewModel : ViewModelBase
{
    private readonly VaultEngine _engine;
    private readonly string _path;
    private readonly long? _shownCase;

    /// <param name="shownCase">The case on the screen right now, which is the likely one.</param>
    public FilingViewModel(VaultEngine engine, string path, IReadOnlyList<DepartmentInfo> departments, long? shownCase = null)
    {
        _engine = engine;
        _path = path;
        _shownCase = shownCase;
        FileName = Path.GetFileName(path);
        Departments = departments.Where(d => d.IsActive).ToList();
    }

    public event Action? Closed;

    /// <summary>Closes the popup because its file was filed or dismissed somewhere else.</summary>
    public void CloseIfDone(IReadOnlyList<string> waiting)
    {
        if (!waiting.Contains(_path, StringComparer.OrdinalIgnoreCase)) Closed?.Invoke();
    }

    public string FileName { get; }
    public IReadOnlyList<DepartmentInfo> Departments { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial DepartmentInfo? Department { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DocumentTypeInfo> Types { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AsksForCase), nameof(IsNotice), nameof(ShowNewCase), nameof(ShowExisting), nameof(ShowNotice), nameof(ShowRound), nameof(SubjectHint))]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial DocumentTypeInfo? Type { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial DateTime? Date { get; set; } = DateTime.Today;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial string Subject { get; set; } = "";

    // The case. Exactly one of these three is chosen, and a Notice starts with none of them.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNewCase), nameof(ShowNotice), nameof(SubjectHint))]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial bool IsNewCase { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowExisting), nameof(ShowNotice), nameof(ShowRound), nameof(SubjectHint))]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial bool IsExistingCase { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FileCommand))]
    public partial bool IsNoCase { get; set; }

    [ObservableProperty] public partial IReadOnlyList<CaseChoice> Cases { get; set; } = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(FileCommand))] public partial CaseChoice? Case { get; set; }
    [ObservableProperty] public partial IReadOnlyList<RoundChoice> Rounds { get; set; } = [];
    [ObservableProperty] public partial RoundChoice? Round { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(FileCommand))] public partial string CaseTitle { get; set; } = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(FileCommand))] public partial string CaseCode { get; set; } = "";
    [ObservableProperty] public partial string Authority { get; set; } = "";
    [ObservableProperty] public partial string TaxType { get; set; } = "";
    [ObservableProperty] public partial string TaxPeriod { get; set; } = "";
    [ObservableProperty] public partial string Reference { get; set; } = "";
    [ObservableProperty] public partial string NoticeNo { get; set; } = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(FileCommand))] public partial DateTime? ReceivedOn { get; set; } = DateTime.Today;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(FileCommand))] public partial DateTime? DueOn { get; set; }

    /// <summary>What this type is called in a case, or null when it has nothing to do with cases.</summary>
    private string? Label => !new[] { Type?.Code, Type?.Name }.Any(t => t is not null) || _engine.Api.User?.Can(Permissions.ManageCases) != true ? null
        : new[] { "notice", "working", "reply", "proof", "appeal", "order", "stay" }.FirstOrDefault(l => Type!.Name.StartsWith(l, StringComparison.OrdinalIgnoreCase) || Type.Code.StartsWith(l, StringComparison.OrdinalIgnoreCase));

    public bool AsksForCase => Label is not null;
    public bool IsNotice => Label == "notice";
    public bool ShowNewCase => IsNotice && IsNewCase;
    public bool ShowExisting => AsksForCase && IsExistingCase;
    public bool ShowNotice => IsNotice && (IsNewCase || IsExistingCase);
    public bool ShowRound => ShowExisting && !IsNotice;
    private bool HasCase => ShowExisting || ShowNewCase;
    public string SubjectHint => HasCase ? "Optional. The case code is added for you." : "For example, PRA Notice";

    /// <summary>Loads the open cases while the popup is already usable.</summary>
    public async Task LoadCasesAsync()
    {
        try
        {
            Cases = (await _engine.Api.CasesAsync(null, openOnly: true, CancellationToken.None)).Select(c => new CaseChoice(c)).ToList();
            Case ??= Cases.FirstOrDefault(c => c.Info.Id == _shownCase);
        }
        catch (ApiException error)
        {
            Error = $"The cases could not be loaded. {error.Message}";
        }
    }

    partial void OnDepartmentChanged(DepartmentInfo? value)
    {
        Type = null;
        Types = value?.Types.Where(t => t.IsActive).ToList() ?? [];
    }

    partial void OnTypeChanged(DocumentTypeInfo? value)
    {
        IsNewCase = false;
        // A notice could be either, so the user must say. The others nearly always belong to a case.
        IsExistingCase = AsksForCase && !IsNotice;
        IsNoCase = false;
        OnCaseChanged(Case); // Which rounds can take it depends on the type.
    }

    partial void OnCaseChanged(CaseChoice? value)
    {
        // Newest first, so this suggests the latest open round.
        Rounds = [.. value?.Info.Rounds.Where(r => !r.IsSubmitted || Label == "proof").Select(r => new RoundChoice(r.Id, $"Round {r.RoundNo}{(r.IsSubmitted ? ", submitted" : "")}")) ?? [], new RoundChoice(null, "No round")];
        // An order or stay belongs to the case as a whole.
        Round = value is null ? null : Label is "order" or "stay" ? Rounds[^1] : Rounds[0];
    }

    private bool CanFile
    {
        get
        {
            if (Department is null || Type is null || Date is null) return false;
            if (!AsksForCase || IsNoCase) return Subject.Any(char.IsLetterOrDigit);
            if (ShowNotice && (ReceivedOn is null || DueOn is null)) return false;
            return ShowNewCase ? !string.IsNullOrWhiteSpace(CaseTitle) && CaseCode.Any(char.IsLetterOrDigit) : ShowExisting && Case is not null;
        }
    }

    private CaseLink? Link()
    {
        if (!HasCase) return null;
        return new CaseLink(Label!)
        {
            CaseId = ShowNewCase ? null : Case!.Info.Id,
            RoundId = ShowRound ? Round?.Id : null,
            NewCase = ShowNewCase ? new NewCase(CaseTitle.Trim(), CaseCode.Trim(), Text(Authority), Text(TaxType), Text(TaxPeriod), Text(Reference)) : null,
            NewRound = ShowNotice ? new NewRound(Text(NoticeNo), DateOnly.FromDateTime(ReceivedOn!.Value), DateOnly.FromDateTime(DueOn!.Value)) : null,
        };
    }

    private static string? Text(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    [RelayCommand(CanExecute = nameof(CanFile))]
    private void File()
    {
        try
        {
            _engine.File(_path, Type!.Id, DateOnly.FromDateTime(Date!.Value), Subject.Trim(), Link());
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
