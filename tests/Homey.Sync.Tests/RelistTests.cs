using Homey.Connectors.OneHome;
using Homey.Data;
using Homey.Data.Relists;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;
using Availability = Homey.Connectors.OneHome.Availability;
using DataAvailability = Homey.Data.Availability;
using ChangeEvent = Homey.Connectors.OneHome.ChangeEvent;
using ListingSnapshot = Homey.Connectors.OneHome.ListingSnapshot;

namespace Homey.Sync.Tests;

[Collection("postgres")]
public class RelistTests(PostgresFixture pg)
{
    private sealed record Rig(string Cs, FakeOneHome Client, TestClock Clock)
    {
        public HomeyDbContext Db() => PostgresFixture.CreateContext(Cs);
        public async Task<SyncResult> RunAsync()
        {
            await using var db = Db();
            return await new SyncRunner(db, Client, new SyncOptions(), Clock).RunAsync(SyncTrigger.Daily);
        }
    }

    private async Task<Rig> NewRigAsync() => new(await pg.NewDatabaseAsync(), new FakeOneHome(), new TestClock(Make.T0));

    private static ListingSnapshot Candlespice(string mls, Availability avail, DateOnly listed, string street = "Candlespice Way") =>
        Make.Card(mls, avail: avail, number: "5361", street: street, listedOn: listed, facts: new HomeFacts(3, 2.5m, 2173));

    private static void Set(Rig rig, params ListingSnapshot[] cards)
    {
        rig.Client.Favorites = [.. cards];
        foreach (var c in cards) rig.Client.Details[c.Id] = Make.Detail(c.MlsNumber, c.ListPrice ?? 0, c.Availability, c.LastChange, c.LastChangeAt, c.PreviousListPrice);
    }

