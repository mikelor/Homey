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
}
