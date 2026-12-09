using System.Net;
using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class TourOrderTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static Task<HttpResponseMessage> Order(HttpClient c, params int[] ids) => c.PutAsync("/api/tours/order", new TourOrderDto(ids));

    private static async Task<int> ConfirmedTourAsync(Seeder seed, HttpClient client, string mls, TourStatus status = TourStatus.Confirmed)
    {
        var home = await seed.HomeAsync(mls, mls, Stage.WantToTour);
        await using var db = seed.Db();
        var tour = new Tour { SearchProfileId = seed.ProfileId, PropertyId = home, Status = status, RequestedAt = DateTimeOffset.UtcNow, ScheduledAt = DateTimeOffset.UtcNow.AddDays(2), UpdatedAt = DateTimeOffset.UtcNow };
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        return tour.Id;
    }

    [Fact]
    public async Task The_first_id_becomes_stop_one_and_so_on_and_the_tours_carry_their_place()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await ConfirmedTourAsync(seed, client, "T1");
        var b = await ConfirmedTourAsync(seed, client, "T2");
        var c = await ConfirmedTourAsync(seed, client, "T3");

        var r = await Order(client, c, a, b);

        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        var list = (await client.GetFromJsonAsync<TourListDto>("/api/tours", Http.Json))!;
        Assert.Equal((1, 2, 3), (list.Upcoming.Single(t => t.Id == c).StopOrder, list.Upcoming.Single(t => t.Id == a).StopOrder, list.Upcoming.Single(t => t.Id == b).StopOrder));
    }

    [Fact]
    public async Task A_finished_tour_can_be_put_in_order_too()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var done = await ConfirmedTourAsync(seed, client, "T1", TourStatus.Done);

        Assert.Equal(HttpStatusCode.NoContent, (await Order(client, done)).StatusCode);
    }

    [Theory]
    [InlineData(TourStatus.Requested)]
    [InlineData(TourStatus.Cancelled)]
    public async Task A_tour_that_is_not_on_a_sheet_cannot_be_put_in_order_and_nothing_is_saved(TourStatus status)
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var good = await ConfirmedTourAsync(seed, client, "T1");
        var bad = await ConfirmedTourAsync(seed, client, "T2", status);

        var r = await Order(client, good, bad);

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        await using var db = seed.Db();
        Assert.Null((await db.Tours.SingleAsync(t => t.Id == good)).StopOrder);    // all or nothing
    }

    [Fact]
    public async Task A_tour_of_another_household_or_one_that_does_not_exist_is_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var mine = await ConfirmedTourAsync(seed, client, "T1");

        Assert.Equal(HttpStatusCode.BadRequest, (await Order(client, mine, 999999)).StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Too_few_or_too_many_stops_is_refused(int count)
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;

        Assert.Equal(HttpStatusCode.BadRequest, (await Order(client, Enumerable.Range(1, count).ToArray())).StatusCode);
    }

    [Fact]
    public async Task A_stop_listed_twice_is_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await ConfirmedTourAsync(seed, client, "T1");

        Assert.Equal(HttpStatusCode.BadRequest, (await Order(client, a, a)).StatusCode);
    }

    [Fact]
    public async Task Changing_a_tours_date_clears_its_place_so_the_new_days_sheet_is_arranged_afresh()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var home = await seed.HomeAsync("T9", "T9", Stage.WantToTour);
        await client.PostAsync($"/api/homes/{home}/tour", new TourRequestDto(null, null));
        var tourId = (await client.GetFromJsonAsync<TourListDto>("/api/tours", Http.Json))!.Waiting.Single().Id;
        await client.PutAsync($"/api/tours/{tourId}/date", new TourDateDto(DateTimeOffset.UtcNow.AddDays(3), null));
        await Order(client, tourId);

        await client.PutAsync($"/api/tours/{tourId}/date", new TourDateDto(DateTimeOffset.UtcNow.AddDays(5), null));

        await using var db = seed.Db();
        Assert.Null((await db.Tours.SingleAsync(t => t.Id == tourId)).StopOrder);
    }
}
