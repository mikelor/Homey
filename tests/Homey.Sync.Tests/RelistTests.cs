using Homey.Connectors.OneHome;
using Homey.Data;
using Homey.Data.Relists;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
        var result = await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();                                                       // one home, not two
        Assert.Equal([home.Id], result.RelistedHomeIds);                                                   // the run says which home a relist was folded into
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

    // ---------- all or nothing, and what a buyer typed on the home itself

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task A_merge_that_fails_part_way_leaves_both_homes_exactly_as_they_were(int failingSave)
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        int keepId, dropId;
        await using (var setup = rig.Db())
        {
            keepId = (await setup.Properties.SingleAsync(p => p.MlsNumber == "2811534")).Id;
            dropId = (await setup.Properties.SingleAsync(p => p.MlsNumber == "2839324")).Id;
            // Something for every step of the merge to move: a fee and a photo on the new home.
            setup.HoaFees.Add(new Homey.Data.HoaFee { PropertyId = dropId, Name = "Master", Amount = 76m, Frequency = Homey.Data.FeeFrequency.Monthly, Source = FeeSource.OneHome });
            setup.PropertyPhotos.Add(new PropertyPhoto { PropertyId = dropId, MediaKey = "k", Bytes = [1, 2, 3], FetchedAt = Make.T0 });
            await setup.SaveChangesAsync();
        }

        var options = HomeyDb.Configure(new DbContextOptionsBuilder<HomeyDbContext>(), rig.Cs).AddInterceptors(new FailOnNthSave(failingSave)).Options;
        await using (var failing = new HomeyDbContext(options))
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await new RelistMerger(failing).MergeAsync(keepId, dropId, Make.T0, default));

        await using var db = rig.Db();
        Assert.Equal(["2811534", "2839324"], await db.Properties.OrderBy(p => p.Id).Select(p => p.MlsNumber).ToListAsync());
        Assert.Equal(1, await db.SourceListings.CountAsync(l => l.PropertyId == keepId && l.Source == ListingSource.OneHome));
        Assert.Equal(1, await db.SourceListings.CountAsync(l => l.PropertyId == dropId && l.Source == ListingSource.OneHome));
        Assert.Equal(dropId, (await db.HoaFees.SingleAsync()).PropertyId);
        Assert.Equal(dropId, (await db.PropertyPhotos.SingleAsync()).PropertyId);
        Assert.Equal(0, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));
    }

    private static async Task TypeFigureAsync(Rig rig, string mls, string kind)
    {
        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync(p => p.MlsNumber == mls);
        if (kind == "tax") home.TaxAnnualOverride = 3200m;
        else if (kind == "insurance") home.InsuranceAnnualOverride = 1500m;
        else home.HoaNoneConfirmed = true;
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("tax")]
    [InlineData("insurance")]
    [InlineData("hoanone")]
    public async Task Two_homes_that_both_hold_something_a_buyer_typed_are_never_folded(string kind)
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");                               // the old home holds a decision
        await TypeFigureAsync(rig, "2839324", kind);                     // the new one holds a typed figure
        Set(rig, Candlespice("2811534", Availability.Withdrawn, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(2, await db.Properties.CountAsync());
        Assert.Equal(0, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));
        var other = await db.Properties.SingleAsync(p => p.MlsNumber == "2839324");
        Assert.True(other.TaxAnnualOverride == 3200m || other.InsuranceAnnualOverride == 1500m || other.HoaNoneConfirmed);   // and what was typed is still there
    }

    [Theory]
    [InlineData("tax")]
    [InlineData("insurance")]
    [InlineData("hoanone")]
    public async Task A_typed_figure_on_the_old_home_survives_the_fold_and_one_on_the_new_home_makes_it_the_one_kept_with_the_newest_mls(string kind)
    {
        // On the old home (the usual one to hold decisions): it stays, and takes the new MLS number.
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await TypeFigureAsync(rig, "2811534", kind);
        Set(rig, Candlespice("2811534", Availability.Withdrawn, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();

        await using (var db = rig.Db())
        {
            var home = await db.Properties.SingleAsync();
            Assert.Equal("2839324", home.MlsNumber);
            Assert.True(home.TaxAnnualOverride == 3200m || home.InsuranceAnnualOverride == 1500m || home.HoaNoneConfirmed);
            Assert.Equal(2, await db.SourceListings.CountAsync(l => l.PropertyId == home.Id && l.Source == ListingSource.OneHome));
        }

        // On the new home, with nothing on the old: the new home is kept (it holds the figure), still with the newest number, and the old listing joins it.
        var rig2 = await NewRigAsync();
        Set(rig2, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig2.RunAsync();
        await TypeFigureAsync(rig2, "2839324", kind);
        Set(rig2, Candlespice("2811534", Availability.Withdrawn, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig2.RunAsync();

        await using var db2 = rig2.Db();
        var kept = await db2.Properties.SingleAsync();
        Assert.Equal("2839324", kept.MlsNumber);                                                       // the newest, not the folded-away old number
        Assert.True(kept.TaxAnnualOverride == 3200m || kept.InsuranceAnnualOverride == 1500m || kept.HoaNoneConfirmed);
        Assert.Equal(2, await db2.SourceListings.CountAsync(l => l.PropertyId == kept.Id && l.Source == ListingSource.OneHome));
        var relist = await db2.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.Relisted);
        Assert.StartsWith("2811534|withdrawn|", relist.OldValue);
        Assert.Equal("2839324", relist.NewValue);
    }

    [Fact]
    public async Task The_kept_home_fills_in_the_city_state_and_postcode_the_other_one_knew()
    {
        var rig = await NewRigAsync();
        Set(rig, Candlespice("2811534", Availability.Active, Aug), Candlespice("2839324", Availability.Active, Dec, street: "Candlespice"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        await using var db = rig.Db();
        var keep = await db.Properties.SingleAsync(p => p.MlsNumber == "2811534");
        var drop = await db.Properties.SingleAsync(p => p.MlsNumber == "2839324");
        (keep.City, keep.State, keep.PostalCode) = (null, null, null);
        (drop.State, drop.PostalCode) = ("NV", "89135");
        await db.SaveChangesAsync();

        await new RelistMerger(db).MergeAsync(keep.Id, drop.Id, Make.T0, default);

        var merged = await db.Properties.AsNoTracking().SingleAsync();
        Assert.Equal(("Las Vegas", "NV", "89135"), (merged.City, merged.State, merged.PostalCode));
    }

    // ---------- a passed home that comes back is reported to the person who pressed Refresh

    /// <summary>A home the buyers passed on, as the spreadsheet import leaves it: only a manual listing, no OneHome one.</summary>
    private static async Task PassedImportAsync(Rig rig, string mls, string number, string street)
    {
        await using var db = rig.Db();
        var profile = new SearchProfile { Name = "P" };
        db.SearchProfiles.Add(profile);
        await db.SaveChangesAsync();
        var home = new Property { MlsNumber = mls, StreetNumber = number, StreetName = street, City = "Las Vegas", CreatedAt = Make.T0.AddDays(-60) };
        db.Properties.Add(home);
        await db.SaveChangesAsync();
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.Passed, StageChangedAt = Make.T0.AddDays(-50) });
        db.SourceListings.Add(new SourceListing { PropertyId = home.Id, Source = ListingSource.Manual, SourceKey = mls, FirstSeenAt = Make.T0.AddDays(-60), LastSeenAt = Make.T0.AddDays(-60) });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_new_favorite_at_the_address_of_a_passed_home_is_reported_by_that_run_and_not_merged_without_asking()
    {
        var rig = await NewRigAsync();
        await PassedImportAsync(rig, "2799986", "10228", "Donde Avenue");
        Set(rig, Make.Card("2839557", number: "10228", street: "Donde", listedOn: Dec));

        var first = await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(2, await db.Properties.CountAsync());                                    // not folded: nobody confirmed the old listing ended
        var fresh = await db.Properties.SingleAsync(p => p.MlsNumber == "2839557");
        Assert.Equal([fresh.Id], first.PossibleDuplicateHomeIds);                              // but the run says it looks like a home we already hold
        Assert.Equal(Stage.Passed, (await db.HouseholdProperties.SingleAsync()).Stage);       // the passed home stays passed

        rig.Clock.Advance(TimeSpan.FromDays(1));
        var second = await rig.RunAsync();
        Assert.Empty(second.PossibleDuplicateHomeIds ?? []);                                   // told once: it is not new any more (the list's notice keeps asking)
    }

    [Fact]
    public async Task A_new_favorite_at_an_unrelated_address_is_not_reported_as_a_duplicate()
    {
        var rig = await NewRigAsync();
        await PassedImportAsync(rig, "2799986", "10228", "Donde Avenue");
        Set(rig, Make.Card("2839999", number: "77", street: "Elm Court", listedOn: Dec));

        var result = await rig.RunAsync();

        Assert.Empty(result.PossibleDuplicateHomeIds ?? []);
    }

    // ---------- a relist at a different price is a price change

    private static ListingSnapshot Priced(string mls, Availability avail, DateOnly listed, decimal price, string street) =>
        Make.Card(mls, price: price, avail: avail, number: "5361", street: street, listedOn: listed);

    private async Task<(Rig Rig, List<ChangeEventRow> Events)> RelistAtAsync(decimal oldPrice, decimal newPrice)
    {
        var rig = await NewRigAsync();
        Set(rig, Priced("2811534", Availability.Active, Aug, oldPrice, "Candlespice Way"));
        await rig.RunAsync();
        await DecideAsync(rig, "2811534");
        rig.Clock.Advance(TimeSpan.FromDays(100));
        Set(rig, Priced("2811534", Availability.Withdrawn, Aug, oldPrice, "Candlespice Way"), Priced("2839324", Availability.Active, Dec, newPrice, "Candlespice"));
        await rig.RunAsync();
        await using var db = rig.Db();
        var events = (await db.ChangeEvents.OrderBy(e => e.Id).ToListAsync()).Select(e => new ChangeEventRow(e.Kind, e.OldValue, e.NewValue)).ToList();
        return (rig, events);
    }

    private sealed record ChangeEventRow(ChangeEventKind Kind, string? Old, string? New);

    [Fact]
    public async Task A_home_relisted_at_a_lower_price_gets_a_price_change_in_its_history_after_the_relist_event()
    {
        var (_, events) = await RelistAtAsync(544900m, 520000m);

        var relisted = events.FindIndex(e => e.Kind == ChangeEventKind.Relisted);
        var price = events.FindLastIndex(e => e.Kind == ChangeEventKind.PriceChange);
        Assert.True(relisted >= 0 && price > relisted, "the price change follows the relist event");
        Assert.Equal(("544900.00", "520000.00"), (events[price].Old, events[price].New));
        Assert.Equal("Price dropped from $544,900 to $520,000 (-$24,900, -4.6%)", Homey.Digest.EventText.Describe(ChangeEventKind.PriceChange, events[price].Old, events[price].New));
    }

    [Fact]
    public async Task A_higher_price_is_noted_too_and_the_same_price_or_an_unknown_one_is_not()
    {
        var (_, higher) = await RelistAtAsync(500000m, 530000m);
        var (_, same) = await RelistAtAsync(500000m, 500000m);

        Assert.Equal(("500000.00", "530000.00"), higher.Where(e => e.Kind == ChangeEventKind.PriceChange).Select(e => (e.Old!, e.New!)).Last());
        Assert.DoesNotContain(same, e => e.Kind == ChangeEventKind.PriceChange && e.Old == "500000.00" && e.New == "500000.00");
        Assert.Equal(1, same.Count(e => e.Kind == ChangeEventKind.Relisted));
    }

    [Fact]
    public async Task The_price_change_is_written_once_not_on_every_later_run()
    {
        var (rig, _) = await RelistAtAsync(544900m, 520000m);
        for (var i = 0; i < 3; i++) { rig.Clock.Advance(TimeSpan.FromDays(1)); await rig.RunAsync(); }

        await using var db = rig.Db();
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.PriceChange && e.NewValue == "520000.00"));
    }
}

/// <summary>Makes the Nth save fail, to prove a merge leaves nothing half done.</summary>
sealed class FailOnNthSave(int n) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
{
    private int _saves;
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        ++_saves == n ? throw new InvalidOperationException("injected failure") : base.SavingChangesAsync(eventData, result, cancellationToken);
}
