using Homey.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Homey.Sync;

/// <summary>What the scheduler needs from the sync: start a run, and know when the last daily run began.</summary>
public interface ISyncJob
{
    Task<SyncResult> RunAsync(SyncTrigger trigger, CancellationToken ct = default);
    Task<DateTimeOffset?> LastDailyStartAsync(CancellationToken ct = default);
}

/// <summary>Runs after each daily sync so the owner hears about changes (and about a sync that is broken). Returns a one-line summary for the log.</summary>
public interface IDigestJob
{
    Task<string> RunAsync(CancellationToken ct = default);
}

/// <summary>Runs after each daily sync and before the digest, so the digest can report a backup that has just failed. Returns a one-line summary.</summary>
public interface IBackupJob
{
    Task<string> RunAsync(CancellationToken ct = default);
}

/// <summary>Maps a sync outcome to a process exit code for <c>Homey.Sync --once</c>.</summary>
public static class SyncExitCodes
{
    public static int For(SyncOutcome outcome) => outcome switch
    {
        SyncOutcome.Succeeded => 0,
        SyncOutcome.NeedsNewLink or SyncOutcome.Blocked => 2,   // needs a person
        SyncOutcome.AlreadyRunning or SyncOutcome.Throttled => 3, // nothing wrong, nothing done
        _ => 1,
    };
}

/// <summary>
/// Starts the sync once a day at the configured local time. A run that fails or is blocked is not retried the same day:
/// retrying a block is exactly what must not happen. The next scheduled time always comes round again.
/// </summary>
public sealed class DailySyncService(ISyncJob job, SyncScheduleOptions options, TimeProvider clock, ILogger<DailySyncService> log, IDigestJob? digest = null, IBackupJob? backup = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.Enabled)
        {
            log.LogInformation("Daily sync is disabled (Sync:Enabled is false).");
            return;
        }

        var schedule = DailySchedule.From(options);
        try
        {
            if (options.RunMissedOnStartup && await WasMissedAsync(schedule, ct))
            {
                log.LogInformation("The most recent scheduled sync did not run; running it now.");
                await RunAsync(ct);
            }

            while (!ct.IsCancellationRequested)
            {
                var now = clock.GetUtcNow();
                var next = schedule.NextRun(now);
                log.LogInformation("Next daily sync at {Next:u}.", next);
                await Task.Delay(next - now, clock, ct);
                await RunAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // shutting down
        }
    }

    private async Task<bool> WasMissedAsync(DailySchedule schedule, CancellationToken ct)
    {
        var last = await job.LastDailyStartAsync(ct);
        return last is null || last < schedule.MostRecentRun(clock.GetUtcNow());
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var result = await job.RunAsync(SyncTrigger.Daily, ct);
            if (result.Outcome == SyncOutcome.Succeeded)
                log.LogInformation("Daily sync finished: {Checked} homes checked, {Changed} changed, {Events} events.", result.HomesChecked, result.HomesChanged, result.EventsWritten);
            else
                log.LogWarning("Daily sync ended as {Outcome}: {Message}", result.Outcome, result.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Daily sync crashed; it will run again at the next scheduled time.");
        }

        // The backup follows every daily run (even a failed sync: the data we already have is still worth saving), then the digest,
        // so a backup that has just failed is in today's digest.
        if (backup is not null)
        {
            try
            {
                log.LogInformation("Backup: {Summary}", await backup.RunAsync(ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "The backup crashed; it will be tried again after the next sync.");
            }
        }

        // The digest follows every daily run, whatever its outcome: a blocked or failed sync is itself news.
        if (digest is null) return;
        try
        {
            log.LogInformation("Digest: {Summary}", await digest.RunAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The digest crashed; it will be tried again after the next sync.");
        }
    }
}
