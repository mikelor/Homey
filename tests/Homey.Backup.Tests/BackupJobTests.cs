using Homey.Backup;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Backup.Tests;

[Collection("postgres")]
public class BackupJobTests(PostgresFixture pg)
{
    private const string Passphrase = "a long enough backup passphrase";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private async Task<(HomeyDbContext Db, BackupJob Job, MemoryStore Store)> StartAsync(bool enabled = true, string passphrase = Passphrase, FakeDump? dump = null)
    {
        var db = await pg.NewContextAsync();
        var store = new MemoryStore();
        var options = new BackupOptions { Enabled = enabled, Passphrase = passphrase };
        var service = new BackupService(dump ?? new FakeDump(), store, options, new FakeClock(Now));
        return (db, new BackupJob(db, service, options, new FakeClock(Now)), store);
    }

    [Fact]
    public async Task A_good_backup_is_recorded_with_its_name_and_size()
    {
        var (db, job, store) = await StartAsync();
        var summary = await job.RunAsync();

        Assert.StartsWith("saved homey-20261209-150000.hybk", summary);
        var run = await db.BackupRuns.SingleAsync();
        Assert.Equal((BackupStatus.Succeeded, "homey-20261209-150000.hybk"), (run.Status, run.Name));
        Assert.Equal(store.Files.Single().Value.Content.Length, run.Bytes);
        Assert.Null(run.Error);
        Assert.NotNull(run.FinishedAt);
    }

    [Fact]
    public async Task A_failed_backup_is_recorded_with_a_safe_reason()
    {
        var (db, job, store) = await StartAsync(dump: new FakeDump { Throw = new InvalidOperationException("pg_dump exited with code 1: connection refused") });
        var summary = await job.RunAsync();

        Assert.StartsWith("FAILED:", summary);
        var run = await db.BackupRuns.SingleAsync();
        Assert.Equal(BackupStatus.Failed, run.Status);
        Assert.Contains("connection refused", run.Error);
        Assert.DoesNotContain(Passphrase, run.Error);
        Assert.Empty(store.Files);
    }

    [Fact]
    public async Task A_missing_passphrase_is_a_recorded_failure_that_says_what_to_set()
    {
        var (db, job, _) = await StartAsync(passphrase: "");
        await job.RunAsync();
        var run = await db.BackupRuns.SingleAsync();
        Assert.Equal(BackupStatus.Failed, run.Status);
        Assert.Contains("passphrase", run.Error);
    }

    [Fact]
    public async Task When_backups_are_switched_off_nothing_runs_and_nothing_is_recorded()
    {
        var (db, job, store) = await StartAsync(enabled: false);
        Assert.StartsWith("disabled", await job.RunAsync());
        Assert.Empty(db.BackupRuns);
        Assert.Empty(store.Files);
    }

    [Fact]
    public async Task Each_attempt_adds_a_row_so_the_history_shows_every_night()
    {
        var (db, job, _) = await StartAsync();
        await job.RunAsync();
        await job.RunAsync();   // same fake clock: the memory store overwrites, but both attempts are on record
        Assert.Equal(2, await db.BackupRuns.CountAsync());
    }
}
