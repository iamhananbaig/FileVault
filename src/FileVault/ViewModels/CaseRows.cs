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
        new("extension", "Extension letter"), new("other", "Other paper"),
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
    public string Details => string.Join(" · ", new[] { Info.ShortCode, Info.Authority, Info.TaxType, Info.TaxPeriod, Info.ReferenceNo }.Where(t => !string.IsNullOrWhiteSpace(t)));
    public DueText? Due => Info.NextDueOn is { } date ? new DueText(date) : null;
}

public sealed record DueRow(DueDateInfo Info, CasesViewModel Owner)
{
    public DueText Due => new(Info.DueOn);
    public string Who => string.Join(" · ", new[] { Info.About, Info.AssignedName }.Where(t => t is not null));
    public string? Extended => Info.OriginalDueOn == Info.DueOn ? null : $"Was {Info.OriginalDueOn:d MMM yyyy}. {Info.ChangeReason}";
    public bool CanChange => !Info.IsDone && Owner.CanManage;
    public bool HasCase => Info.CaseId is not null;
}

public sealed record AnnexRow(AnnexInfo Info, RoundInfo Round, bool CanChange, CasesViewModel Owner)
{
    public string Title => $"Annex {Info.Letter}: {Info.Title}";
    public string FileName => Path.GetFileName(Info.File.RelativePath);
    public string? Sent => Info.SubmittedVersion is { } version ? $"Version {version.VersionNo} was submitted" : null;
}

public sealed record CaseFileRow(CaseFileInfo Info, RoundInfo? Round, bool CanManage, CasesViewModel Owner)
{
    private bool IsOpen => Round is not { SubmittedOn: not null };
    public string Label => LabelChoice.NameOf(Info.Label);
    public string Name => Path.GetFileName(Info.File.RelativePath);
    public VersionInfo? Sent => Round?.ReplyFileId == Info.File.Id ? Round.ReplyVersion : null;
    public string? SentText => Sent is { } version ? $"Version {version.VersionNo} was submitted" : null;
    public IReadOnlyList<AnnexRow> Annexes => Round?.Annexes.Where(a => a.ParentFileId == Info.File.Id).Select(a => new AnnexRow(a, Round, CanManage && IsOpen, Owner)).ToList() ?? [];
    public bool CanAnnex => CanManage && IsOpen && Round is not null && Info.Label is ("reply" or "notice");
    public bool IsReply => CanManage && Info.Label == "reply";
    public bool CanMove => CanManage && (IsOpen || (Sent is null && Annexes.Count == 0));
    public bool CanRemove => CanManage && IsOpen && Annexes.Count == 0;
}

public sealed record RoundRow(RoundInfo Info, DueRow? Due, bool CanManage, bool MaySubmit, CasesViewModel Owner)
{
    public string Title => $"Round {Info.RoundNo}";
    public bool IsOpen => Info.SubmittedOn is null;
    public string Status => Info.SubmittedOn is { } date ? $"Submitted {date:d MMM yyyy}" : "Reply due";
    public string Details => string.Join(" · ", new[] { Info.NoticeNo is { Length: > 0 } no ? $"Notice {no}" : null, $"received {Info.ReceivedOn:d MMM yyyy}" }.Where(t => t is not null));
    public IReadOnlyList<CaseFileRow> Files => Info.Files.Select(f => new CaseFileRow(f, Info, CanManage, Owner)).ToList();
    public IReadOnlyList<CaseFileInfo> Replies => Info.Files.Where(f => f.Label == "reply").ToList();
    public bool HasReply => Replies.Count > 0;
    public bool CanAdd => CanManage && IsOpen;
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
