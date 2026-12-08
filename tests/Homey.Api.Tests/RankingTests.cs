using System.Net;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class RankingTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static Task<HttpResponseMessage> Save(HttpClient c, params int[] ids) => c.PutAsync("/api/ranking", new RankingDto(ids));

    private static async Task<Dictionary<int, int?>> RanksAsync(Seeder seed)
    {
        await using var db = seed.Db();
        return await db.Assessments.Where(a => a.MemberId == seed.BuyerId).ToDictionaryAsync(a => a.PropertyId, a => a.Rank);
    }

    [Fact]
    public async Task The_listed_homes_get_ranks_one_two_three_in_that_order()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", rank: 1);
        var b = await seed.HomeAsync("B1", rank: 2);
        var c = await seed.HomeAsync("C1", rank: null);

        Assert.Equal(HttpStatusCode.NoContent, (await Save(client, c, a, b)).StatusCode);

        var ranks = await RanksAsync(seed);
        Assert.Equal((1, 2, 3), (ranks[c], ranks[a], ranks[b]));
    }

    [Fact]
    public async Task An_active_home_left_out_loses_its_rank_but_a_passed_one_keeps_its_own()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var kept = await seed.HomeAsync("A1", rank: 1);
        var dropped = await seed.HomeAsync("B1", rank: 2);
        var passed = await seed.HomeAsync("C1", rank: 7, stage: Stage.Passed);

        Assert.Equal(HttpStatusCode.NoContent, (await Save(client, kept)).StatusCode);

        var ranks = await RanksAsync(seed);
        Assert.Equal(1, ranks[kept]);
        Assert.Null(ranks[dropped]);
        Assert.Equal(7, ranks[passed]);
    }

    [Fact]
    public async Task An_empty_ranking_clears_every_active_rank()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", rank: 1);
        var b = await seed.HomeAsync("B1", rank: 2);

        Assert.Equal(HttpStatusCode.NoContent, (await Save(client)).StatusCode);

        Assert.All((await RanksAsync(seed)).Values, rank => Assert.Null(rank));
        Assert.Equal(2, (await RanksAsync(seed)).Count);
    }

    [Fact]
    public async Task Ranking_leaves_ratings_and_notes_untouched()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", rank: 1);
        await client.PutAsync($"/api/homes/{a}/assessment", new AssessmentUpdateDto(1, "keep me", new() { [seed.Categories["Kitchen"]] = "high" }, null));
        var b = await seed.HomeAsync("B1");

        await Save(client, b, a);

        await using var db = seed.Db();
        var assessment = await db.Assessments.Include(x => x.Ratings).SingleAsync(x => x.PropertyId == a);
        Assert.Equal((2, "keep me", 1), (assessment.Rank, assessment.Notes, assessment.Ratings.Count));
    }

    [Fact]
    public async Task Saving_the_same_order_again_changes_nothing()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", rank: 1);
        var b = await seed.HomeAsync("B1", rank: 2);
        await using var before = seed.Db();
        var stamp = (await before.Assessments.AsNoTracking().ToListAsync()).Select(x => x.UpdatedAt).ToList();

        Assert.Equal(HttpStatusCode.NoContent, (await Save(client, a, b)).StatusCode);

        await using var after = seed.Db();
        Assert.Equal(stamp, (await after.Assessments.AsNoTracking().ToListAsync()).Select(x => x.UpdatedAt).ToList());
    }

    [Fact]
    public async Task A_home_that_is_not_active_or_not_on_the_list_is_refused_and_nothing_changes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", rank: 1);
        var passed = await seed.HomeAsync("B1", stage: Stage.Passed);
        var notMine = await seed.HomeAsync("C1", stage: null);

        Assert.Equal(HttpStatusCode.BadRequest, (await Save(client, a, passed)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(client, a, notMine)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(client, a, 99999)).StatusCode);
        Assert.Equal(1, (await RanksAsync(seed))[a]);
    }

    [Fact]
    public async Task The_same_home_twice_is_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1");

        var response = await Save(client, a, a);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("only once", await response.ErrorAsync());
    }

    [Fact]
    public async Task The_homes_list_shows_the_new_order()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", nickname: "Alpha", rank: 1);
        var b = await seed.HomeAsync("B1", nickname: "Beta", rank: 2);

        await Save(client, b, a);

        var list = (await client.GetAsync<HomeListDto>("/api/homes"))!;
        Assert.Equal(["Beta", "Alpha"], list.Homes.Select(h => h.DisplayName));
        Assert.Equal([1, 2], list.Homes.Select(h => h.Rank!.Value));
    }
}
