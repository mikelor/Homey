using System.Net.Mail;
using Homey.Data;
using Homey.Digest;
using Microsoft.EntityFrameworkCore;

namespace Homey.Digest.Tests;

sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class FakeSender(string channel = "file") : IDigestSender
{
    public string Channel => channel;
    public List<DigestMessage> Sent { get; } = [];
    public Exception? Throw { get; set; }

    public Task SendAsync(DigestMessage message, CancellationToken ct = default)
    {
        if (Throw is not null) throw Throw;
        Sent.Add(message);
        return Task.CompletedTask;
    }
}

[Collection("postgres")]
public class DigestServiceTests(PostgresFixture pg)
{
    // Wednesday 2026-12-09 07:30 PST
    private static readonly DateTimeOffset Wednesday = new(2026, 12, 9, 15, 30, 0, TimeSpan.Zero);
    // Monday 2026-12-14 07:30 PST
    private static readonly DateTimeOffset Monday = new(2026, 12, 14, 15, 30, 0, TimeSpan.Zero);

    private sealed record Rig(string Cs, TestClock Clock, FakeSender Sender, DigestOptions Options)
    {
        public HomeyDbContext Db() => PostgresFixture.CreateContext(Cs);

        public async Task<DigestResult> RunAsync(bool preview = false)
        {
            await using var db = Db();
            return await new DigestService(db, [Sender], Options, Clock).RunAsync(preview);
        }
    }

    private async Task<Rig> NewRigAsync(DateTimeOffset? now = null, Action<DigestOptions>? tweak = null, bool recentOkSync = true)
    {
        var options = new DigestOptions { Channels = ["file"] };
        tweak?.Invoke(options);
        var clock = new TestClock(now ?? Wednesday);
        var rig = new Rig(await pg.NewDatabaseAsync(), clock, new FakeSender("file"), options);
        if (recentOkSync)
        {
            await using var db = rig.Db();
            db.SyncRuns.Add(new SyncRun { Trigger = SyncTrigger.Daily, StartedAt = clock.Now.AddHours(-1), FinishedAt = clock.Now.AddHours(-1), Status = SyncStatus.Succeeded });
            await db.SaveChangesAsync();
        }
        return rig;
    }

