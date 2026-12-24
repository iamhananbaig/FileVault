using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using FileVault.Core;

namespace FileVault.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Runs one action at a time and shows any problem on the screen. Returns true if it worked.</summary>
    protected async Task<bool> TryAsync(Func<Task> action)
    {
        if (IsBusy) return false;
        IsBusy = true;
        Error = null;
        try
        {
            await action();
            return true;
        }
        catch (Exception error) when (error is ApiException or System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            Error = error.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
