using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileVault.Core;

namespace FileVault.ViewModels;

public sealed record WatchedRow(string Path, FoldersViewModel Owner);

/// <summary>Chooses the vault and the watched folders for this PC.</summary>
public partial class FoldersViewModel : ViewModelBase
{
    private readonly FolderSettings _start;
    private readonly Func<FolderSettings, bool, string?> _save;

    public FoldersViewModel(VaultEngine engine) : this(engine.Folders, engine.SaveFolders) { }

    /// <summary>The first screen on a new PC, before anything runs.</summary>
    public FoldersViewModel(string ownFolder) : this(FolderSettings.Suggested, (folders, _) => { FolderSettings.SaveFirst(ownFolder, folders); return null; }) => IsFirst = true;

    private FoldersViewModel(FolderSettings start, Func<FolderSettings, bool, string?> save)
    {
        (_start, _save) = (start, save);
        Show(start);
    }

    public bool IsFirst { get; }
    public string Heading => IsFirst ? "Choose your folders" : "Folders on this PC";
    public string SaveText => IsFirst ? "Save and start" : "Save and restart Fincubed Vault";
    public static bool HasTestFolders => FolderSettings.Test is not null;

    public event Action? RestartRequested;

    public ObservableCollection<WatchedRow> Watched { get; } = [];

    [ObservableProperty]
    public partial string Vault { get; set; } = "";

    /// <summary>Asked when filed documents are not in the new vault.</summary>
    [ObservableProperty]
    public partial string? Question { get; set; }

    partial void OnVaultChanged(string value) => Question = null;

    public void AddWatched(string folder)
    {
        if (!Watched.Any(w => w.Path.Equals(folder, StringComparison.OrdinalIgnoreCase))) Watched.Add(new WatchedRow(folder, this));
    }

    [RelayCommand]
    private void Remove(WatchedRow row) => Watched.Remove(row);

    [RelayCommand]
    private void Undo() => Show(_start);

    /// <summary>Only offered on a PC used for development.</summary>
    [RelayCommand]
    private void UseTest() => Show(FolderSettings.Test!);

    [RelayCommand]
    private void Save() => Save(agreed: false);

    [RelayCommand]
    private void Agree() => Save(agreed: true);

    private void Save(bool agreed)
    {
        (Error, Question) = (null, null);
        try
        {
            Question = _save(new FolderSettings(Vault, Watched.Select(w => w.Path).ToList()), agreed);
            if (Question is null) RestartRequested?.Invoke();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = error.Message;
        }
    }

    private void Show(FolderSettings folders)
    {
        Vault = folders.Vault;
        Watched.Clear();
        foreach (var folder in folders.Watched) AddWatched(folder);
        (Error, Question) = (null, null);
    }
}
