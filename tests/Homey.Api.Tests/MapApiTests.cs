using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class MapApiTests(PostgresFixture pg)
{
    [Fact]
    public async Task The_list_and_the_home_page_carry_a_homes_position_and_leave_it_empty_when_there_is_none()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs);
        var client = factory.CreateClient();
        var placed = await seed.HomeAsync("G1", "Placed");
        var unplaced = await seed.HomeAsync("G2", "Unplaced");
        await using (var db = seed.Db())
        {
            var home = await db.Properties.SingleAsync(p => p.Id == placed);
            (home.Latitude, home.Longitude) = (36.19876, -115.31234);
            await db.SaveChangesAsync();
        }

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        Assert.Equal((36.19876, -115.31234), (list.Homes.Single(h => h.Id == placed).Latitude, list.Homes.Single(h => h.Id == placed).Longitude));
        Assert.Null(list.Homes.Single(h => h.Id == unplaced).Latitude);

        var detail = (await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{placed}", Http.Json))!;
        Assert.Equal((36.19876, -115.31234), (detail.Latitude, detail.Longitude));
        Assert.Null((await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{unplaced}", Http.Json))!.Longitude);
    }

    [Fact]
    public async Task The_home_page_says_whether_it_is_still_a_favorite_on_onehome()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs);
        var client = factory.CreateClient();
        var stillFavorite = await seed.HomeAsync("V1", "Still", Stage.Passed, favorite: true);
        var dropped = await seed.HomeAsync("V2", "Dropped", Stage.Passed, favorite: false);

        Assert.True((await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{stillFavorite}", Http.Json))!.IsOneHomeFavorite);
        Assert.False((await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{dropped}", Http.Json))!.IsOneHomeFavorite);
    }

    [Fact]
    public async Task A_card_carries_the_homes_beds_baths_and_square_feet()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs);
        var client = factory.CreateClient();
        var id = await seed.HomeAsync("S1", "Sized");

        var card = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!.Homes.Single(h => h.Id == id);

        Assert.Equal((3m, 2m, 1800), (card.Beds, card.Baths, card.SquareFeet));      // the seeded home is 3 bd, 2 ba, 1,800 sq ft
    }

    [Fact]
    public async Task A_card_says_whether_the_home_has_a_onehome_page_to_open_and_never_carries_the_key()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs, settings: new Dictionary<string, string?> { ["OneHome:MagicLink"] = "https://portal.onehome.com/en-US/properties/map?token=TEST-AGENT-KEY" });
        var client = factory.CreateClient();
        var withListing = await seed.HomeAsync("K1", "Has a OneHome page");
        int without;
        await using (var db = seed.Db())
        {
            var profile = await db.SearchProfiles.FirstAsync();
            var home = new Property { MlsNumber = "K2", StreetNumber = "2", StreetName = "Imported St", CreatedAt = DateTimeOffset.UtcNow };
            db.Properties.Add(home);
            await db.SaveChangesAsync();
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            without = home.Id;
        }

        var json = await client.GetStringAsync("/api/homes?view=all");
        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;

        Assert.True(list.Homes.Single(h => h.Id == withListing).HasOneHomeLink);
        Assert.False(list.Homes.Single(h => h.Id == without).HasOneHomeLink);
        Assert.DoesNotContain("TEST-AGENT-KEY", json);
    }
}
