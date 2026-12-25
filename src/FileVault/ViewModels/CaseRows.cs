using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FileVault.Core;

namespace FileVault.ViewModels;

/// <summary>A file in a case can be any of these.</summary>
public sealed record LabelChoice(string Key, string Name)
{
    public static readonly IReadOnlyList<LabelChoice> All =
    [
        new("notice", "Notice"), new("working", "Working"), new("reply", "Reply"), new("proof", "Proof of submission"),
        new("extension", "Extension letter"), new("appeal", "Appeal"), new("hearing paper", "Hearing paper"), new("order", "Order"), new("stay", "Stay order"), new("other", "Other paper"),
    ];

    public static string NameOf(string key) => All.FirstOrDefault(l => l.Key == key)?.Name ?? key;
}

public sealed record RoundChoice(long? Id, string Name);

/// <summary>Says when something is due in words, and how urgent it is.</summary>
public sealed record DueText(DateOnly Date)
{
    private int Days => Date.DayNumber - DateOnly.FromDateTime(DateTime.Today).DayNumber;
    public bool IsLate => Days < 0;
    public bool IsSoon => Days is >= 0 and <= 7;
    public string Text => Days switch
    {
        < -1 => $"{-Days} days late",
        -1 => "1 day late",
        0 => "Due today",
        1 => "Due tomorrow",
        <= 30 => $"Due in {Days} days",
        _ => $"Due {Date:d MMM yyyy}",
    };
    public string Day => Date.ToString("d MMM yyyy");
}

public sealed record CaseRow(CaseInfo Info)
{
    public string Details => string.Join(" · ", new[] { Info.ShortCode, Info.Authority, Info.TaxType, Info.TaxPeriod, Info.Forum, Info.ReferenceNo }.Where(t => !string.IsNullOrWhiteSpace(t)));
    public DueText? Due => Info.NextDueOn is { } date ? new DueText(date) : null;
}

public sealed record DueRow(DueDateInfo Info, CasesViewModel Owner)
{
    public DueText Due => new(Info.DueOn);
    public string Who => string.Join(" · ", new[] { Info.About, Info.AssignedName }.Where(t => t is not null));
    public string? Extended => Info.OriginalDueOn == Info.DueOn ? null : $"Was {Info.OriginalDueOn:d MMM yyyy}. {Info.ChangeReason}";
    /// <summary>A hearing ends by its result, and an order by its next step.</summary>
    public bool CanChange => !Info.IsDone && Owner.CanManage && Info.Kind is not ("hearing" or "next step");
    public bool CanGive => !Info.IsDone && Owner.CanManage;
    public bool HasCase => Info.CaseId is not null;
}

/// <summary>The round or hearing that papers are in. Both can have annexes, and both are locked once submitted.</summary>
public sealed record CasePlace(string Path, long? RoundId, long? HearingId, string Name, bool IsLocked, IReadOnlyList<AnnexInfo> Annexes);

public sealed record AnnexRow(AnnexInfo Info, CasePlace Place, bool CanChange, CasesViewModel Owner)
{
    public string Title => $"Annex {Info.Letter}: {Info.Title}";
    public string FileName => Path.GetFileName(Info.File.RelativePath);
    public string? Sent => Info.SubmittedVersion is { } version ? $"Version {version.VersionNo} was submitted" : null;
}

/// <param name="Sent">The version that was submitted, if any.</param>
public sealed record CaseFileRow(CaseFileInfo Info, CasePlace? Place, VersionInfo? Sent, bool CanManage, CasesViewModel Owner)
{
    private bool IsOpen => Place is not { IsLocked: true };
    public string Label => LabelChoice.NameOf(Info.Label);
    public string Name => Path.GetFileName(Info.File.RelativePath);
    public string? SentText => Sent is { } version ? $"Version {version.VersionNo} was submitted" : null;
    public IReadOnlyList<AnnexRow> Annexes => Place?.Annexes.Where(a => a.ParentFileId == Info.File.Id).Select(a => new AnnexRow(a, Place, CanManage && IsOpen, Owner)).ToList() ?? [];
    public bool CanAnnex => CanManage && IsOpen && Place is not null && Info.Label is ("reply" or "notice" or "appeal" or "hearing paper");
    public bool IsReply => CanManage && Info.Label == "reply";
    public bool CanMove => CanManage && Place?.HearingId is null && (IsOpen || (Sent is null && Annexes.Count == 0));
    public bool CanRemove => CanManage && IsOpen && Annexes.Count == 0;
}

