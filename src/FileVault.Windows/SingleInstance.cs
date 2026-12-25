using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FileVault.Windows;

/// <summary>Starting Fincubed Vault again shows the copy that is already running, which may be hidden in the tray.</summary>
[SupportedOSPlatform("windows")]
public sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _show;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _waiting;

    private SingleInstance(EventWaitHandle show)
    {
        _show = show;
        _waiting = new Thread(() =>
        {
            while (WaitHandle.WaitAny([_show, _stop]) == 0) ShowRequested?.Invoke();
        }) { IsBackground = true, Name = "Second start" };
        _waiting.Start();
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

    /// <summary>The name is free when this returns, so a restart is not taken for a second copy.</summary>
    public void Dispose()
    {
        _stop.Set();
        _waiting.Join();
        _show.Dispose();
        _stop.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
