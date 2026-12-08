using Homey.Backup;
using Homey.Data;

namespace Homey.Sync;

/// <summary>
/// Runs the backup in its own DI scope after a sync. If the backup cannot even be set up (a missing client id, an unknown store),
/// that is recorded as a failed backup too, so the digest explains it instead of just saying "no backup has ever run".
/// </summary>
public sealed class ScopedBackupJob(IServiceScopeFactory scopes, BackupOptions options, TimeProvider clock) : IBackupJob
{
    public async Task<string> RunAsync(CancellationToken ct = default)
    {
        if (!options.Enabled) return "disabled (Backup:Enabled is false)";

        await using var scope = scopes.CreateAsyncScope();
        try
        {
            return await scope.ServiceProvider.GetRequiredService<BackupJob>().RunAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeyDbContext>();
            db.BackupRuns.Add(new BackupRun { StartedAt = clock.GetUtcNow(), FinishedAt = clock.GetUtcNow(), Status = BackupStatus.Failed, Error = ex.Message[..Math.Min(500, ex.Message.Length)] });
            await db.SaveChangesAsync(ct);
            return $"FAILED: {ex.Message}";
        }
    }
}
