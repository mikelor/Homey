using Homey.Connectors.OneHome;
using Homey.Data;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;
using ChangeEvent = Homey.Connectors.OneHome.ChangeEvent;

namespace Homey.Sync.Tests;

/// <summary>Imported homes that are not OneHome favorites get found by address and linked by exact MLS number.</summary>
[Collection("postgres")]
public class LinkingTests(PostgresFixture pg)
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

    private async Task<Rig> NewRigAsync(Action<SyncOptions>? tweak = null)
    {
        var options = new SyncOptions();
        tweak?.Invoke(options);
        return new Rig(await pg.NewDatabaseAsync(), new FakeOneHome(), new TestClock(Make.T0), options);
    }

    private static async Task<int> ImportedAsync(Rig rig, string mls, Stage stage, string? number = "100")
    {
        await using var db = rig.Db();
        var profile = await db.SearchProfiles.FirstOrDefaultAsync() ?? db.SearchProfiles.Add(new SearchProfile { Name = "P" }).Entity;
        var home = new Property { MlsNumber = mls, StreetNumber = number, StreetName = "Fixture", CreatedAt = Make.T0.AddDays(-1) };
        db.Properties.Add(home);
        await db.SaveChangesAsync();
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = stage, StageChangedAt = Make.T0.AddDays(-1) });
        await db.SaveChangesAsync();
        return home.Id;
    }

    private static void Findable(Rig rig, string mls, decimal price = 470000m, string address = "100 Fixture")
    {
        rig.Client.SearchResults[address] = [Make.Hit("OTHER-" + mls, "1000"), Make.Hit(mls)];
        rig.Client.Details[$"sid-{mls}"] = Make.Detail(mls, price) with { Id = $"sid-{mls}" };
    }

    [Fact]
    public async Task An_imported_home_that_is_not_a_favorite_is_found_by_address_and_linked_by_mls_number()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "Y1", Stage.WantToTour);
        Findable(rig, "Y1");

        var result = await rig.RunAsync();

        Assert.Equal(["100 Fixture"], rig.Client.SearchCalls);
        Assert.Equal(1, result.HomesLinked);
        await using var db = rig.Db();
        var listing = await db.SourceListings.SingleAsync(l => l.Source == ListingSource.OneHome);
        Assert.Equal(("sid-Y1", false, 470000m), (listing.SourceKey, listing.IsFavorite, listing.ListPrice));
        Assert.NotNull(listing.DetailRefreshedAt);
        Assert.Empty(db.ChangeEvents);                                  // linking is a baseline, not news
        Assert.Single(db.ListingSnapshots);
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);
        Assert.Equal(Make.T0, (await db.Properties.SingleAsync()).OneHomeLinkCheckedAt);
        Assert.Equal(1, (await db.SyncRuns.SingleAsync()).HomesLinked);
    }

    [Fact]
    public async Task A_linked_home_is_refreshed_later_and_a_price_drop_becomes_an_event()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "Y2", Stage.TouredCandidate);
        Findable(rig, "Y2", price: 470000m);
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Details["sid-Y2"] = Make.Detail("Y2", 455000m, change: ChangeEvent.PriceChange, at: rig.Clock.Now, previous: 470000m) with { Id = "sid-Y2" };
        rig.Client.SearchCalls.Clear();
        await rig.RunAsync();

        Assert.Empty(rig.Client.SearchCalls);                           // already linked: no search
        await using var db = rig.Db();
        var ev = await db.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.PriceChange);
        Assert.Equal(("470000.00", "455000.00"), (ev.OldValue, ev.NewValue));
    }

    [Fact]
    public async Task Linking_a_home_that_is_back_on_market_does_not_raise_an_alert()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "Y3", Stage.WantToTour);
        rig.Client.SearchResults["100 Fixture"] = [Make.Hit("Y3")];
        rig.Client.Details["sid-Y3"] = Make.Detail("Y3", change: ChangeEvent.BackOnMarket, at: Make.T0.AddDays(-2)) with { Id = "sid-Y3" };

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Empty(db.ChangeEvents);
    }

    [Fact]
    public async Task No_exact_mls_match_means_no_link_a_warning_and_no_daily_retry()
    {
        var rig = await NewRigAsync(o => o.LinkRetryDays = 7);
        await ImportedAsync(rig, "Y4", Stage.NewCandidate);
        rig.Client.SearchResults["100 Fixture"] = [Make.Hit("SOMEONE-ELSE")];   // same street, different MLS #

        var first = await rig.RunAsync();
        Assert.Equal(0, first.HomesLinked);
        await using (var db = rig.Db())
        {
            Assert.Empty(db.SourceListings.Where(l => l.Source == ListingSource.OneHome));
            Assert.Equal(1, (await db.SyncRuns.SingleAsync()).Warnings);
        }

        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.RunAsync();
        Assert.Single(rig.Client.SearchCalls);                          // not searched again the next day

        rig.Clock.Advance(TimeSpan.FromDays(7));
        await rig.RunAsync();
        Assert.Equal(2, rig.Client.SearchCalls.Count);                  // retried after a week
    }

    [Fact]
    public async Task Passed_and_discarded_homes_are_never_searched()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "P1", Stage.Passed);
        await ImportedAsync(rig, "P2", Stage.TouredDiscarded);
        await rig.RunAsync();
        Assert.Empty(rig.Client.SearchCalls);
    }

    [Fact]
    public async Task Favorites_are_matched_from_the_list_and_never_searched()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "F9", Stage.NewCandidate);
        rig.Client.Favorites.Add(Make.Card("F9"));
        rig.Client.Details["id-F9"] = Make.Detail("F9");
        await rig.RunAsync();
        Assert.Empty(rig.Client.SearchCalls);
    }

    [Fact]
    public async Task A_run_searches_at_most_the_configured_number_and_leaves_the_rest_for_next_time()
    {
        var rig = await NewRigAsync(o => o.MaxLinkSearchesPerRun = 2);
        foreach (var n in new[] { "1", "2", "3" })
        {
            await ImportedAsync(rig, "C" + n, Stage.NewCandidate, number: n);
            Findable(rig, "C" + n, address: $"{n} Fixture");
        }

        await rig.RunAsync();
        Assert.Equal(2, rig.Client.SearchCalls.Count);

        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.RunAsync();
        Assert.Equal(3, rig.Client.SearchCalls.Count);                  // only the third was still waiting
        await using var db = rig.Db();
        Assert.Equal(3, await db.SourceListings.CountAsync(l => l.Source == ListingSource.OneHome));
    }

    [Fact]
    public async Task A_home_with_no_street_number_is_skipped_with_a_warning()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "N1", Stage.NewCandidate, number: null);
        await rig.RunAsync();
        Assert.Empty(rig.Client.SearchCalls);
        Assert.Equal(1, (await rig.Db().SyncRuns.SingleAsync()).Warnings);
    }

    [Fact]
    public async Task A_block_while_searching_stops_the_run_as_blocked()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "B9", Stage.NewCandidate);
        rig.Client.ThrowOnSearch = new OneHomeBlockedException("OneHome blocked or rate-limited the request (HTTP 429). Stop and check before retrying.");
        var result = await rig.RunAsync();
        Assert.Equal(SyncOutcome.Blocked, result.Outcome);
    }
}