public sealed record RoundRow(RoundInfo Info, DueRow? Due, bool CanManage, bool MaySubmit, CasesViewModel Owner)
{
    private CasePlace Place => new($"rounds/{Info.Id}", Info.Id, null, $"round {Info.RoundNo}", !IsOpen, Info.Annexes);
    public string Title => Info.Kind switch { "appeal" => $"Round {Info.RoundNo}: the appeal", "sent back" => $"Round {Info.RoundNo}: sent back by the appeal order", _ => $"Round {Info.RoundNo}" };
    public bool IsOpen => Info.SubmittedOn is null;
    public string Status => Info.SubmittedOn is { } date ? $"Submitted {date:d MMM yyyy}" : Info.Kind == "appeal" ? "Appeal due" : "Reply due";
    public string Details => string.Join(" · ", new[] { Info.NoticeNo is { Length: > 0 } no ? $"Notice {no}" : null, $"{(Info.Kind == "notice" ? "received" : "order received")} {Info.ReceivedOn:d MMM yyyy}" }.Where(t => t is not null));
    public IReadOnlyList<CaseFileRow> Files => Info.Files.Select(f => new CaseFileRow(f, Place, f.File.Id == Info.ReplyFileId ? Info.ReplyVersion : null, CanManage, Owner)).ToList();
    public IReadOnlyList<CaseFileInfo> Replies => Info.Files.Where(f => f.Label is "reply" or "appeal").ToList();
    public bool HasReply => Replies.Count > 0;
    public bool CanAdd => CanManage && IsOpen;
    /// <summary>Proof often arrives after the round was submitted. Nothing else can be added then.</summary>
    public bool CanAddProof => CanManage && !IsOpen;
    public bool CanSubmit => MaySubmit && IsOpen && HasReply;
}

/// <summary>A vault file offered in the "add files" form.</summary>
public partial class PickRow(FileInfoRow file) : ObservableObject
{
    public FileInfoRow File { get; } = file;
    public string Name => Path.GetFileName(File.RelativePath);
    public string Folder => Path.GetDirectoryName(File.RelativePath)!.Replace('\\', '/');

    [ObservableProperty]
    public partial bool IsPicked { get; set; }
}

/// <summary>A new file being added as an annex. The title becomes its subject.</summary>
public partial class NewAnnexRow(string path, CasesViewModel owner) : ObservableObject
{
    public CasesViewModel Owner { get; } = owner;
    public string Path { get; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);

    [ObservableProperty]
    public partial string Title { get; set; } = System.IO.Path.GetFileNameWithoutExtension(path).Replace('_', ' ');
}

public sealed record TypeChoice(long Id, string Department, string Name)
{
    public string Text => $"{Department}: {Name}";
}

public sealed record HearingRow(HearingInfo Info, bool CanManage, bool MaySubmit, CasesViewModel Owner)
{
    private CasePlace Place => new($"hearings/{Info.Id}", null, Info.Id, $"hearing {Info.HearingNo}", Info.SubmittedOn is not null, Info.Annexes);
    public string Title => $"Hearing {Info.HearingNo}";
    public string When => Info.StartsAt.ToString("dddd d MMM yyyy, HH:mm");
    public string Details => string.Join(" · ", new[] { Info.Place, Info.Officer, string.IsNullOrWhiteSpace(Info.Attendees) ? null : $"attending: {Info.Attendees}" }.Where(t => !string.IsNullOrWhiteSpace(t)));
    public bool NeedsResult => Info.Result is null && Info.StartsAt.Date < DateTime.Today;
    public bool IsDone => Info.Result is not null;
    public string Status => Info.Result switch
    {
        null => NeedsResult ? "Result needed" : "Fixed",
        "adjourned" => $"Adjourned to {Info.NextStartsAt:d MMM yyyy}",
        "documents" => "Documents asked for",
        _ => "Order awaited",
    };
    public string? Papers => Info.SubmittedOn is { } date ? $"Papers submitted {date:d MMM yyyy}" : null;
    public IReadOnlyList<CaseFileRow> Files => Info.Files.Select(f => new CaseFileRow(f, Place, f.SubmittedVersion, CanManage, Owner)).ToList();
    public bool CanRecord => CanManage && Info.Result is null;
    public bool CanRemove => CanManage && Info.Result != "adjourned" && Info.Files.Count == 0;
    public bool CanAdd => CanManage && Info.SubmittedOn is null;
    public bool CanSubmit => MaySubmit && Info.SubmittedOn is null && Info.Files.Count > 0;
}

public sealed record OrderRow(OrderInfo Info, CaseFileInfo? File, bool CanManage, CasesViewModel Owner)
{
    public string Title => $"Order {Info.OrderNo}";
    public string Result => Name(Info.Result);
    public bool IsForUs => Info.Result == "for us";
    public bool IsAgainstUs => Info.Result == "against us";
    public string Details => string.Join(" · ", new[] { $"dated {Info.OrderDate:d MMM yyyy}", $"received {Info.ReceivedOn:d MMM yyyy}", Info.Amount is { } amount ? $"demand Rs {amount:N0}" : null }.Where(t => t is not null));
    public string? Step => Info.AppealCaseId is not null ? "Appealed" : Info.NextStep switch { "pay" => "Next step: pay", "appeal" => "Next step: appeal", "close" => "Next step: close the case", _ => null };
    public bool HasFile => File is not null;
    public bool HasAppeal => Info.AppealCaseId is not null;
    public bool CanChoose => CanManage && !HasAppeal && (Info.NeedsNextStep || Info.NextStep is not null);
    public bool CanRemove => CanManage && !HasAppeal;
    public bool CanAppeal => CanManage && !HasAppeal && Info.Result != "for us";

    public static string Name(string result) => result switch { "for us" => "For us", "partly" => "Partly for us", "against us" => "Against us", _ => "Sent back" };
}

public sealed record ChainRow(ChainInfo Info, bool IsShown, CasesViewModel Owner)
{
    public string Text => Info.Depth == 0 ? $"{Info.ShortCode}: {Info.Title}" : $"↳ {Info.ShortCode}: {Info.Title}";
    public bool CanOpen => !IsShown;
}

public sealed record Choice(string Key, string Name);
