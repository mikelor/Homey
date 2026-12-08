using Homey.Data;
using Homey.Sync;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Homey.Sync.Tests;

public class DailyScheduleTests
{
    private static readonly TimeZoneInfo LasVegas = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
    private static DailySchedule Seven() => new(new TimeOnly(7, 0), LasVegas);

    [Fact]
    public void Next_run_today_when_the_time_has_not_come()
    {
        // 2026-12-08 06:00 PST = 14:00 UTC
        var next = Seven().NextRun(new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 15, 0, 0, TimeSpan.Zero), next); // 07:00 PST
    }

    [Fact]
    public void Next_run_tomorrow_when_the_time_has_passed()
    {
        var next = Seven().NextRun(new DateTimeOffset(2026, 12, 8, 16, 0, 0, TimeSpan.Zero)); // 08:00 PST
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero), next);
    }

    [Fact]
    public void Exactly_at_the_scheduled_instant_the_next_run_is_tomorrow()
    {
        var at = new DateTimeOffset(2026, 12, 8, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(at.AddDays(1), Seven().NextRun(at));
    }

    [Fact]
    public void Summer_time_shifts_the_utc_instant()
    {
        var next = Seven().NextRun(new DateTimeOffset(2027, 7, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2027, 7, 1, 14, 0, 0, TimeSpan.Zero), next); // 07:00 PDT
    }

    [Fact]
    public void The_run_follows_the_clock_across_the_spring_forward_change()
    {
        // US clocks jump forward on 2027-03-14. 07:00 local is 15:00Z on the 13th and 14:00Z on the 14th.
        var s = Seven();
        var first = s.NextRun(new DateTimeOffset(2027, 3, 13, 0, 0, 0, TimeSpan.Zero));
        var second = s.NextRun(first);
        Assert.Equal(new DateTimeOffset(2027, 3, 13, 15, 0, 0, TimeSpan.Zero), first);
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 14, 0, 0, TimeSpan.Zero), second);
    }

    [Fact]
    public void A_time_that_does_not_exist_on_the_change_day_still_gives_a_valid_instant()
    {
        var s = new DailySchedule(new TimeOnly(2, 30), LasVegas); // 02:30 does not exist on 2027-03-14
        var next = s.NextRun(new DateTimeOffset(2027, 3, 14, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 10, 30, 0, TimeSpan.Zero), next); // runs at 03:30 PDT instead
    }

    [Fact]
    public void Most_recent_run_is_the_latest_scheduled_instant_not_after_now()
    {
        var s = Seven();
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 15, 0, 0, TimeSpan.Zero), s.MostRecentRun(new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero), s.MostRecentRun(new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Options_parse_the_time_and_zone()
    {
        var s = DailySchedule.From(new SyncScheduleOptions { DailyAt = "06:30", TimeZone = "America/Los_Angeles" });
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 14, 30, 0, TimeSpan.Zero), s.NextRun(new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData("25:00", "America/Los_Angeles")]
    [InlineData("nonsense", "America/Los_Angeles")]
    [InlineData("07:00", "Not/AZone")]
    public void Bad_settings_fail_loudly_at_startup(string time, string zone) =>
        Assert.Throws<InvalidOperationException>(() => DailySchedule.From(new SyncScheduleOptions { DailyAt = time, TimeZone = zone }));
}

public class DailySyncServiceTests
{
    private sealed class FakeJob : ISyncJob
    {
        public List<SyncTrigger> Runs { get; } = [];
        public DateTimeOffset? LastDaily { get; set; }
        public Func<int, SyncResult> Result { get; set; } = _ => new SyncResult(SyncOutcome.Succeeded, 1, 0, 0, 0, null);
        public Exception? Throw { get; set; }

        public Task<SyncResult> RunAsync(SyncTrigger trigger, CancellationToken ct = default)
        {
            Runs.Add(trigger);
            if (Throw is not null) throw Throw;
            return Task.FromResult(Result(Runs.Count));
        }

        public Task<DateTimeOffset?> LastDailyStartAsync(CancellationToken ct = default) => Task.FromResult(LastDaily);
    }

    // 2026-12-08 05:00 PST (13:00Z): before the 07:00 run.
    private static readonly DateTimeOffset Morning = new(2026, 12, 8, 13, 0, 0, TimeSpan.Zero);

    private sealed class FakeDigest : IDigestJob
    {
        public int Runs { get; private set; }
        public Exception? Throw { get; set; }

