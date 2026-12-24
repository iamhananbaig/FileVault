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

    /// <summary>
    /// Copies to a temporary name, checks the copy, then gives it its final name. Returns null when the
    /// source no longer has the expected content, or the copy came out wrong.
    /// </summary>
    public static async Task<FileStamp?> CopyCheckedAsync(
        GuardedWriter writer, string source, string final, string expected, CancellationToken cancel,
        Func<string, bool>? beforePublish = null, Action<string, string>? publish = null)
    {
        var partial = final + GuardedWriter.PartialSuffix;
        await using (var target = writer.CreateOwnFile(partial))
            if (await CopyAsync(source, target, cancel) != expected) return null;
        if (beforePublish?.Invoke(partial) == false) return null;
        if (await HashAsync(partial, cancel) != expected) return null;
        var stamp = FileStamp.Read(partial);
        (publish ?? writer.Publish)(partial, final);
        return stamp;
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
                if (read == 0) return Convert.ToHexStringLower(hash.GetHashAndReset());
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