    private static async Task<int> HomeAsync(Rig rig, string mls, Stage? stage = Stage.NewCandidate, int? rank = null, string? nickname = null,
        decimal? price = 500000m, string street = "Fixture")
    {
        await using var db = rig.Db();
        var profile = await db.SearchProfiles.FirstOrDefaultAsync() ?? db.SearchProfiles.Add(new SearchProfile { Name = "P" }).Entity;
        await db.SaveChangesAsync();
        var member = await db.Members.FirstOrDefaultAsync() ?? db.Members.Add(new Member { SearchProfileId = profile.Id, DisplayName = "Buyer", Role = MemberRole.Buyer }).Entity;
        await db.SaveChangesAsync();
        var home = new Property { MlsNumber = mls, StreetNumber = "100", StreetName = street, City = "Las Vegas", CreatedAt = Wednesday.AddDays(-30) };
        db.Properties.Add(home);
        await db.SaveChangesAsync();
        if (stage is not null)
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = stage.Value, Nickname = nickname, StageChangedAt = Wednesday.AddDays(-10) });
        if (rank is not null)
            db.Assessments.Add(new Assessment { MemberId = member.Id, PropertyId = home.Id, Rank = rank, UpdatedAt = Wednesday.AddDays(-10) });
        db.SourceListings.Add(new SourceListing { PropertyId = home.Id, Source = ListingSource.OneHome, SourceKey = "k" + mls, ListPrice = price, IsFavorite = true, FirstSeenAt = Wednesday.AddDays(-30), LastSeenAt = Wednesday });
        await db.SaveChangesAsync();
        return home.Id;
    }

    private static async Task EventAsync(Rig rig, int propertyId, ChangeEventKind kind, string? oldValue = null, string? newValue = null, TimeSpan? age = null)
    {
        await using var db = rig.Db();
        db.ChangeEvents.Add(new ChangeEvent { PropertyId = propertyId, Kind = kind, OldValue = oldValue, NewValue = newValue, DetectedAt = rig.Clock.Now - (age ?? TimeSpan.FromHours(3)) });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Sends_one_digest_describing_the_homes_and_marks_exactly_what_it_reported()
    {
        var rig = await NewRigAsync();
        var top = await HomeAsync(rig, "A1", rank: 1, nickname: "Clean Pink Spa");
        var low = await HomeAsync(rig, "A2", rank: 20);
        await EventAsync(rig, top, ChangeEventKind.PriceChange, "500000.00", "485000.00");
        await EventAsync(rig, low, ChangeEventKind.PriceChange, "500000.00", "490000.00"); // weekly, not today

        var result = await rig.RunAsync();

        Assert.Equal(DigestOutcome.Sent, result.Outcome);
        var message = Assert.Single(rig.Sender.Sent);
        Assert.Equal("Homey: 1 urgent", message.Subject);
        Assert.Contains("#1 Clean Pink Spa", message.Text);
        Assert.Contains("$485,000", message.Text);
        Assert.Contains("Clean Pink Spa", message.Html);

        await using var db = rig.Db();
        var run = await db.DigestRuns.SingleAsync();
        Assert.Equal((DigestStatus.Sent, "file", 1, 1), (run.Status, run.Channel, run.ItemCount, run.UrgentCount));
        var events = await db.ChangeEvents.OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(run.Id, events[0].DigestRunId);
        Assert.Null(events[1].DigestRunId);                                // held for Monday
    }

    [Fact]
    public async Task The_held_weekly_event_goes_out_on_the_weekly_day()
    {
        var rig = await NewRigAsync(now: Monday);
        var low = await HomeAsync(rig, "A2", rank: 20);
        await EventAsync(rig, low, ChangeEventKind.PriceChange, "500000.00", "490000.00");

        var result = await rig.RunAsync();

        Assert.Equal(DigestOutcome.Sent, result.Outcome);
        Assert.Contains("WEEKLY SUMMARY", rig.Sender.Sent[0].Text);
    }

    [Fact]
    public async Task A_second_run_has_nothing_to_send_because_events_are_reported_once()
    {
        var rig = await NewRigAsync();
        var id = await HomeAsync(rig, "A1", rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket);
        Assert.Equal(DigestOutcome.Sent, (await rig.RunAsync()).Outcome);
        Assert.Equal(DigestOutcome.NothingToSend, (await rig.RunAsync()).Outcome);
        Assert.Single(rig.Sender.Sent);
    }

    [Fact]
    public async Task A_failed_delivery_is_recorded_leaves_events_unreported_and_is_retried_next_time()
    {
        var rig = await NewRigAsync();
        var id = await HomeAsync(rig, "A1", rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket);
        rig.Sender.Throw = new IOException("disk full");

        var failed = await rig.RunAsync();
        Assert.Equal(DigestOutcome.Failed, failed.Outcome);
        await using (var db = rig.Db())
        {
            Assert.Equal(DigestStatus.Failed, (await db.DigestRuns.SingleAsync()).Status);
            Assert.Null((await db.ChangeEvents.SingleAsync()).DigestRunId);
        }

        rig.Sender.Throw = null;
        Assert.Equal(DigestOutcome.Sent, (await rig.RunAsync()).Outcome);
        Assert.Contains("Back on the market", rig.Sender.Sent.Single().Text);
    }

    [Fact]
    public async Task Preview_builds_the_digest_but_sends_nothing_and_marks_nothing()
    {
        var rig = await NewRigAsync();
        var id = await HomeAsync(rig, "A1", rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket);

        var result = await rig.RunAsync(preview: true);

        Assert.Equal(DigestOutcome.Preview, result.Outcome);
        Assert.Single(result.Report!.Urgent);
        Assert.Empty(rig.Sender.Sent);
        await using var db = rig.Db();
        Assert.Empty(db.DigestRuns);
        Assert.Null((await db.ChangeEvents.SingleAsync()).DigestRunId);
    }

    [Fact]
    public async Task Nothing_changed_and_everything_healthy_sends_nothing_and_records_nothing()
    {
        var rig = await NewRigAsync();
        await HomeAsync(rig, "A1", rank: 1);
        Assert.Equal(DigestOutcome.NothingToSend, (await rig.RunAsync()).Outcome);
        await using var db = rig.Db();
        Assert.Empty(db.DigestRuns);
    }

    [Fact]
    public async Task A_rejected_link_is_worth_a_digest_even_with_no_changes()
    {
        var rig = await NewRigAsync(recentOkSync: false);
        await using (var db = rig.Db())
        {
            db.SyncRuns.Add(new SyncRun { Trigger = SyncTrigger.Daily, StartedAt = rig.Clock.Now.AddHours(-1), Status = SyncStatus.NeedsNewLink, Error = "Ask the agent for a new link." });
            await db.SaveChangesAsync();
        }
        var result = await rig.RunAsync();
        Assert.Equal(DigestOutcome.Sent, result.Outcome);
        Assert.Contains("new link", rig.Sender.Sent.Single().Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Disabled_does_nothing()
    {
        var rig = await NewRigAsync(tweak: o => o.Enabled = false);
        var id = await HomeAsync(rig, "A1", rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket);
        Assert.Equal(DigestOutcome.Disabled, (await rig.RunAsync()).Outcome);
        Assert.Empty(rig.Sender.Sent);
    }

    [Fact]
    public async Task Passed_homes_never_appear()
    {
        var rig = await NewRigAsync();
        var id = await HomeAsync(rig, "P1", Stage.Passed, rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket);
        Assert.Equal(DigestOutcome.NothingToSend, (await rig.RunAsync()).Outcome);
    }

    [Fact]
    public async Task Events_older_than_the_window_are_ignored_so_a_reconsidered_home_does_not_replay_old_news()
    {
        var rig = await NewRigAsync(tweak: o => o.MaxEventAgeDays = 14);
        var id = await HomeAsync(rig, "A1", rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket, age: TimeSpan.FromDays(30));
        Assert.Equal(DigestOutcome.NothingToSend, (await rig.RunAsync()).Outcome);
    }

    [Fact]
    public async Task Rank_is_the_best_rank_any_buyer_gave_and_unranked_homes_fall_back_to_the_address()
    {
        var rig = await NewRigAsync();
        var ranked = await HomeAsync(rig, "A1", rank: 3, nickname: null);
        await using (var db = rig.Db())
        {
            var second = db.Members.Add(new Member { SearchProfileId = (await db.SearchProfiles.FirstAsync()).Id, DisplayName = "Partner", Role = MemberRole.Buyer }).Entity;
            await db.SaveChangesAsync();
            db.Assessments.Add(new Assessment { MemberId = second.Id, PropertyId = ranked, Rank = 1, UpdatedAt = Wednesday });
            await db.SaveChangesAsync();
        }
        await EventAsync(rig, ranked, ChangeEventKind.BackOnMarket);

        await rig.RunAsync();

        var text = rig.Sender.Sent.Single().Text;
        Assert.Contains("#1 100 Fixture, Las Vegas", text);               // best rank 1; no nickname so the address stands in
    }

    [Fact]
    public async Task A_new_favorite_with_no_decision_row_is_reported_and_counted_as_waiting()
    {
        var rig = await NewRigAsync();
        var id = await HomeAsync(rig, "N1", stage: null);
        await EventAsync(rig, id, ChangeEventKind.Favorited);

        await rig.RunAsync();

        var text = rig.Sender.Sent.Single().Text;
        Assert.Contains("New favorite on OneHome", text);
        Assert.Contains("1 new favorite waiting", text);
    }

    [Fact]
    public async Task An_unknown_channel_fails_loudly_without_marking_events()
    {
        var rig = await NewRigAsync(tweak: o => o.Channels = ["carrier-pigeon"]);
        var id = await HomeAsync(rig, "A1", rank: 1);
        await EventAsync(rig, id, ChangeEventKind.BackOnMarket);
        var result = await rig.RunAsync();
        Assert.Equal(DigestOutcome.Failed, result.Outcome);
        Assert.Contains("carrier-pigeon", result.Message);
        await using var db = rig.Db();
        Assert.Null((await db.ChangeEvents.SingleAsync()).DigestRunId);
    }
}

public class SenderTests
{
    [Fact]
    public async Task The_file_sender_writes_a_text_and_an_html_copy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "homey-digest-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sender = new FileDigestSender(dir, new TestClock(new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.Zero)));
            await sender.SendAsync(new DigestMessage("Homey: 1 urgent", "plain body", "<html>html body</html>"));
            var files = Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).OrderBy(f => f).ToArray();
            Assert.Equal(new[] { "digest-20261209-153000.html", "digest-20261209-153000.txt" }, files);
            Assert.Contains("plain body", File.ReadAllText(Path.Combine(dir, "digest-20261209-153000.txt")));
            Assert.Contains("html body", File.ReadAllText(Path.Combine(dir, "digest-20261209-153000.html")));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_email_message_has_both_parts_and_the_configured_addresses()
    {
        var smtp = new SmtpOptions { Host = "smtp.example.invalid", From = "homey@example.invalid", To = "me@example.invalid" };
        using var mail = SmtpDigestSender.BuildMessage(smtp, new DigestMessage("Homey: 2 urgent", "plain", "<p>html</p>"));
        Assert.Equal("Homey: 2 urgent", mail.Subject);
        Assert.Equal("homey@example.invalid", mail.From!.Address);
        Assert.Equal("me@example.invalid", Assert.Single(mail.To).Address);
        Assert.Equal(2, mail.AlternateViews.Count);
        Assert.Contains(mail.AlternateViews, v => v.ContentType.MediaType == "text/plain");
        Assert.Contains(mail.AlternateViews, v => v.ContentType.MediaType == "text/html");
    }

    [Theory]
    [InlineData("", "a@b.invalid", "c@d.invalid")]
    [InlineData("smtp.example.invalid", "", "c@d.invalid")]
    [InlineData("smtp.example.invalid", "a@b.invalid", "")]
    public void An_incomplete_email_setup_is_rejected_before_anything_is_sent(string host, string from, string to) =>
        Assert.Throws<InvalidOperationException>(() => new SmtpDigestSender(new SmtpOptions { Host = host, From = from, To = to }));

    [Fact]
    public void Senders_are_picked_by_channel_name()
    {
        var o = new DigestOptions { Channels = ["file", "email"], OutputFolder = "x", Smtp = new SmtpOptions { Host = "h.invalid", From = "a@b.invalid", To = "c@d.invalid" } };
        var senders = DigestSenders.Create(o, TimeProvider.System);
        Assert.Equal(["file", "email"], senders.Select(s => s.Channel));
    }

    [Fact]
    public void Email_without_settings_is_a_clear_startup_error() =>
        Assert.Throws<InvalidOperationException>(() => DigestSenders.Create(new DigestOptions { Channels = ["email"] }, TimeProvider.System));
}