        public Task<string> RunAsync(CancellationToken ct = default)
        {
            Runs++;
            if (Throw is not null) throw Throw;
            return Task.FromResult("ok");
        }
    }

    private sealed class FakeBackup(List<string>? order = null) : IBackupJob
    {
        public int Runs { get; private set; }
        public Exception? Throw { get; set; }

        public Task<string> RunAsync(CancellationToken ct = default)
        {
            Runs++;
            order?.Add("backup");
            if (Throw is not null) throw Throw;
            return Task.FromResult("ok");
        }
    }

    private static DailySyncService Make(FakeJob job, FakeTimeProvider clock, Action<SyncScheduleOptions>? tweak = null, IDigestJob? digest = null, IBackupJob? backup = null)
    {
        var o = new SyncScheduleOptions { DailyAt = "07:00", TimeZone = "America/Los_Angeles", RunMissedOnStartup = false };
        tweak?.Invoke(o);
        return new DailySyncService(job, o, clock, NullLogger<DailySyncService>.Instance, digest, backup);
    }

    /// <summary>Starts the service and lets it register its first wait before the test moves the clock.</summary>
    private static async Task StartAsync(DailySyncService svc)
    {
        await svc.StartAsync(CancellationToken.None);
        await Task.Delay(100);
    }

    /// <summary>Waits for the condition, then gives the service a moment to register its next wait before the test moves the clock again.</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "condition was not met in time");
        await Task.Delay(100);
    }

    [Fact]
    public async Task Runs_at_the_scheduled_time_with_the_daily_trigger_and_then_every_day()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob();
        var svc = Make(job, clock);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(1));                // 06:00: not yet
        await Task.Delay(50);
        Assert.Empty(job.Runs);

        clock.Advance(TimeSpan.FromHours(1));                // 07:00: runs
        await WaitForAsync(() => job.Runs.Count == 1);
        Assert.Equal(SyncTrigger.Daily, job.Runs[0]);

        clock.Advance(TimeSpan.FromHours(24));               // next day 07:00
        await WaitForAsync(() => job.Runs.Count == 2);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Catches_up_on_startup_when_todays_run_was_missed()
    {
        // 09:00 PST, last daily run was yesterday: 07:00 today was missed.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 17, 0, 0, TimeSpan.Zero));
        var job = new FakeJob { LastDaily = new DateTimeOffset(2026, 12, 7, 15, 0, 5, TimeSpan.Zero) };
        var svc = Make(job, clock, o => o.RunMissedOnStartup = true);
        await StartAsync(svc);

        await WaitForAsync(() => job.Runs.Count == 1);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Does_not_catch_up_when_todays_run_already_happened()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 17, 0, 0, TimeSpan.Zero));
        var job = new FakeJob { LastDaily = new DateTimeOffset(2026, 12, 8, 15, 0, 5, TimeSpan.Zero) };
        var svc = Make(job, clock, o => o.RunMissedOnStartup = true);
        await StartAsync(svc);

        await Task.Delay(100);
        Assert.Empty(job.Runs);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task First_ever_start_runs_immediately_so_a_new_install_has_data()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob { LastDaily = null };
        var svc = Make(job, clock, o => o.RunMissedOnStartup = true);
        await StartAsync(svc);
        await WaitForAsync(() => job.Runs.Count == 1);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Disabled_means_it_never_runs()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob();
        var svc = Make(job, clock, o => { o.Enabled = false; o.RunMissedOnStartup = true; });
        await StartAsync(svc);
        clock.Advance(TimeSpan.FromDays(3));
        await Task.Delay(100);
        Assert.Empty(job.Runs);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failed_run_is_not_retried_that_day_but_the_next_day_still_runs()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob { Result = n => n == 1 ? new SyncResult(SyncOutcome.Blocked, 1, 0, 0, 0, "blocked") : new SyncResult(SyncOutcome.Succeeded, 2, 0, 0, 0, null) };
        var svc = Make(job, clock);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => job.Runs.Count == 1);
        clock.Advance(TimeSpan.FromHours(10));
        await Task.Delay(100);
        Assert.Single(job.Runs);                 // no same-day retry after a block

        clock.Advance(TimeSpan.FromHours(14));   // next 07:00
        await WaitForAsync(() => job.Runs.Count == 2);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_exception_in_a_run_does_not_stop_the_schedule()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob { Throw = new InvalidOperationException("boom") };
        var svc = Make(job, clock);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => job.Runs.Count == 1);
        job.Throw = null;
        clock.Advance(TimeSpan.FromHours(24));
        await WaitForAsync(() => job.Runs.Count == 2);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_digest_follows_every_daily_run()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob();
        var digest = new FakeDigest();
        var svc = Make(job, clock, digest: digest);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => digest.Runs == 1);
        clock.Advance(TimeSpan.FromHours(24));
        await WaitForAsync(() => digest.Runs == 2);
        Assert.Equal(2, job.Runs.Count);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_digest_still_runs_when_the_sync_was_blocked_because_that_is_news()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob { Result = _ => new SyncResult(SyncOutcome.Blocked, 1, 0, 0, 0, "blocked") };
        var digest = new FakeDigest();
        var svc = Make(job, clock, digest: digest);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => digest.Runs == 1);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_digest_still_runs_when_the_sync_crashed()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob { Throw = new InvalidOperationException("boom") };
        var digest = new FakeDigest();
        var svc = Make(job, clock, digest: digest);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => digest.Runs == 1);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_crashing_digest_does_not_stop_the_schedule()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob();
        var digest = new FakeDigest { Throw = new InvalidOperationException("mail server down") };
        var svc = Make(job, clock, digest: digest);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => digest.Runs == 1);
        clock.Advance(TimeSpan.FromHours(24));
        await WaitForAsync(() => job.Runs.Count == 2);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Disabled_means_no_digest_either()
    {
        var clock = new FakeTimeProvider(Morning);
        var digest = new FakeDigest();
        var svc = Make(new FakeJob(), clock, o => { o.Enabled = false; o.RunMissedOnStartup = true; }, digest);
        await StartAsync(svc);
        clock.Advance(TimeSpan.FromDays(2));
        await Task.Delay(100);
        Assert.Equal(0, digest.Runs);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_backup_runs_after_each_daily_run_and_before_the_digest()
    {
        var order = new List<string>();
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob();
        var digest = new OrderedDigest(order);
        var backup = new FakeBackup(order);
        var svc = Make(job, clock, digest: digest, backup: backup);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => digest.Runs == 1);
        Assert.Equal(["backup", "digest"], order);
        await svc.StopAsync(CancellationToken.None);
    }

    private sealed class OrderedDigest(List<string> order) : IDigestJob
    {
        public int Runs { get; private set; }
        public Task<string> RunAsync(CancellationToken ct = default) { Runs++; order.Add("digest"); return Task.FromResult("ok"); }
    }

    [Fact]
    public async Task The_backup_still_runs_when_the_sync_failed_and_the_digest_still_runs_when_the_backup_crashed()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob { Result = _ => new SyncResult(SyncOutcome.Blocked, 1, 0, 0, 0, "blocked") };
        var backup = new FakeBackup { Throw = new InvalidOperationException("disk full") };
        var digest = new FakeDigest();
        var svc = Make(job, clock, digest: digest, backup: backup);
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => digest.Runs == 1);
        Assert.Equal(1, backup.Runs);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_crashing_backup_does_not_stop_the_schedule()
    {
        var clock = new FakeTimeProvider(Morning);
        var job = new FakeJob();
        var svc = Make(job, clock, backup: new FakeBackup { Throw = new InvalidOperationException("nope") });
        await StartAsync(svc);

        clock.Advance(TimeSpan.FromHours(2));
        await WaitForAsync(() => job.Runs.Count == 1);
        clock.Advance(TimeSpan.FromHours(24));
        await WaitForAsync(() => job.Runs.Count == 2);
        await svc.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stopping_while_waiting_returns_promptly()
    {
        var clock = new FakeTimeProvider(Morning);
        var svc = Make(new FakeJob(), clock);
        await StartAsync(svc);
        var stop = svc.StopAsync(CancellationToken.None);
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(2000)));
    }
}

public class ExitCodeTests
{
    [Theory]
    [InlineData(SyncOutcome.Succeeded, 0)]
    [InlineData(SyncOutcome.Failed, 1)]
    [InlineData(SyncOutcome.SchemaDrift, 1)]
    [InlineData(SyncOutcome.NeedsNewLink, 2)]
    [InlineData(SyncOutcome.Blocked, 2)]
    [InlineData(SyncOutcome.AlreadyRunning, 3)]
    [InlineData(SyncOutcome.Throttled, 3)]
    public void Maps_outcomes_to_exit_codes(SyncOutcome outcome, int code) =>
        Assert.Equal(code, SyncExitCodes.For(outcome));
}
