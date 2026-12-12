using System.Net;
using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class RelistApiTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static async Task<int> CountPropertiesAsync(Seeder seed)
    {
        await using var db = seed.Db();
        return await db.Properties.CountAsync();
    }

    private static Task<HomeDetailDto> DetailAsync(HttpClient c, int id) => c.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{id}", Http.Json)!;

    /// <summary>The same house twice: the old MLS number (the buyers' decision on it) and a new one that is a plain favorite.</summary>
    private static async Task<(int Old, int New)> TwoListingsAsync(Seeder seed, Availability oldStatus)
    {
        var old = await seed.HomeAsync("2811534", "Candle", Stage.NeedsReview, street: "Candlespice Way", number: "5361", availability: oldStatus);
        var fresh = await seed.HomeAsync("2839324", nickname: null, stage: null, street: "Candlespice", number: "5361");
        return (old, fresh);
    }

    // ---------- the question

    [Fact]
    public async Task Two_homes_at_one_address_with_a_live_listing_are_put_to_the_buyers_as_a_question_on_both_pages()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var (old, fresh) = await TwoListingsAsync(seed, Availability.Active);

        var oldPage = await DetailAsync(client, old);
        var freshPage = await DetailAsync(client, fresh);

        Assert.Equal(fresh, oldPage.RelistQuestion!.OtherId);
        Assert.Equal("2839324", oldPage.RelistQuestion.OtherMls);
        Assert.Equal(old, freshPage.RelistQuestion!.OtherId);
        Assert.Null(oldPage.Relisted);
    }

    [Fact]
    public async Task Yes_merges_into_the_home_that_holds_the_decisions_adds_the_history_and_a_notice_and_ends_the_question()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var (old, fresh) = await TwoListingsAsync(seed, Availability.Active);

        // Answered from the new home's page: the old home (the one with the decisions) is what remains.
        var response = await client.PostAsync($"/api/homes/{fresh}/relist/merge", new RelistAnswerDto(old));
        var result = (await response.Content.ReadFromJsonAsync<RelistResultDto>(Http.Json))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(old, result.HomeId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/homes/{fresh}")).StatusCode);
        var page = await DetailAsync(client, old);
        Assert.Equal("2839324", page.MlsNumber);
        Assert.Equal("needs_review", page.Stage);                                                                   // the buyers' decision is untouched
        Assert.Null(page.RelistQuestion);
        Assert.NotNull(page.Relisted);
        Assert.Contains(page.Changes, c => c.Kind == "relisted" && c.Text.StartsWith("Relisted under MLS 2839324; the old listing, MLS "));
        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        Assert.Single(list.Relisted!);
        Assert.Equal(old, list.Relisted![0].HomeId);

        // The notice is about the household's homes, not the chip: this home is in Review, so the Active list does not hold it, but still says so.
        var active = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=active", Http.Json))!;
        Assert.DoesNotContain(active.Homes, h => h.Id == old);
        Assert.Equal(old, Assert.Single(active.Relisted!).HomeId);
    }

    [Fact]
    public async Task No_is_remembered_and_the_question_goes_away_on_both_pages()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var (old, fresh) = await TwoListingsAsync(seed, Availability.Active);

        var response = await client.PostAsync($"/api/homes/{old}/relist/not-same", new RelistAnswerDto(fresh));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null((await DetailAsync(client, old)).RelistQuestion);
        Assert.Null((await DetailAsync(client, fresh)).RelistQuestion);
        Assert.Equal(2, await CountPropertiesAsync(seed));
    }

    [Fact]
    public async Task Only_a_pair_homey_itself_finds_can_be_merged_and_a_home_that_is_not_theirs_is_not_found()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("R1", "A", street: "Oak Street", number: "1");
        var b = await seed.HomeAsync("R2", "B", street: "Elm Street", number: "2");
        var stranger = await seed.HomeAsync("R3", nickname: null, stage: null, favorite: false, street: "Oak Street", number: "1");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{a}/relist/merge", new RelistAnswerDto(b))).StatusCode);   // different addresses
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/homes/{a}/relist/merge", new RelistAnswerDto(stranger))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/homes/{a}/relist/not-same", new RelistAnswerDto(999999))).StatusCode);
        Assert.Equal(3, await CountPropertiesAsync(seed));
        Assert.Null((await DetailAsync(client, a)).RelistQuestion);                                               // and nothing is asked about a home that is not theirs
    }

    // ---------- days on market across listings

    [Fact]
    public async Task A_relisted_home_shows_the_sum_of_its_listings_days_with_each_part_and_speaks_with_the_live_listing()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var home = await seed.HomeAsync("D1", "Both", price: 500000m, availability: Availability.Withdrawn);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using (var db = seed.Db())
        {
            var oldListing = await db.SourceListings.SingleAsync(l => l.PropertyId == home);
            oldListing.ListedOn = today.AddDays(-100);
            oldListing.EndedOn = today.AddDays(-1);                      // ran 99 days
            db.SourceListings.Add(new SourceListing
            {
                PropertyId = home, Source = ListingSource.OneHome, SourceKey = "k-new", IsFavorite = true, ListPrice = 479000m, Availability = Availability.Active,
                ListedOn = today.AddDays(-1), FirstSeenAt = Seeder.Now, LastSeenAt = Seeder.Now,
            });
            await db.SaveChangesAsync();
        }

        var card = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!.Homes.Single(h => h.Id == home);

        Assert.Equal(100, card.DaysOnMarket);                         // 99 + 1
        Assert.Equal([99, 1], card.DaysOnMarketParts);
        Assert.Equal(479000m, card.ListPrice);                        // the live listing, not the withdrawn one
        Assert.Equal("active", card.Availability);
    }

    [Fact]
    public async Task A_home_with_one_listing_has_days_but_no_parts()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var home = await seed.HomeAsync("D2", "One");
        await using (var db = seed.Db())
        {
            (await db.SourceListings.SingleAsync(l => l.PropertyId == home)).ListedOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-13);
            await db.SaveChangesAsync();
        }

        var card = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!.Homes.Single(h => h.Id == home);

        Assert.Equal(13, card.DaysOnMarket);
        Assert.Null(card.DaysOnMarketParts);
    }

    [Fact]
    public async Task A_relisted_home_keeps_saying_so_on_its_card_however_old_the_relist_is()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var (old, fresh) = await TwoListingsAsync(seed, Availability.Active);
        await client.PostAsync($"/api/homes/{fresh}/relist/merge", new RelistAnswerDto(old));
        var other = await seed.HomeAsync("P9", "Plain", street: "Elm Street", number: "9");
        await using (var db = seed.Db())
        {
            var relist = await db.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.Relisted);
            relist.DetectedAt = DateTimeOffset.UtcNow.AddDays(-400);          // far outside the recent-events window
            await db.SaveChangesAsync();
        }

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;

        Assert.NotNull(list.Homes.Single(h => h.Id == old).RelistedAt);
        Assert.Null(list.Homes.Single(h => h.Id == other).RelistedAt);
        Assert.Empty(list.Relisted ?? []);                                    // the notice at the top has long gone, the chip has not
    }

    // ---------- a passed home listed again is not "just a new favorite"

    [Fact]
    public async Task A_new_favorite_at_the_address_of_a_home_the_buyers_passed_on_is_flagged_on_both_cards_and_noticed_at_the_top_of_every_list()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var passed = await seed.HomeAsync("2799986", "Donde Ave", Stage.Passed, street: "Donde Avenue", number: "10228", favorite: false);
        var fresh = await seed.HomeAsync("2839557", nickname: null, stage: null, street: "Donde", number: "10228");
        var unrelated = await seed.HomeAsync("2800000", "Elsewhere", street: "Oak Street", number: "5");

        foreach (var view in new[] { "active", "passed", "all" })
        {
            var list = (await client.GetFromJsonAsync<HomeListDto>($"/api/homes?view={view}", Http.Json))!;
            var notice = Assert.Single(list.Duplicates!);
            Assert.Equal((fresh, passed, "2799986", "passed"), (notice.HomeId, notice.OtherId, notice.OtherMls, notice.OtherStage));      // open the new favorite, it names the passed home
        }
        var all = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        Assert.NotNull(all.Homes.Single(h => h.Id == fresh).PossibleDuplicateOf);
        Assert.NotNull(all.Homes.Single(h => h.Id == passed).PossibleDuplicateOf);
        Assert.Null(all.Homes.Single(h => h.Id == unrelated).PossibleDuplicateOf);
    }

    [Fact]
    public async Task The_duplicate_notice_goes_away_when_the_buyers_say_not_the_same_or_merge_the_homes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var passed = await seed.HomeAsync("2799986", "Donde Ave", Stage.Passed, street: "Donde Avenue", number: "10228", favorite: false);
        var fresh = await seed.HomeAsync("2839557", nickname: null, stage: null, street: "Donde", number: "10228");

        await client.PostAsync($"/api/homes/{fresh}/relist/not-same", new RelistAnswerDto(passed));

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        Assert.Empty(list.Duplicates ?? []);
        Assert.All(list.Homes, h => Assert.Null(h.PossibleDuplicateOf));
    }

    [Fact]
    public async Task A_home_that_is_not_the_households_is_never_named_in_a_duplicate_notice()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("R1", "Mine", street: "Oak Street", number: "1");
        await seed.HomeAsync("R3", nickname: null, stage: null, favorite: false, street: "Oak Street", number: "1");      // not a favorite, no decision: not theirs

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;

        Assert.Empty(list.Duplicates ?? []);
    }

    [Theory]
    [InlineData(2, true)]        // two hours ago
    [InlineData(20, true)]       // twenty hours ago
    [InlineData(23, true)]
    [InlineData(25, false)]      // a day and an hour ago
    [InlineData(24 * 14, false)]
    public async Task The_relist_notice_stays_for_one_day_on_the_list_and_the_home_page_and_the_card_chip_stays_for_good(int hoursAgo, bool noticeStillShown)
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var (old, fresh) = await TwoListingsAsync(seed, Availability.Active);
        await client.PostAsync($"/api/homes/{fresh}/relist/merge", new RelistAnswerDto(old));
        await using (var db = seed.Db())
        {
            var relist = await db.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.Relisted);
            relist.DetectedAt = DateTimeOffset.UtcNow.AddHours(-hoursAgo);
            await db.SaveChangesAsync();
        }

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        var detail = await DetailAsync(client, old);

        Assert.Equal(noticeStillShown, list.Relisted is { Count: > 0 });
        Assert.Equal(noticeStillShown, detail.Relisted is not null);
        Assert.NotNull(list.Homes.Single(h => h.Id == old).RelistedAt);                    // the highlight on the card never goes
        Assert.Contains(detail.Changes, c => c.Kind == "relisted");                        // nor does the line in the home's history
    }

    [Fact]
    public async Task The_price_history_of_a_relisted_home_runs_across_its_old_and_new_listing_in_time_order()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var home = await seed.HomeAsync("H1", "Both", price: 544900m, availability: Availability.Withdrawn);
        await using (var db = seed.Db())
        {
            var oldListing = await db.SourceListings.SingleAsync(l => l.PropertyId == home);
            var newListing = new SourceListing
            {
                PropertyId = home, Source = ListingSource.OneHome, SourceKey = "k-new", IsFavorite = true, ListPrice = 520000m, Availability = Availability.Active,
                ListedOn = DateOnly.FromDateTime(DateTime.UtcNow), FirstSeenAt = Seeder.Now, LastSeenAt = Seeder.Now,
            };
            db.SourceListings.Add(newListing);
            await db.SaveChangesAsync();
            var t = new DateTimeOffset(2026, 8, 24, 8, 0, 0, TimeSpan.Zero);
            db.ListingSnapshots.AddRange(
                new ListingSnapshot { SourceListingId = oldListing.Id, CapturedAt = t, Availability = Availability.Active, ListPrice = 549900m },
                new ListingSnapshot { SourceListingId = oldListing.Id, CapturedAt = t.AddDays(60), Availability = Availability.Active, ListPrice = 544900m },
                new ListingSnapshot { SourceListingId = oldListing.Id, CapturedAt = t.AddDays(100), Availability = Availability.Withdrawn, ListPrice = 544900m },
                new ListingSnapshot { SourceListingId = newListing.Id, CapturedAt = t.AddDays(108), Availability = Availability.Active, ListPrice = 520000m });
            await db.SaveChangesAsync();
        }

        var page = await DetailAsync(client, home);

        Assert.Equal([(549900m, "active"), (544900m, "active"), (544900m, "withdrawn"), (520000m, "active")], page.PriceHistory.Select(p => (p.Price!.Value, p.Availability!)));
        Assert.True(page.PriceHistory.Zip(page.PriceHistory.Skip(1), (a, b) => a.At <= b.At).All(x => x));
    }
}
