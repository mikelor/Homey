using Homey.Data;

namespace Homey.Backup;

/// <summary>Runs one backup and records the attempt, so the digest can tell when backups have stopped working.</summary>
public sealed class BackupJob(HomeyDbContext db, BackupService service, BackupOptions options, TimeProvider clock)
{
    public async Task<string> RunAsync(CancellationToken ct = default)
    {
        if (!options.Enabled) return "disabled (Backup:Enabled is false)";

        var started = clock.GetUtcNow();
        var result = await service.RunAsync(ct);
        db.BackupRuns.Add(new BackupRun
        {
            StartedAt = started,
            FinishedAt = clock.GetUtcNow(),
            Status = result.Outcome == BackupOutcome.Succeeded ? BackupStatus.Succeeded : BackupStatus.Failed,
            Name = result.Name,
            Bytes = result.Bytes,
            Pruned = result.Pruned,
            Error = result.Message is null ? null : result.Message[..Math.Min(500, result.Message.Length)],
        });
        await db.SaveChangesAsync(ct);

        return result.Outcome == BackupOutcome.Succeeded
            ? $"saved {result.Name} ({result.Bytes:N0} bytes, {result.Pruned} old removed)"
            : $"FAILED: {result.Message}";
    }
}
