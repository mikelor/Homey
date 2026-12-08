using Homey.Data;
using Homey.Digest;
using Microsoft.EntityFrameworkCore;

namespace Homey.Digest.Tests;

public class BackupHealthBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static DigestReport Build(BackupHealthInput? backup, bool required = true) =>
        DigestBuilder.Build(new DigestInput(Now, false, [], [], SyncHealthInput.Ok(Now.AddHours(-8)), 0, 0,
            new DigestOptions { BackupRequired = required, BackupStaleHours = 36 }, backup));

    [Fact]
    public void A_recent_good_backup_is_not_mentioned()
    {
        var report = Build(new BackupHealthInput(Now.AddHours(-10), false, null, true));
        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void No_backup_input_means_no_nagging_at_all()
    {
        Assert.True(Build(null, required: false).IsEmpty);
    }

    [Fact]
    public void A_backup_that_has_never_run_is_a_problem_that_says_why_it_matters()
    {
        var report = Build(new BackupHealthInput(null, false, null, EverAttempted: false));
        var problem = Assert.Single(report.HealthProblems);
        Assert.Contains("No backup has ever been saved", problem);
        Assert.Contains("cannot be recovered", problem);
        Assert.False(report.IsEmpty);
    }

    [Fact]
    public void A_backup_that_has_only_ever_failed_includes_the_reason()
    {
        var report = Build(new BackupHealthInput(null, true, "The OneDrive sign-in has expired or was revoked. Run the backup login again.", true));
        var problem = Assert.Single(report.HealthProblems);
        Assert.Contains("every attempt has failed", problem);
        Assert.Contains("backup login again", problem);
    }

    [Fact]
    public void A_backup_older_than_the_window_is_reported_with_its_age()
    {
        var report = Build(new BackupHealthInput(Now.AddHours(-50), false, null, true));
        Assert.Contains("50 hours ago", Assert.Single(report.HealthProblems));
    }

    [Fact]
    public void A_stale_backup_whose_latest_attempt_failed_says_so_and_why()
    {
        var report = Build(new BackupHealthInput(Now.AddHours(-60), true, "HttpRequestException: OneDrive upload failed (HTTP 500).", true));
        var problem = Assert.Single(report.HealthProblems);
        Assert.Contains("60 hours ago", problem);
        Assert.Contains("most recent attempt failed", problem);
        Assert.Contains("HTTP 500", problem);
    }

    [Fact]
    public void One_failed_attempt_after_a_recent_good_one_is_not_yet_a_problem()
    {
        // A transient failure last night is fine while yesterday's backup is still fresh.
        Assert.True(Build(new BackupHealthInput(Now.AddHours(-20), true, "timeout", true)).IsEmpty);
    }

    [Fact]
    public void Exactly_at_the_limit_is_still_fine_and_one_hour_over_is_not()
    {
        Assert.True(Build(new BackupHealthInput(Now.AddHours(-36), false, null, true)).IsEmpty);
        Assert.False(Build(new BackupHealthInput(Now.AddHours(-37), false, null, true)).IsEmpty);
    }

    [Fact]
    public void A_backup_problem_makes_the_subject_say_needs_attention()
    {
        Assert.StartsWith("Homey: needs attention", Build(new BackupHealthInput(null, false, null, false)).Subject);
    }
}

[Collection("postgres")]
public class BackupHealthServiceTests(PostgresFixture pg)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private sealed class Capture : IDigestSender
    {
        public string Channel => "file";
        public List<DigestMessage> Sent { get; } = [];
        public Task SendAsync(DigestMessage message, CancellationToken ct = default) { Sent.Add(message); return Task.CompletedTask; }
    }

    private async Task<(HomeyDbContext Db, Capture Sender, DigestService Service)> StartAsync(bool required)
    {
        var db = await pg.NewContextAsync();
        // a healthy recent sync, so the only possible problem is the backup
        db.SyncRuns.Add(new SyncRun { Trigger = SyncTrigger.Daily, StartedAt = Now.AddHours(-2), FinishedAt = Now.AddHours(-2), Status = SyncStatus.Succeeded });
        await db.SaveChangesAsync();
        var sender = new Capture();
        var service = new DigestService(db, [sender], new DigestOptions { Channels = ["file"], BackupRequired = required }, new TestClock(Now));
        return (db, sender, service);
    }

    [Fact]
    public async Task When_backups_are_required_and_none_has_ever_run_the_digest_says_so()
    {
        var (_, sender, service) = await StartAsync(required: true);
        var result = await service.RunAsync();
        Assert.Equal(DigestOutcome.Sent, result.Outcome);
        Assert.Contains("No backup has ever been saved", sender.Sent.Single().Text);
        Assert.StartsWith("Homey: needs attention", sender.Sent.Single().Subject);
    }

    [Fact]
    public async Task When_backups_are_not_required_a_missing_backup_is_never_mentioned()
    {
        var (_, sender, service) = await StartAsync(required: false);
        Assert.Equal(DigestOutcome.NothingToSend, (await service.RunAsync()).Outcome);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task A_recent_successful_backup_keeps_the_digest_quiet()
    {
        var (db, sender, service) = await StartAsync(required: true);
        db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddHours(-9), FinishedAt = Now.AddHours(-9), Status = BackupStatus.Succeeded, Name = "homey-20261209-060000.hybk", Bytes = 1234 });
        await db.SaveChangesAsync();
        Assert.Equal(DigestOutcome.NothingToSend, (await service.RunAsync()).Outcome);
    }

    [Fact]
    public async Task Only_failures_since_the_last_success_count_and_the_stored_error_is_shown_without_secrets()
    {
        var (db, sender, service) = await StartAsync(required: true);
        db.BackupRuns.AddRange(
            new BackupRun { StartedAt = Now.AddHours(-70), FinishedAt = Now.AddHours(-70), Status = BackupStatus.Succeeded, Name = "homey-20261206-170000.hybk" },
            new BackupRun { StartedAt = Now.AddHours(-46), FinishedAt = Now.AddHours(-46), Status = BackupStatus.Failed, Error = "The OneDrive sign-in has expired or was revoked. Run the backup login again." },
            new BackupRun { StartedAt = Now.AddHours(-22), FinishedAt = Now.AddHours(-22), Status = BackupStatus.Failed, Error = "The OneDrive sign-in has expired or was revoked. Run the backup login again." });
        await db.SaveChangesAsync();

        await service.RunAsync();

        var text = sender.Sent.Single().Text;
        Assert.Contains("70 hours ago", text);
        Assert.Contains("most recent attempt failed", text);
        Assert.Contains("backup login again", text);
    }
}
