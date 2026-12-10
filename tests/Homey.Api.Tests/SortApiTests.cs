using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class SortApiTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static async Task<HomeListDto> ListAsync(HttpClient c, string query) => (await c.GetFromJsonAsync<HomeListDto>("/api/homes?view=all" + query, Http.Json))!;

    [Fact]
    public async Task The_list_comes_back_in_the_asked_order_and_says_which_order_it_used()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var cheap = await seed.HomeAsync("O1", "Cheap", price: 400000m);
        var dear = await seed.HomeAsync("O2", "Dear", price: 700000m);
        var mid = await seed.HomeAsync("O3", "Mid", price: 550000m);

        var asc = await ListAsync(client, "&sort=price&dir=asc");
        var desc = await ListAsync(client, "&sort=price&dir=desc");
        var bogus = await ListAsync(client, "&sort=bogus&dir=up");

        Assert.Equal([cheap, mid, dear], asc.Homes.Select(h => h.Id));
        Assert.Equal(("price", "asc"), (asc.Sort, asc.Dir));
        Assert.Equal([dear, mid, cheap], desc.Homes.Select(h => h.Id));
        Assert.Equal(("", ""), (bogus.Sort, bogus.Dir));          // an unknown sort is the usual order, not an error
        Assert.Equal(3, bogus.Homes.Count);
    }

    [Fact]
    public async Task Area_and_days_on_market_come_from_the_synced_subdivision_and_list_day()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var live = await seed.HomeAsync("A1", "Live");
        var ended = await seed.HomeAsync("A2", "Ended", availability: Availability.Withdrawn);
        var unknown = await seed.HomeAsync("A3", "Unknown");
        await using (var db = seed.Db())
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            foreach (var (id, area, listed) in new[] { (live, "Rochelle & Durango Amd", today.AddDays(-30)), (ended, "Remington Crossing-Phase 3", today.AddDays(-400)) })
            {
                (await db.Properties.SingleAsync(p => p.Id == id)).Subdivision = area;
                (await db.SourceListings.SingleAsync(l => l.PropertyId == id)).ListedOn = listed;
            }
            // The ended one was last seen 100 days after it was listed (the seeded last-seen day is "now", so set it).
            var endedListing = await db.SourceListings.SingleAsync(l => l.PropertyId == ended);
            endedListing.LastSeenAt = new DateTimeOffset(endedListing.ListedOn!.Value.AddDays(100).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            await db.SaveChangesAsync();
        }

        var list = await ListAsync(client, "&sort=dom&dir=desc");

        var liveCard = list.Homes.Single(h => h.Id == live);
        Assert.Equal("Rochelle & Durango", liveCard.Area);
        Assert.InRange(liveCard.DaysOnMarket!.Value, 29, 31);                        // counts up to today
        var endedCard = list.Homes.Single(h => h.Id == ended);
        Assert.Equal("Remington Crossing", endedCard.Area);
        Assert.Equal(100, endedCard.DaysOnMarket);                                    // a listing that ended stops counting
        Assert.Null(list.Homes.Single(h => h.Id == unknown).DaysOnMarket);
        Assert.Equal([ended, live, unknown], list.Homes.Select(h => h.Id));         // longest first, unknown last
    }

    [Fact]
    public async Task The_list_clusters_by_place_with_a_size_and_names_each_group_and_other_sorts_have_no_size()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("C1", "A");
        var b = await seed.HomeAsync("C2", "B");
        var far = await seed.HomeAsync("C3", "Far");
        await using (var db = seed.Db())
        {
            foreach (var (id, lat, lon, area) in new[] { (a, 36.200, -115.30, "Jade Ridge"), (b, 36.205, -115.30, "Jade Ridge Amd"), (far, 36.000, -115.05, "Henderson Hills") })
            {
                var p = await db.Properties.SingleAsync(x => x.Id == id);
                (p.Latitude, p.Longitude, p.Subdivision) = (lat, lon, area);
            }
            await db.SaveChangesAsync();
        }

        var tight = await ListAsync(client, "&sort=cluster&dir=ns&size=tight");
        var bogus = await ListAsync(client, "&sort=cluster&dir=ns&size=gigantic");
        var price = await ListAsync(client, "&sort=price&dir=asc&size=tight");

        Assert.Equal(("cluster", "ns", "tight"), (tight.Sort, tight.Dir, tight.Size));
        Assert.Equal([a, b, far], tight.Homes.Select(h => h.Id).OrderBy(i => i == far ? 2 : i == a ? 0 : 1));    // the two near homes, then the far one
        Assert.Equal(["Jade Ridge", "Jade Ridge", "Henderson Hills"], tight.Homes.Select(h => h.Group));          // the near two are one cluster named by their subdivision
        Assert.Equal("neighborhood", bogus.Size);
        Assert.Equal("", price.Size);
        Assert.All(price.Homes, h => Assert.Null(h.Group));
    }
}
