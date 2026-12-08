using Homey.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Homey.Sync;

/// <summary>Runs the sync in its own DI scope, so a long-lived scheduler never holds one DbContext open.</summary>
public sealed class ScopedSyncJob(IServiceScopeFactory scopes) : ISyncJob
{
    public async Task<SyncResult> RunAsync(SyncTrigger trigger, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(trigger, ct);
    }

    public async Task<DateTimeOffset?> LastDailyStartAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeyDbContext>();
        return await db.SyncRuns.Where(r => r.Trigger == SyncTrigger.Daily).MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct);
    }
}
