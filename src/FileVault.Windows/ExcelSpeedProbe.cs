using System.Diagnostics;
using System.Runtime.InteropServices;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>Times a hidden Excel opening and saving a test workbook. Skipped while Excel is in use.</summary>
public sealed class ExcelSpeedProbe(VaultPaths paths, GuardedWriter writer) : ISpeedProbe
{
    private const int OpenXmlWorkbook = 51;
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);
    private Task<IReadOnlyList<SpeedSample>> _last = Task.FromResult<IReadOnlyList<SpeedSample>>([]);

    public string Name => "Excel speed test";

    public async Task<IReadOnlyList<SpeedSample>> MeasureAsync(CancellationToken cancel)
    {
        if (!_last.IsCompleted) throw new TimeoutException("The previous test has not finished.");
        if (IsExcelRunning()) return [];

        var done = new TaskCompletionSource<IReadOnlyList<SpeedSample>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(Measure()); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true, Name = "Excel speed test" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _last = done.Task;
        return await done.Task.WaitAsync(Limit, cancel);
    }

    private static bool IsExcelRunning()
    {
        var running = Process.GetProcessesByName("EXCEL");
        foreach (var process in running) process.Dispose();
        return running.Length > 0;
    }

    private IReadOnlyList<SpeedSample> Measure()
    {
        // Excel writes this file itself, so the path is checked by the guard first.
        var path = writer.Resolve(Path.Combine(paths.Probe, "excel-speed.xlsx"));
        writer.CreateDirectory(paths.Probe);

        var type = Type.GetTypeFromProgID("Excel.Application") ?? throw new InvalidOperationException("Excel is not installed.");
        dynamic excel = Activator.CreateInstance(type)!;
        dynamic? books = null;
        dynamic? book = null;
        try
        {
            excel.DisplayAlerts = false;
            books = excel.Workbooks;
            if (!File.Exists(path)) CreateWorkbook(books, path);

            var timer = Stopwatch.StartNew();
            book = books.Open(path);
            var open = timer.Elapsed;

            SetCell(book, "A1", DateTime.Now.ToString("O"));
            timer.Restart();
            book.Save();
            var save = timer.Elapsed;

            book.Close(false);
            Release(book);
            book = null;
            var size = new FileInfo(path).Length;
            return [new SpeedSample("excel-open", size, open), new SpeedSample("excel-save", size, save)];
        }
        finally
        {
            if (book is not null)
            {
                try { book.Close(false); } catch (COMException) { }
                Release(book);
            }
            Leave(excel, books);
        }
    }

    /// <summary>
    /// If someone opened a file during the test, Windows may have put it in this hidden Excel.
    /// Quitting would lose their work, so hand Excel over to them instead.
    /// </summary>
    private static void Leave(dynamic excel, dynamic? books)
    {
        try
        {
            if (books is not null && (int)books.Count > 0)
            {
                excel.DisplayAlerts = true;
                excel.Visible = true;
                excel.UserControl = true;
            }
            else
            {
                excel.Quit();
            }
        }
        finally
        {
            Release(books);
            Release(excel);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private static void CreateWorkbook(dynamic books, string path)
    {
        dynamic book = books.Add();
        try
        {
            var values = new object[20_000, 10];
            for (var row = 0; row < 20_000; row++)
                for (var column = 0; column < 10; column++)
                    values[row, column] = Random.Shared.NextDouble();
            dynamic sheet = book.Worksheets[1];
            dynamic range = sheet.Range["A2:J20001"];
            range.Value2 = values;
            Release(range);
            Release(sheet);
            book.SaveAs(path, OpenXmlWorkbook);
            book.Close(false);
        }
        finally
        {
            Release(book);
        }
    }

    private static void SetCell(dynamic book, string address, string value)
    {
        dynamic sheet = book.Worksheets[1];
        dynamic range = sheet.Range[address];
        range.Value2 = value;
        Release(range);
        Release(sheet);
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com);
    }
}
