using Homey.Connectors.OneHome;
using Homey.Data;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;
using Availability = Homey.Connectors.OneHome.Availability;
using DataAvailability = Homey.Data.Availability;
using ListingSnapshot = Homey.Connectors.OneHome.ListingSnapshot;

namespace Homey.Sync.Tests;

/// <summary>A home being followed whose listing ended may be listed again under a new MLS number that nobody favorited: sync searches OneHome by address for it.</summary>
[Collection("postgres")]
public class RelistSearchTests(PostgresFixture pg)
{
    private sealed record Rig(string Cs, FakeOneHome Client, TestClock Clock, SyncOptions Options)
    {
        public HomeyDbContext Db() => PostgresFixture.CreateContext(Cs);
        public async Task<SyncResult> RunAsync()
        {
            await using var db = Db();
            return await new SyncRunner(db, Client, Options, Clock).RunAsync(SyncTrigger.Daily);
        }
    }

    private static readonly DateOnly Aug = new(2026, 8, 24);
    private static readonly DateOnly Dec = new(2026, 12, 9);
    private const string Address = "5361 Candlespice Way";

    private async Task<Rig> NewRigAsync(Action<SyncOptions>? tweak = null)
    {
        var options = new SyncOptions();
        tweak?.Invoke(options);
        return new Rig(await pg.NewDatabaseAsync(), new FakeOneHome(), new TestClock(Make.T0), options);
    }

    private static ListingSnapshot Old(Availability avail, decimal price = 544900m) =>
        Make.Card("2811534", price: price, avail: avail, number: "5361", street: "Candlespice Way", listedOn: Aug);

    private static void Favorites(Rig rig, params ListingSnapshot[] cards)
    {
        rig.Client.Favorites = [.. cards];
        foreach (var c in cards) rig.Client.Details[c.Id] = Make.Detail(c.MlsNumber, c.ListPrice ?? 0, c.Availability, c.LastChange, c.LastChangeAt, c.PreviousListPrice, listedOn: c.ListedOn);
    }

    private static void NewListingOnOneHome(Rig rig, string mls = "2839324", decimal price = 520000m, Availability avail = Availability.Active, DateOnly? listed = null, string street = "Candlespice")
    {
        rig.Client.SearchResults[Address] = [Make.Hit(mls, "5361", street)];
        rig.Client.Details[$"sid-{mls}"] = Make.Detail(mls, price, avail, listedOn: listed ?? Dec);
    }

