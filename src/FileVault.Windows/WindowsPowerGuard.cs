using System.Runtime.InteropServices;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>Keeps the PC awake while the nightly backup runs. The screen can still lock.</summary>
public sealed partial class WindowsPowerGuard : IPowerGuard
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

    public IDisposable StayAwake() => new Hold();

    /// <summary>Windows ties the request to a thread, so one thread holds it until the end.</summary>
    private sealed class Hold : IDisposable
    {
        private readonly ManualResetEventSlim _done = new();

        public Hold() => new Thread(() =>
        {
            SetThreadExecutionState(Continuous | SystemRequired);
            _done.Wait();
            SetThreadExecutionState(Continuous);
        }) { IsBackground = true, Name = "Stay awake" }.Start();

        public void Dispose() => _done.Set();
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
