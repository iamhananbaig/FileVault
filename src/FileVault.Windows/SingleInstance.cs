using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileVault.Windows;

/// <summary>Starting File Vault again shows the copy that is already running, which may be hidden in the tray.</summary>
[SupportedOSPlatform("windows")]
public sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _show;
    private readonly RegisteredWaitHandle _waiting;

    private SingleInstance(EventWaitHandle show)
    {
        _show = show;
        _waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => ShowRequested?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Raised on a background thread.</summary>
    public event Action? ShowRequested;

    /// <summary>Returns null when another copy is running for this user. That copy has then been asked to show itself.</summary>
    public static SingleInstance? Start(string name)
    {
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}", out var isFirst);
        if (isFirst) return new SingleInstance(show);
        AllowSetForegroundWindow(-1); // Windows otherwise only lets the program being used come to the front.
        show.Set();
        show.Dispose();
        return null;
    }

    public void Dispose()
    {
        _waiting.Unregister(null);
        _show.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
