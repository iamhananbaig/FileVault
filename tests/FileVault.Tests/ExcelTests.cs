using System.Diagnostics;
using System.Runtime.InteropServices;
using FileVault.Core;
using FileVault.Windows;

namespace FileVault.Tests;

/// <summary>Drives the real Excel on this PC. The tests share a class so they never overlap.</summary>
[Trait("Needs", "Excel")]
public class ExcelTests
{
    private readonly TestVault _vault = new();

    [Theory]
    [InlineData(".xlsx", 51)]
    [InlineData(".xlsm", 52)]
    [InlineData(".xls", 56)]
    public async Task Takes_one_version_per_changed_close(string extension, int format)
    {
        var book = Path.Combine(_vault.Paths.Vault, "Book1" + extension);
        using var excel = new TestExcel();
        excel.Create(book, format, 100);
        _vault.Register(book);
        await using var running = _vault.Watch();
        var service = running.Item;
        var asked = new List<int>();
        service.Stored += version => asked.Add(version.Number);
        await TestVault.Until(() => service.Files is [{ State: WatchState.Closed, Version: 1 }], "version 1");

        // Several saves in one sitting, with time for a wrong version to appear between them.
        excel.Open(book);
        foreach (var value in new[] { 110, 120, 150 })
        {
            excel.Set(value);
            excel.Save();
            await TestVault.Quiet();
            Assert.Single(_vault.History(book));
        }
        Assert.Equal(WatchState.Open, service.Files.Single().State);
        excel.Close();
        await TestVault.Until(() => _vault.History(book).Length == 2, "version 2");

        // Closing without a change.
        excel.Open(book);
        await TestVault.Quiet();
        excel.Close();
        await TestVault.Quiet();
        Assert.Equal(2, _vault.History(book).Length);

        Assert.Equal([2], asked);
        await running.DisposeAsync();
        var name = Path.GetFileName(book);
        Assert.Equal(3, await _vault.NewHistory().RestoreAsync(name, _vault.Registry.Version(name, 1), default));
        Assert.Equal(100, excel.Read(book));
        Assert.Equal(100, excel.Read(_vault.History(book)[0]));
        Assert.Equal(150, excel.Read(_vault.History(book)[1]));
    }

    [Fact]
    public async Task An_Excel_crash_still_gives_the_last_saved_content()
    {
        var book = Path.Combine(_vault.Paths.Vault, "Book1.xlsx");
        using (var excel = new TestExcel())
        {
            excel.Create(book, 51, 100);
        _vault.Register(book);
            await using var running = _vault.Watch();
        var service = running.Item;
        var asked = new List<int>();
        service.Stored += version => asked.Add(version.Number);
        await TestVault.Until(() => service.Files is [{ State: WatchState.Closed, Version: 1 }], "version 1");
            excel.Open(book);
            excel.Set(90);
            excel.Save();
            excel.Set(1);
            await TestVault.Until(() => service.Files[0].State == WatchState.Open, "open");
            excel.Crash();
            await TestVault.Until(() => _vault.History(book).Length == 2, "version 2");
        }
        using var reader = new TestExcel();
        Assert.Equal(90, reader.Read(_vault.History(book)[1]));
    }

    [Fact]
    public async Task Speed_tests_give_results()
    {
        var share = await new ShareSpeedProbe(_vault.Paths, _vault.Writer).MeasureAsync(default);
        Assert.Equal(["test-write", "test-read"], share.Select(s => s.Operation));
        Assert.All(share, s => Assert.Equal(16 * 1024 * 1024, s.Bytes));

        var probe = new ExcelSpeedProbe(_vault.Paths, _vault.Writer);
        IReadOnlyList<SpeedSample> excel = [];
        // Excel from the test before may take a moment to go, and the probe skips while it is there.
        for (var i = 0; i < 20 && excel.Count == 0; i++)
        {
            excel = await probe.MeasureAsync(default);
            if (excel.Count == 0) await Task.Delay(1000);
        }
        Assert.Equal(["excel-open", "excel-save"], excel.Select(s => s.Operation));
        Assert.All(excel, s => Assert.True(s.Elapsed > TimeSpan.Zero && s.Bytes > 0));
    }

    private sealed class TestExcel : IDisposable
    {
        private readonly dynamic _app = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application")!)!;
        private readonly int _process;
        private dynamic? _book;
        private bool _crashed;

        public TestExcel()
        {
            _app.DisplayAlerts = false;
            GetWindowThreadProcessId((nint)(int)_app.Hwnd, out _process);
        }

        public void Create(string path, int format, double value)
        {
            _book = _app.Workbooks.Add();
            Set(value);
            _book.SaveAs(path, format);
            Close();
        }

        public void Open(string path) => _book = _app.Workbooks.Open(path);
        public void Set(double value) => _book!.Worksheets[1].Range["A1"].Value2 = value;
        public void Save() => _book!.Save();
        public void Close() { _book!.Close(false); _book = null; }

        public double Read(string path)
        {
            _book = _app.Workbooks.Open(path, 0, true);
            var value = (double)_book.Worksheets[1].Range["A1"].Value2;
            Close();
            return value;
        }

        /// <summary>Ends only the Excel this test started.</summary>
        public void Crash()
        {
            _crashed = true;
            using var process = Process.GetProcessById(_process);
            process.Kill();
            process.WaitForExit();
        }

        public void Dispose()
        {
            if (!_crashed) _app.Quit();
            _book = null;
            Marshal.FinalReleaseComObject(_app);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(nint window, out int process);
    }
}