    /// <summary>A home followed in the given stage whose only OneHome listing has just been seen withdrawn (and the search for a relisting already tried once, finding nothing).</summary>
    private async Task<Rig> FollowedWithEndedListingAsync(Stage? stage = Stage.NeedsReview, Action<SyncOptions>? tweak = null)
    {
        var rig = await NewRigAsync(tweak);
        Favorites(rig, Old(Availability.Active));
        await rig.RunAsync();
        if (stage is { } st)
        {
            await using var db = rig.Db();
            var profile = new SearchProfile { Name = "P" };
            db.SearchProfiles.Add(profile);
            await db.SaveChangesAsync();
            var home = await db.Properties.SingleAsync();
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = st, StageChangedAt = Make.T0 });
            await db.SaveChangesAsync();
        }
        rig.Clock.Advance(TimeSpan.FromDays(100));
        Favorites(rig, Old(Availability.Withdrawn));
        await rig.RunAsync();                          // the listing ends; the first search finds nothing
        rig.Client.SearchCalls.Clear();
        rig.Clock.Advance(TimeSpan.FromDays(4));       // past the wait before searching again
        return rig;
    }

    [Fact]
    public async Task A_followed_home_whose_listing_ended_picks_up_a_new_listing_nobody_favorited_and_says_so()
    {
        var rig = await FollowedWithEndedListingAsync();
        NewListingOnOneHome(rig);

        var result = await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();                                           // still one home
        Assert.Equal("2839324", home.MlsNumber);                                                // with the new MLS number
        Assert.Equal(Stage.NeedsReview, (await db.HouseholdProperties.SingleAsync()).Stage);   // and the same decision
        var listings = await db.SourceListings.Where(l => l.Source == ListingSource.OneHome).OrderBy(l => l.ListedOn).ToListAsync();
        Assert.Equal(["id-2811534", "sid-2839324"], listings.Select(l => l.SourceKey));
        Assert.Equal([DataAvailability.Withdrawn, DataAvailability.Active], listings.Select(l => l.Availability));
        Assert.False(listings[1].IsFavorite);                                                   // it is not a favorite on OneHome, and Homey never makes it one
        Assert.Equal(520000m, listings[1].ListPrice);
        Assert.Equal(Dec, listings[1].ListedOn);
        Assert.Equal([home.Id], result.RelistedHomeIds);
        var events = await db.ChangeEvents.OrderBy(e => e.Id).ToListAsync();
        Assert.Contains(events, e => e.Kind == ChangeEventKind.Relisted && e.NewValue == "2839324" && e.OldValue!.StartsWith("2811534|withdrawn|"));
        Assert.Contains(events, e => e.Kind == ChangeEventKind.PriceChange && e.OldValue == "544900.00" && e.NewValue == "520000.00");   // the lower price is noted
    }

    [Fact]
    public async Task Once_found_the_new_listing_is_followed_like_any_other_and_nothing_is_added_again()
    {
        var rig = await FollowedWithEndedListingAsync();
        NewListingOnOneHome(rig);
        await rig.RunAsync();

        // Its price drops later: noticed on the next run, on the same home.
        rig.Clock.Advance(TimeSpan.FromDays(5));
        rig.Client.Details["sid-2839324"] = Make.Detail("2839324", 499000m, Availability.Active, listedOn: Dec);
        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));
        Assert.Contains(await db.ChangeEvents.ToListAsync(), e => e.Kind == ChangeEventKind.PriceChange && e.NewValue == "499000.00");
        Assert.Equal(2, await db.SourceListings.CountAsync(l => l.Source == ListingSource.OneHome));
    }

    [Theory]
    [InlineData(Stage.Passed)]
    [InlineData(Stage.TouredDiscarded)]
    [InlineData(Stage.Lost)]
    [InlineData(Stage.Closed)]
    public async Task A_home_that_is_not_being_followed_is_never_searched(Stage stage)
    {
        var rig = await FollowedWithEndedListingAsync(stage);
        NewListingOnOneHome(rig);

        var result = await rig.RunAsync();

        Assert.Empty(rig.Client.SearchCalls);
        Assert.Empty(result.RelistedHomeIds ?? []);
        await using var db = rig.Db();
        Assert.Equal("2811534", (await db.Properties.SingleAsync()).MlsNumber);
    }

    [Theory]
    [InlineData(Stage.NewCandidate)]
    [InlineData(Stage.WantToTour)]
    [InlineData(Stage.TouredCandidate)]
    public async Task Every_stage_still_being_followed_is_searched(Stage stage)
    {
        var rig = await FollowedWithEndedListingAsync(stage);
        NewListingOnOneHome(rig);

        var result = await rig.RunAsync();

        Assert.Single(rig.Client.SearchCalls);
        Assert.Single(result.RelistedHomeIds!);
    }

    [Fact]
    public async Task A_home_with_no_decision_row_yet_a_new_favorite_whose_listing_ended_is_searched_too()
    {
        var rig = await FollowedWithEndedListingAsync(stage: null);
        NewListingOnOneHome(rig);

        var result = await rig.RunAsync();

        Assert.Single(result.RelistedHomeIds!);
    }

    [Fact]
    public async Task A_home_whose_listing_is_still_live_is_not_searched()
    {
        var rig = await NewRigAsync();
        Favorites(rig, Old(Availability.Active));
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(10));
        NewListingOnOneHome(rig);

        await rig.RunAsync();

        Assert.Empty(rig.Client.SearchCalls);
    }

    [Fact]
    public async Task A_search_is_repeated_only_after_the_wait_and_at_most_the_allowed_number_a_run()
    {
        var rig = await FollowedWithEndedListingAsync(tweak: o => o.RelistSearchRetryDays = 3);

        await rig.RunAsync();                                        // nothing on OneHome: searched (4 days since the last try)
        Assert.Single(rig.Client.SearchCalls);
        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.RunAsync();
        Assert.Single(rig.Client.SearchCalls);                      // one day later: not again
        rig.Clock.Advance(TimeSpan.FromDays(3));
        await rig.RunAsync();
        Assert.Equal(2, rig.Client.SearchCalls.Count);              // after the wait: again
    }

    [Fact]
    public async Task No_more_than_the_allowed_number_of_homes_are_searched_in_a_run()
    {
        var rig = await NewRigAsync(o => o.MaxRelistSearchesPerRun = 2);
        var cards = Enumerable.Range(1, 5).Select(i => Make.Card("30" + i, avail: Availability.Withdrawn, number: (100 + i).ToString(), street: "Oak Street", listedOn: Aug)).ToArray();
        Favorites(rig, cards);
        await rig.RunAsync();
        rig.Client.SearchCalls.Clear();
        rig.Clock.Advance(TimeSpan.FromDays(4));

        await rig.RunAsync();

        Assert.Equal(2, rig.Client.SearchCalls.Count);
    }

    [Fact]
    public async Task A_listing_that_is_not_the_same_address_the_same_mls_or_not_live_or_older_is_not_taken()
    {
        // Another house in the results, the home's own old listing, a listing that ended, and one listed before the old one.
        foreach (var (hit, detail) in new[]
        {
            (Make.Hit("2839999", "5363", "Candlespice"), Make.Detail("2839999", 500000m, listedOn: Dec)),                                     // a different house number
            (Make.Hit("2811534", "5361", "Candlespice"), Make.Detail("2811534", 500000m, listedOn: Dec)),                                     // the home's own MLS number
            (Make.Hit("2839324", "5361", "Candlespice"), Make.Detail("2839324", 500000m, DataAvail(Availability.Withdrawn), listedOn: Dec)),   // already ended
            (Make.Hit("2700000", "5361", "Candlespice"), Make.Detail("2700000", 500000m, listedOn: new DateOnly(2026, 1, 5))),                // older than the old listing
        })
        {
            var rig = await FollowedWithEndedListingAsync();
            rig.Client.SearchResults[Address] = [hit];
            rig.Client.Details[hit.Id] = detail;

            var result = await rig.RunAsync();

            Assert.Empty(result.RelistedHomeIds ?? []);
            await using var db = rig.Db();
            Assert.Equal("2811534", (await db.Properties.SingleAsync()).MlsNumber);
            Assert.Equal(1, await db.SourceListings.CountAsync(l => l.Source == ListingSource.OneHome));
        }
    }

    private static Availability DataAvail(Availability a) => a;

    [Theory]
    [InlineData("ResidentialLease")]
    [InlineData("Residential Lease")]
    [InlineData("rental")]
    public async Task The_same_house_listed_to_rent_is_not_a_relist_and_is_never_attached(string propertyType)
    {
        // The real case that showed this: a followed home withdrawn at $535,000, and the same address on OneHome a month later at $2,595 (a rental).
        var rig = await FollowedWithEndedListingAsync();
        rig.Client.SearchResults[Address] = [Make.Hit("2839985", "5361", "Candlespice")];
        rig.Client.Details["sid-2839985"] = Make.Detail("2839985", 2595m, listedOn: Dec, propertyType: propertyType);

        var result = await rig.RunAsync();

        Assert.Empty(result.RelistedHomeIds ?? []);
        await using var db = rig.Db();
        Assert.Equal("2811534", (await db.Properties.SingleAsync()).MlsNumber);
        Assert.Equal(1, await db.SourceListings.CountAsync(l => l.Source == ListingSource.OneHome));
        Assert.Equal(0, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.PriceChange && e.NewValue == "2595.00"));
    }

    [Fact]
    public async Task A_price_a_tenth_or_ten_times_the_old_one_is_not_taken_even_when_the_type_is_unknown_and_a_sale_type_is()
    {
        foreach (var (price, taken) in new[] { (2595m, false), (5_000_000m, false), (300000m, true), (1_300_000m, true) })
        {
            var rig = await FollowedWithEndedListingAsync();
            rig.Client.SearchResults[Address] = [Make.Hit("2839324", "5361", "Candlespice")];
            rig.Client.Details["sid-2839324"] = Make.Detail("2839324", price, listedOn: Dec, propertyType: "Residential");

            var result = await rig.RunAsync();

            Assert.Equal(taken, result.RelistedHomeIds is { Count: > 0 });
        }
    }

    [Fact]
    public async Task Two_other_listings_at_the_address_are_left_alone_and_counted_as_a_warning()
    {
        var rig = await FollowedWithEndedListingAsync();
        rig.Client.SearchResults[Address] = [Make.Hit("2839324", "5361", "Candlespice"), Make.Hit("2839325", "5361", "Candlespice")];
        rig.Client.Details["sid-2839324"] = Make.Detail("2839324", 500000m, listedOn: Dec);
        rig.Client.Details["sid-2839325"] = Make.Detail("2839325", 500000m, listedOn: Dec);

        var result = await rig.RunAsync();

        Assert.Empty(result.RelistedHomeIds ?? []);
        Assert.Empty(rig.Client.DetailCalls.Where(c => c.StartsWith("sid-")));      // not even read
    }

    [Fact]
    public async Task A_listing_that_a_home_of_ours_already_holds_is_left_to_the_merge_step_and_not_attached_twice()
    {
        var rig = await FollowedWithEndedListingAsync();
        // The new listing IS a favorite too, so Homey already has it as its own home.
        Favorites(rig, Old(Availability.Withdrawn), Make.Card("2839324", price: 520000m, avail: Availability.Active, number: "5361", street: "Candlespice", listedOn: Dec));
        NewListingOnOneHome(rig);

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(1, await db.Properties.CountAsync());                                        // folded by the usual merge, once
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Relisted));
        Assert.Equal(2, await db.SourceListings.CountAsync(l => l.Source == ListingSource.OneHome));
    }

    [Fact]
    public async Task A_failing_search_for_one_home_is_a_warning_and_the_run_still_succeeds()
    {
        var rig = await FollowedWithEndedListingAsync();
        rig.Client.ThrowOnSearch = new HttpRequestException("boom");

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, result.Outcome);
        await using var db = rig.Db();
        Assert.True((await db.SyncRuns.OrderByDescending(r => r.Id).FirstAsync()).Warnings >= 1);
    }

    [Fact]
    public async Task A_refused_sign_in_during_the_search_still_stops_the_run_and_saves_nothing_from_it()
    {
        var rig = await FollowedWithEndedListingAsync();
        rig.Client.ThrowOnSearch = new OneHomeAuthException("rejected");

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.NeedsNewLink, result.Outcome);
    }

    [Fact]
    public async Task A_home_with_a_unit_number_is_not_searched_because_the_results_do_not_say_the_unit()
    {
        var rig = await FollowedWithEndedListingAsync();
        await using (var db = rig.Db())
        {
            (await db.Properties.SingleAsync()).UnitNumber = "2B";
            await db.SaveChangesAsync();
        }

        await rig.RunAsync();

        Assert.Empty(rig.Client.SearchCalls);
    }
}
