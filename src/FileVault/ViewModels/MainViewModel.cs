using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record FileRow(string Name, string State, string Version);

public partial class MainViewModel : ViewModelBase
{
    private readonly TrialService? _trial;
    private readonly SynchronizationContext? _screen = SynchronizationContext.Current;
    private int _refreshWaiting;

    /// <summary>Used by the designer, and on systems without Excel.</summary>
    public MainViewModel() => Status = "The trial needs Windows and Excel.";

    public MainViewModel(TrialService trial)
    {
        _trial = trial;
        trial.Changed += RequestRefresh;
        Refresh();
    }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<FileRow> Files { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> Activity { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> Speeds { get; set; } = [];

    private void RequestRefresh()
    {
        // Many changes can arrive together, so queue only one refresh at a time.
        if (Interlocked.Exchange(ref _refreshWaiting, 1) == 1) return;
        if (_screen is null) Refresh();
        else _screen.Post(_ => Refresh(), null);
    }

    private void Refresh()
    {
        Interlocked.Exchange(ref _refreshWaiting, 0);
        Status = _trial!.Status;
        Files = _trial.Files.Select(f => new FileRow(f.Name, Describe(f.State), f.Version == 0 ? "None yet" : $"Version {f.Version}")).ToList();
        Activity = _trial.Logs?.Activity.Recent ?? [];
        Speeds = _trial.Logs?.Speeds.Recent ?? [];
    }

    private static string Describe(WatchState state) => state switch
    {
        WatchState.Open => "Open in Excel",
        WatchState.Storing => "Storing version",
        WatchState.Retrying => "Waiting to retry",
        WatchState.Missing => "Not found",
        _ => "Closed",
    };
}
