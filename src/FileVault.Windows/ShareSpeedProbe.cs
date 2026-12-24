using System.Diagnostics;
using System.Runtime.InteropServices;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>Writes and reads a 16 MB file, bypassing Windows' own cache so the disk or share is measured.</summary>
public sealed class ShareSpeedProbe(VaultPaths paths, GuardedWriter writer) : ISpeedProbe
{
    private const int Chunk = 1024 * 1024;
    private const int Chunks = 16;
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    public string Name => "Share speed test";

    public Task<IReadOnlyList<SpeedSample>> MeasureAsync(CancellationToken cancel) => Task.Run(() =>
    {
        var path = Path.Combine(paths.Probe, "speed.bin");
        var data = new byte[Chunk];
        Random.Shared.NextBytes(data);

        var timer = Stopwatch.StartNew();
        using (var stream = writer.CreateOwnFile(path, FileOptions.WriteThrough))
        {
            for (var i = 0; i < Chunks; i++)
            {
                cancel.ThrowIfCancellationRequested();
                stream.Write(data);
            }
            stream.Flush(flushToDisk: true);
        }
        var write = new SpeedSample("test-write", (long)Chunk * Chunks, timer.Elapsed);

        timer.Restart();
        var bytes = ReadUncached(path, cancel);
        return (IReadOnlyList<SpeedSample>)[write, new SpeedSample("test-read", bytes, timer.Elapsed)];
    }, cancel);

    private static unsafe long ReadUncached(string path, CancellationToken cancel)
    {
        // Uncached reads need memory aligned to the disk's sector size.
        var memory = NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering);
            long total = 0;
            while (total < (long)Chunk * Chunks)
            {
                cancel.ThrowIfCancellationRequested();
                var read = RandomAccess.Read(handle, new Span<byte>(memory, Chunk), total);
                if (read == 0) break;
                total += read;
            }
            return total;
        }
        finally
        {
            NativeMemory.AlignedFree(memory);
        }
    }
}
