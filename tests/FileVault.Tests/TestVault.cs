using System.Diagnostics;
using FileVault.Core;
using FileVault.Windows;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace FileVault.Tests;

/// <summary>A new folder under D:\samba\_Tests for each test. Nothing is deleted afterwards.</summary>
public sealed class TestVault
{
    public static readonly TrialOptions Fast = new()
    {
        Poll = TimeSpan.FromMilliseconds(100),
        Settle = TimeSpan.FromMilliseconds(600),
        Discover = TimeSpan.FromMilliseconds(500),
        FirstRetry = TimeSpan.FromMilliseconds(300),
    };

    public TestVault()
    {
        var folder = Path.Combine(VaultPaths.TestFolder, "_Tests", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(folder);
        Paths = new VaultPaths(folder);
        Writer = new GuardedWriter(Paths);
        Journal = new VersionJournal(Paths, Writer);
        Versioner = new Versioner(Paths, Writer, Journal, TimeProvider.System);
    }

    public VaultPaths Paths { get; }
    public GuardedWriter Writer { get; }
    public VersionJournal Journal { get; }
    public Versioner Versioner { get; }

    public string Write(string name, string text)
    {
        var path = Path.Combine(Paths.Root, name);
        File.WriteAllText(path, text);
        return path;
    }

    public string[] History(string workbook)
    {
        var folder = Paths.HistoryFolder(workbook);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder).Where(f => !f.EndsWith(GuardedWriter.PartialSuffix)).Order().ToArray() : [];
    }

    public TrialService StartService()
    {
        var service = new TrialService(Paths, new ExcelWorkbookProbe(), _ => [], Fast, TimeProvider.System);
        service.Start();
        return service;
    }

    public static async Task Until(Func<bool> condition, string what, int seconds = 20)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed.TotalSeconds > seconds) Assert.Fail($"Timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    /// <summary>Long enough for a wrong extra version to appear.</summary>
    public static Task Quiet() => Task.Delay(2000);
}
