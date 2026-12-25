using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record NoticeRow(string Title, string? Details, string? Badge, bool IsLate);

/// <summary>Due dates to remember, and Final files that were changed (C2, C5).</summary>
public partial class NoticesViewModel(ApiClient api, Notices notices) : ViewModelBase
{
    public event Action? Closed;

    public IReadOnlyList<NoticeRow> Rows { get; } =
    [
        .. notices.Alerts.Select(a => new NoticeRow("A Final file was changed", a.Message, null, false)),
        .. notices.Reminders.Select(r => (r.DueDate, Due: new DueText(r.DueDate.DueOn))).Select(r => new NoticeRow(r.DueDate.Title, $"{r.DueDate.About} · {r.Due.Day}", r.Due.Text, r.Due.IsLate)),
    ];

    /// <summary>If this cannot be saved, the same notices come back later, which is harmless.</summary>
    [RelayCommand]
    private async Task CloseAsync()
    {
        Closed?.Invoke();
        await TryAsync(() => api.NoticesSeenAsync(notices, CancellationToken.None));
    }
}