    /// <summary>The buyers' decision on a home (as if they had sent it to review).</summary>
    private static async Task DecideAsync(Rig rig, string mls, Stage stage = Stage.NeedsReview)
    {
        await using var db = rig.Db();
        var profile = await db.SearchProfiles.FirstOrDefaultAsync();
        if (profile is null) { profile = new SearchProfile { Name = "P" }; db.SearchProfiles.Add(profile); await db.SaveChangesAsync(); }
        var home = await db.Properties.SingleAsync(p => p.MlsNumber == mls);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = stage, StageChangedAt = Make.T0 });
        db.StageHistories.Add(new StageHistory { SearchProfileId = profile.Id, PropertyId = home.Id, ToStage = stage, At = Make.T0, Note = "test" });
        await db.SaveChangesAsync();
    }

    private static readonly DateOnly Aug = new(2026, 8, 24);
    private static readonly DateOnly Dec = new(2026, 12, 9);

    // ---------- the address key

    [Theory]
    [InlineData("5361", "Candlespice Way", null, "5361", "Candlespice", null)]
    [InlineData("5361", "CANDLESPICE  Way.", null, "5361", "Candlespice", null)]
    [InlineData("9772", "Horse Back Cir", null, "9772", "Horse Back Circle", null)]
    [InlineData("100", "Fixture", "2", "100", "Fixture", "2")]
    public void The_same_house_written_two_ways_has_one_address_key(string n1, string s1, string? u1, string n2, string s2, string? u2)
    {
        Assert.Equal(AddressKey.Of(n1, s1, u1), AddressKey.Of(n2, s2, u2));
        Assert.NotNull(AddressKey.Of(n1, s1, u1));
    }

    [Theory]
    [InlineData("5361", "Candlespice Way", null, "5362", "Candlespice Way", null)]
    [InlineData("5361", "Candlespice Way", null, "5361", "Candlespice Court Two", null)]
    [InlineData("100", "Fixture", "2", "100", "Fixture", "3")]
    [InlineData("100", "Fixture", null, "100", "Fixture", "3")]
    public void Different_houses_and_units_have_different_keys(string n1, string s1, string? u1, string n2, string s2, string? u2) =>
        Assert.NotEqual(AddressKey.Of(n1, s1, u1), AddressKey.Of(n2, s2, u2));

    [Theory]
    [InlineData(null, "Way")]
    [InlineData("", "Way")]
    [InlineData("100", null)]
    [InlineData("100", "  ")]
    public void Not_enough_address_gives_no_key_so_nothing_is_ever_matched_on_it(string? number, string? street) => Assert.Null(AddressKey.Of(number, street));

    // ---------- certain relists are folded into one home

    [Fact]
    public async Task A_withdrawn_listing_and_a_new_one_at_the_same_address_become_one_home_with_the_buyers_decisions_and_a_relist_event()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        rig.Clock.Advance(TimeSpan.FromDays(100));

        // The old listing is withdrawn (and is still a favorite); a new MLS number appears for the same house.
        Set(rig, Candlespice("2811534", Availability.Withdrawn, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();                                                       // one home, not two
        Assert.Equal("2839324", home.MlsNumber);                                                              // it carries the new MLS number
        Assert.Equal(Stage.NeedsReview, (await db.HouseholdProperties.SingleAsync()).Stage);               // and the buyers' decision
        var listings = await db.SourceListings.Where(l => l.Source == ListingSource.OneHome).OrderBy(l => l.ListedOn).ToListAsync();
        Assert.Equal(["id-2811534", "id-2839324"], listings.Select(l => l.SourceKey));
        Assert.Equal([DataAvailability.Withdrawn, DataAvailability.Active], listings.Select(l => l.Availability));
        Assert.All(listings, l => Assert.Equal(home.Id, l.PropertyId));
        var relist = await db.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.Relisted);
        Assert.Equal("2839324", relist.NewValue);
        Assert.StartsWith("2811534|withdrawn|", relist.OldValue);
    }

    [Fact]
    public async Task The_old_listing_keeps_belonging_to_the_home_on_later_runs_and_no_second_home_appears()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        rig.Clock.Advance(TimeSpan.FromDays(100));
        Set(rig, Candlespice("2811534", Availability.Withdrawn, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();

        for (var i = 0; i < 3; i++) { rig.Clock.Advance(TimeSpan.FromDays(1)); await rig.RunAsync(); }

        await using var db = rig.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));        // said once, not every day
        Assert.Equal(2, await db.SourceListings.CountAsync(l => l.Source == ListingSource.OneHome));
        // Each listing is updated from its own card, never from its sibling's (the old one stays withdrawn, the new one stays active).
        var listings = await db.SourceListings.OrderBy(l => l.ListedOn).ToListAsync();
        Assert.Equal([DataAvailability.Withdrawn, DataAvailability.Active], listings.Select(l => l.Availability));
        Assert.Equal([Aug, Dec], listings.Select(l => l.ListedOn!.Value));
    }

    [Fact]
    public async Task Days_on_the_old_listing_stop_when_it_ended_and_the_event_says_how_long_it_ran()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        rig.Clock.Advance(TimeSpan.FromDays(100));
        // OneHome says the old listing was withdrawn 5 days before we noticed.
        var withdrawnAt = Make.T0.AddDays(95);
        Set(rig, Make.Card("2811534", avail: Availability.Withdrawn, number: "5361", street: "Candlespice Way", listedOn: Aug, at: withdrawnAt), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(30));
        await rig.RunAsync();

        await using var db = rig.Db();
        var all = await db.SourceListings.Select(l => new { l.SourceKey, l.ListedOn, l.EndedOn, l.Availability }).ToListAsync();
        Assert.True(all.Any(l => l.ListedOn == Aug), string.Join(" | ", all));
        var old = await db.SourceListings.FirstOrDefaultAsync(l => l.ListedOn == Aug);
        Assert.NotNull(old);
        Assert.Equal(DateOnly.FromDateTime(withdrawnAt.UtcDateTime), old!.EndedOn);                            // the day OneHome says, not the day we noticed and not today
        var relist = await db.ChangeEvents.FirstOrDefaultAsync(e => e.Kind == ChangeEventKind.Relisted);
        Assert.NotNull(relist);
        var days = int.Parse(relist.OldValue!.Split('|')[2]);
        Assert.Equal(old.EndedOn!.Value.DayNumber - Aug.DayNumber, days);
    }

    [Fact]
    public async Task A_second_home_at_an_address_that_is_still_live_is_not_folded_in_without_asking()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(2, await db.Properties.CountAsync());
        Assert.Equal(0, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));
        var question = await new RelistMerger(db).QuestionFor((await db.Properties.FirstAsync(p => p.MlsNumber == "2839324")).Id, default);
        Assert.NotNull(question);                                                                              // a question for the buyers instead
        Assert.False(question!.Certain);
    }

    [Fact]
    public async Task Two_homes_that_both_hold_decisions_are_never_folded_or_asked_about()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        await DecideAsync(rig, "2839324", Stage.NewCandidate);
        Set(rig, Candlespice("2811534", Availability.Withdrawn, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(2, await db.Properties.CountAsync());
        Assert.Empty(await new RelistMerger(db).FindAsync(default));
    }

    [Fact]
    public async Task Different_addresses_and_three_homes_at_one_address_are_left_alone()
    {
        var rig = await NewRigAsync();
        Set(rig,
            Make.Card("1", avail: Availability.Withdrawn, number: "10", street: "Oak Street"), Make.Card("2", avail: Availability.Active, number: "11", street: "Oak Street"),
            Make.Card("3", avail: Availability.Withdrawn, number: "20", street: "Elm Court"), Make.Card("4", avail: Availability.Withdrawn, number: "20", street: "Elm Ct"),
            Make.Card("5", avail: Availability.Active, number: "20", street: "Elm"));

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(5, await db.Properties.CountAsync());
        Assert.Equal(0, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));
    }

    [Fact]
    public async Task A_home_the_buyers_said_is_not_the_same_is_never_asked_about_again()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        await using var db = rig.Db();
        var ids = await db.Properties.Select(p => p.Id).ToListAsync();
        var merger = new RelistMerger(db);

        Assert.NotEmpty(await merger.FindAsync(default));
        await merger.DismissAsync(ids[1], ids[0], Make.T0, default);
        await merger.DismissAsync(ids[0], ids[1], Make.T0, default);                                           // twice is fine

        Assert.Empty(await merger.FindAsync(default));
        Assert.Equal(1, await db.RelistDismissals.CountAsync());
    }

    [Fact]
    public async Task Merging_by_hand_moves_the_new_listing_and_refuses_when_the_other_home_holds_decisions()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        await using var db = rig.Db();
        var keep = await db.Properties.SingleAsync(p => p.MlsNumber == "2811534");
        var drop = await db.Properties.SingleAsync(p => p.MlsNumber == "2839324");
        var merger = new RelistMerger(db);

        Assert.Null(await merger.MergeAsync(drop.Id, keep.Id, Make.T0, default));                              // the one with decisions can never be the one folded away
        var done = await merger.MergeAsync(keep.Id, drop.Id, Make.T0, default);

        Assert.NotNull(done);
        Assert.Equal(1, await db.Properties.CountAsync());
        Assert.Equal("2839324", (await db.Properties.SingleAsync()).MlsNumber);
    }
}
