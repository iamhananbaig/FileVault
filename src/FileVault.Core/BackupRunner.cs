using System.Globalization;

namespace FileVault.Core;

/// <summary>Keeps the PC from sleeping. Implemented in the Windows-only project.</summary>
public interface IPowerGuard
{
    IDisposable StayAwake();
}

/// <summary>Works out when the nightly backup is due, and when a missed one needs a warning.</summary>
public static class BackupSchedule
{
    /// <summary>The latest time a backup should have run, at or before now.</summary>
    public static DateTime LastDue(DateTime now, TimeOnly at)
    {
        var today = now.Date + at.ToTimeSpan();
        return today <= now ? today : today.AddDays(-1);
    }

    /// <summary>True when more than one working day (Monday to Friday) has passed since the last good backup.</summary>
    public static bool IsLate(DateTime? last, DateTime now)
    {
        if (last is null) return true;
        var limit = last.Value;
        do limit = limit.AddDays(1);
        while (limit.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        return now > limit.AddHours(1); // An hour for a backup that started on time to finish.
    }
}

/// <summary>On the chosen PC, whoever is signed in there, carries Laravel's encrypted nightly backup to Samba.</summary>
public sealed class BackupRunner(
    VaultPaths paths, GuardedWriter writer, ApiClient api, TrialLogs logs, SemaphoreSlim transfer, IPowerGuard? power, TimeProvider time)
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _wake = new(0);

    public event Action? Changed;

    /// <summary>A line about the last good backup, for people who manage settings and on the backup PC itself. Null elsewhere, or before the first check.</summary>
    public string? Status { get; private set; }

    public bool IsLate { get; private set; }

    /// <summary>True when another PC was chosen for the nightly work, so this one can leave outside changes to it.</summary>
    public bool ChosenElsewhere { get; private set; }

    public void WakeUp() => _wake.Release();

    public async Task RunAsync(CancellationToken cancel)
    {
        var failures = 0;
        while (true)
        {
            var wait = CheckEvery;
            try
            {
                if (api.User is { MustChangePassword: false } user) await CheckAsync(user.Can(Permissions.ManageSettings), cancel);
                else SetStatus(null, false);
                failures = 0;
            }
            catch (Exception error) when (Retry.IsTemporary(error) || error is ApiException or InvalidDataException)
            {
                wait = Retry.Wait(FirstRetry, failures++);
                logs.Note($"Backup: {error.Message} Trying again in {wait.TotalMinutes:0} minute(s).");
            }
            await _wake.WaitAsync(wait, cancel);
        }
    }

    private async Task CheckAsync(bool isManager, CancellationToken cancel)
    {
        var settings = await api.SettingsAsync(cancel);
        ChosenElsewhere = settings.BackupDeviceId is not null && settings.BackupDeviceId != api.DeviceId;
        var now = time.GetLocalNow().DateTime;
        var last = settings.LastBackupAt is { } at ? TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).DateTime : (DateTime?)null;
        var isHere = settings.BackupDeviceId is not null && !ChosenElsewhere;
        if (!isManager && !isHere) SetStatus(null, false);
        else SetStatus(settings.BackupDeviceId is null ? "Choose the PC that makes the nightly backup."
            : last is null ? "No backup has been stored yet." : $"Last good backup: {last:d MMM yyyy, HH:mm}",
            BackupSchedule.IsLate(last, now));

        var due = BackupSchedule.LastDue(now, TimeOnly.Parse(settings.BackupTime, CultureInfo.InvariantCulture));
        if (!isHere || last >= due) return;

        using var awake = power?.StayAwake();
        await transfer.WaitAsync(cancel);
        try { await CarryAsync(DateOnly.FromDateTime(due), cancel); }
        finally { transfer.Release(); }
        SetStatus($"Last good backup: {time.GetLocalNow():d MMM yyyy, HH:mm}", false);
    }

    private async Task CarryAsync(DateOnly date, CancellationToken cancel)
    {
        var backup = await api.CreateBackupAsync(date, cancel);
        if (backup.FileName != Path.GetFileName(backup.FileName)) throw new InvalidDataException("The server sent a bad file name.");
        var final = Path.Combine(paths.Backups, backup.FileName);

        if (!File.Exists(final))
        {
            // A name of its own on this PC, because the server makes a new file if the first one was lost.
            var local = Path.Combine(paths.Queue, $"{backup.Sha256[..12]}_{backup.FileName}");
            if (!File.Exists(local))
            {
                await using (var target = writer.CreateOwnFile(local + GuardedWriter.PartialSuffix))
                    await api.DownloadBackupAsync(backup.Id, target, cancel);
                if (await FileCopier.HashAsync(local + GuardedWriter.PartialSuffix, cancel) != backup.Sha256)
                    throw new IOException("The backup did not download correctly.");
                writer.Publish(local + GuardedWriter.PartialSuffix, local);
            }
            if (await FileCopier.CopyCheckedAsync(writer, local, final, backup.Sha256, cancel) is null)
                throw new IOException("The copy of the backup did not match.");
        }
        else if (await FileCopier.HashAsync(final, cancel) != backup.Sha256)
        {
            throw new InvalidDataException($"A different backup is already at {final}");
        }

        await api.ConfirmBackupAsync(backup.Id, backup.Sha256, cancel);
        logs.Note($"Backup: stored {backup.FileName}");
    }

    private void SetStatus(string? status, bool late)
    {
        if (Status == status && IsLate == late) return;
        (Status, IsLate) = (status, late);
        Changed?.Invoke();
    }
}
