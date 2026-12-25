namespace FileVault.Core;

/// <summary>Makes a folder with copies of the reply and its annexes, named in order (T13).</summary>
public sealed class SubmissionFolder(VaultPaths paths, GuardedWriter writer, TrialLogs logs, SemaphoreSlim transfer)
{
    /// <summary>Always a new folder, so an earlier one is never changed. Returns its path.</summary>
    public async Task<string> CreateAsync(string caseCode, int roundNo, IReadOnlyList<SubmissionPart> parts, CancellationToken cancel)
    {
        if (parts.FirstOrDefault(p => p.Version is null) is { } missing) throw new InvalidDataException($"{missing.Name} is not stored yet. Try again shortly.");
        await transfer.WaitAsync(cancel);
        try
        {
            var name = $"{caseCode}-R{roundNo}";
            var folder = Path.Combine(paths.Submissions, name);
            for (var copy = 2; Directory.Exists(folder); copy++) folder = Path.Combine(paths.Submissions, $"{name} ({copy})");
            for (var i = 0; i < parts.Count; i++)
            {
                var (part, version) = (parts[i], parts[i].Version!);
                var source = paths.FromRelative(version.RelativePath);
                if (!File.Exists(source)) throw new FileNotFoundException($"The stored copy for {part.Name} was not found in the vault.");
                if (await FileCopier.HashAsync(source, cancel) != version.Sha256)
                    throw new InvalidDataException($"The stored copy for {part.Name} was changed outside Fincubed Vault, so it was not used.");
                var target = Path.Combine(folder, $"{i:D2}_{part.Name}{Path.GetExtension(source)}");
                if (await FileCopier.CopyCheckedAsync(writer, source, target, version.Sha256, cancel) is null)
                    throw new IOException("A copy did not match. Try again.");
            }
            logs.Note($"Made the submission folder {Path.GetFileName(folder)} with {parts.Count} file(s)");
            return folder;
        }
        finally
        {
            transfer.Release();
        }
    }
}
