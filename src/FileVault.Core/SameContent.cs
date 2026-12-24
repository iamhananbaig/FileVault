using System.Buffers.Binary;

namespace FileVault.Core;

/// <summary>
/// Answers whether a file still holds the content of a stored copy. When Excel opens an old .xls it writes
/// the time into the file itself and then puts the modified date back, even if nothing is saved. Those
/// 8 bytes do not count as a change.
/// </summary>
public static class SameContent
{
    private const ulong CompoundFile = 0xE11AB1A1E011CFD0;
    private const int TimeInRootEntry = 108;

    /// <summary>The hash is of the file as it is now.</summary>
    public static async Task<bool> IsSameAsync(string file, string hash, string storedCopy, string storedHash, CancellationToken cancel)
    {
        if (hash == storedHash) return true;
        if (!Path.GetExtension(file).Equals(".xls", StringComparison.OrdinalIgnoreCase) || !File.Exists(storedCopy)
            || new FileInfo(file).Length != new FileInfo(storedCopy).Length) return false;

        await using var first = Open(file);
        await using var second = Open(storedCopy);
        var time = await FindOpenedTimeAsync(first, cancel);
        if (time < 0 || time != await FindOpenedTimeAsync(second, cancel)) return false;

        var (a, b) = (new byte[1024 * 1024], new byte[1024 * 1024]);
        for (long position = 0; ;)
        {
            var read = await first.ReadAtLeastAsync(a, a.Length, throwOnEndOfStream: false, cancel);
            if (read != await second.ReadAtLeastAsync(b, b.Length, throwOnEndOfStream: false, cancel)) return false;
            if (read == 0) return true;
            for (var i = 0; i < read; i++)
                if (a[i] != b[i] && (position + i < time || position + i >= time + sizeof(long))) return false;
            position += read;
        }
    }

    /// <summary>Where the format keeps the time, or -1 if this is not the old Excel format. Leaves the stream at the start.</summary>
    private static async Task<long> FindOpenedTimeAsync(FileStream stream, CancellationToken cancel)
    {
        var header = new byte[52];
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancel);
        stream.Position = 0;
        if (read < header.Length || BinaryPrimitives.ReadUInt64LittleEndian(header) != CompoundFile) return -1;
        var sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30));
        var firstDirectorySector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(48));
        return sectorShift is 9 or 12 ? ((firstDirectorySector + 1L) << sectorShift) + TimeInRootEntry : -1;
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
}
