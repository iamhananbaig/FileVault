using System.Security.Cryptography;

namespace FileVault.Core;

public static class FileCopier
{
    private const int ChunkSize = 1024 * 1024;

    /// <summary>Gives up only when no data has moved for this long, however slow the copy is (P4).</summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(60);

    public static Task<string> HashAsync(string path, CancellationToken cancel) => ReadAsync(path, null, cancel);

    /// <summary>Copies the file and returns the fingerprint of exactly the bytes that were copied.</summary>
    public static async Task<string> CopyAsync(string source, FileStream target, CancellationToken cancel)
    {
        var hash = await ReadAsync(source, target, cancel);
        target.Flush(flushToDisk: true);
        return hash;
    }

    private static async Task<string> ReadAsync(string path, Stream? target, CancellationToken cancel)
    {
        // Sharing everything means this never stops Excel from opening or saving the file.
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var buffer = new byte[ChunkSize];
        try
        {
            while (true)
            {
                stall.CancelAfter(StallLimit);
                var read = await source.ReadAsync(buffer, stall.Token);
                if (read == 0) return Convert.ToHexString(hash.GetHashAndReset());
                hash.AppendData(buffer, 0, read);
                if (target is not null) await target.WriteAsync(buffer.AsMemory(0, read), stall.Token);
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IOException($"No data moved for {StallLimit.TotalSeconds:0} seconds: {path}");
        }
    }
}
