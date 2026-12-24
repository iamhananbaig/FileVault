using System.Buffers.Binary;
using FileVault.Core;

namespace FileVault.Tests;

public class SameContentTests
{
    private const int TimeAt = 512 * 4 + 108; // The directory is in sector 3.
    private readonly TestVault _vault = new();

    private static byte[] OldWorkbook()
    {
        var bytes = new byte[512 * 6];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, 0xE11AB1A1E011CFD0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(30), 9);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), 3);
        return bytes;
    }

    [Theory]
    [InlineData(".xls", TimeAt, true)]
    [InlineData(".xls", TimeAt + 7, true)]
    [InlineData(".xls", TimeAt - 1, false)]
    [InlineData(".xls", TimeAt + 8, false)]
    [InlineData(".xls", 512 * 6 - 1, false)]
    [InlineData(".xlsx", TimeAt, false)]
    public async Task Ignores_only_the_time_excel_writes_when_opening_an_xls(string extension, int changedByte, bool same)
    {
        var bytes = OldWorkbook();
        var book = Path.Combine(_vault.Paths.Vault, "Old" + extension);
        File.WriteAllBytes(book, bytes);
        _vault.Register(book);
        await _vault.Versioner.StoreAsync(book, default);
        bytes[changedByte] ^= 1;
        File.WriteAllBytes(book, bytes);
        Assert.Equal(same ? VersionOutcome.Unchanged : VersionOutcome.Stored, (await _vault.Versioner.StoreAsync(book, default)).Outcome);
    }
}
