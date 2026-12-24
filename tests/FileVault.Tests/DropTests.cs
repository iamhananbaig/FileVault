using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using FileVault.Core;
using FileVault.Windows;

namespace FileVault.Tests;

public class DropTests
{
    private readonly TestVault _vault = new();
    private readonly ShiftedTime _time = new();

    private DownloadWatcher Watcher() => new(_vault.Paths, _vault.Writer, _vault.Probe, TestVault.Fast.Poll, _time);

    private static DroppedFile Attachment(string name, string text) => new(name, null, stream => stream.Write(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void An_attachment_is_saved_in_downloads_and_asked_about()
    {
        var watcher = Watcher();
        var found = new List<string>();
        watcher.Found += found.Add;
        Assert.Null(watcher.Accept([Attachment("Notice.xlsx", "one"), Attachment("Notice.xlsx", "two")]));
        Assert.Equal(["Notice.xlsx", "Notice (2).xlsx"], found.Select(Path.GetFileName));
        Assert.Equal(["one", "two"], found.Select(File.ReadAllText));
        Assert.All(found, path => Assert.Equal(_vault.Paths.Downloads, Path.GetDirectoryName(path)));
    }

    [Theory]
    [InlineData(@"..\..\..\evil.xlsx", "evil.xlsx")]
    [InlineData(@"C:\Windows\evil.pdf", "evil.pdf")]
    [InlineData("RE: Notice?.docx", "RE Notice.docx")]
    public void A_dropped_name_cannot_choose_the_folder(string name, string saved) =>
        Assert.Equal(Path.Combine(_vault.Paths.Downloads, saved), _vault.Writer.SaveDropped(name, _ => { }));

    [Theory]
    [InlineData("Re: Notice.msg")]
    [InlineData("run.exe")]
    [InlineData("")]
    [InlineData(".xlsx.lnk")]
    public void Refuses_other_kinds_of_file(string name) => Assert.Contains("not an Excel, Word or PDF file", Watcher().Accept([Attachment(name, "x")]));

    [Fact]
    public void A_file_dropped_from_downloads_is_not_copied_again()
    {
        var path = _vault.Download("Book1.xlsx", "one");
        var found = new List<string>();
        var watcher = Watcher();
        watcher.Found += found.Add;
        Assert.Null(watcher.Accept([new DroppedFile("Book1.xlsx", path, _ => throw new InvalidOperationException())]));
        Assert.Equal([path], found);
        Assert.Single(Directory.GetFiles(_vault.Paths.Downloads));
    }

    [Fact]
    public async Task Reminds_once_a_day_until_filed_or_dismissed()
    {
        var path = _vault.Download("Book1.xlsx", "one");
        var reminders = 0;
        async Task Look()
        {
            var watcher = Watcher();
            watcher.ReminderDue += () => reminders++;
            await using var running = new Running<DownloadWatcher>(watcher, watcher.RunAsync);
            await Task.Delay(500);
        }

        Watcher().Mark(path, SeenState.Later);
        await Look();
        Assert.Equal(0, reminders);
        _time.Shift = TimeSpan.FromDays(1);
        await Look();
        await Look();
        Assert.Equal(1, reminders);
        _time.Shift = TimeSpan.FromDays(2);
        await Look();
        Assert.Equal(2, reminders);
        Watcher().Mark(path, SeenState.Ignored);
        _time.Shift = TimeSpan.FromDays(3);
        await Look();
        Assert.Equal(2, reminders);
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData(TYMED.TYMED_ISTREAM)]
    [InlineData(TYMED.TYMED_HGLOBAL)]
    public void Reads_attachments_the_way_outlook_hands_them_over(TYMED kind)
    {
        var big = new byte[300_000];
        Random.Shared.NextBytes(big);
        var data = new OutlookData(kind, ("نوٹس Notice.xlsx", big), ("Email.msg", [1]), ("Reply.pdf", [4, 5, 6]));
        IReadOnlyList<DroppedFile> dropped = [];
        var target = new FileDropTarget(files => dropped = files, problem => Assert.Fail(problem));
        var effect = 7;
        target.DragEnter(data, 0, 0, ref effect);
        Assert.Equal(1, effect); // Copy, so Outlook keeps its own.
        target.Drop(data, 0, 0, ref effect);

        Assert.Equal(["نوٹس Notice.xlsx", "Email.msg", "Reply.pdf"], dropped.Select(f => f.Name));
        Assert.Equal(big, Content(dropped[0]));
        Assert.Equal([4, 5, 6], Content(dropped[2]));
        Assert.DoesNotContain(1, data.Read); // The email itself is not read.
    }

    [Fact]
    public void A_drop_that_cannot_be_read_gives_a_message()
    {
        var problem = "";
        var target = new FileDropTarget(_ => Assert.Fail("accepted"), text => problem = text);
        var effect = 1;
        target.Drop(new OutlookData(TYMED.TYMED_ENHMF, ("Notice.xlsx", [1])), 0, 0, ref effect);
        Assert.Contains("Save it to Downloads instead", problem);
        Assert.Equal(0, effect);
    }

    [Fact]
    public void Windows_accepts_the_drop_target_on_a_real_window()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Assert.True(OleInitialize(0) >= 0);
                var window = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 10, 10, 0, 0, 0, 0);
                Assert.NotEqual(0, window);
                var target = new FileDropTarget(_ => { }, _ => { });
                target.Attach(window);
                target.Attach(window); // Replaces an earlier one, as it does for the screen library's.
                DestroyWindow(window);
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static byte[] Content(DroppedFile file)
    {
        using var stream = new MemoryStream();
        file.WriteTo(stream);
        return stream.ToArray();
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern nint CreateWindowEx(int ex, string type, string name, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);

    /// <summary>Offers a list of names, and each content by number, like Outlook.</summary>
    private sealed class OutlookData(TYMED kind, params (string Name, byte[] Content)[] files) : IDataObject
    {
        private static readonly short Names = (short)FileDropTarget.RegisterClipboardFormat("FileGroupDescriptorW");
        private static readonly short Contents = (short)FileDropTarget.RegisterClipboardFormat("FileContents");

        public List<int> Read { get; } = [];

        public int QueryGetData(ref FORMATETC format) => format.cfFormat == Names || format.cfFormat == Contents ? 0 : 1;

        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            medium = default;
            if (format.cfFormat == Names)
            {
                var bytes = new byte[4 + 592 * files.Length];
                BitConverter.TryWriteBytes(bytes, files.Length);
                for (var i = 0; i < files.Length; i++) Encoding.Unicode.GetBytes(files[i].Name).CopyTo(bytes, 4 + i * 592 + 72);
                (medium.tymed, medium.unionmember) = (TYMED.TYMED_HGLOBAL, Global(bytes));
                return;
            }
            Read.Add(format.lindex);
            medium.tymed = kind;
            var content = files[format.lindex].Content;
            if (kind == TYMED.TYMED_HGLOBAL) medium.unionmember = Global(content);
            if (kind != TYMED.TYMED_ISTREAM) return;
            Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(0, true, out var stream));
            stream.Write(content, content.Length, 0);
            stream.Seek(0, 0, 0);
            medium.unionmember = Marshal.GetIUnknownForObject(stream);
        }

        private static nint Global(byte[] bytes)
        {
            var handle = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, handle, bytes.Length);
            return handle;
        }

        [DllImport("ole32.dll")] private static extern int CreateStreamOnHGlobal(nint handle, bool deleteOnRelease, out IStream stream);

        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotSupportedException();
        public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut) => throw new NotSupportedException();
        public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release) => throw new NotSupportedException();
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => throw new NotSupportedException();
        public int DAdvise(ref FORMATETC format, ADVF advf, IAdviseSink sink, out int connection) => throw new NotSupportedException();
        public void DUnadvise(int connection) => throw new NotSupportedException();
        public int EnumDAdvise(out IEnumSTATDATA enumAdvise) => throw new NotSupportedException();
    }
}
