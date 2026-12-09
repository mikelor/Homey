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

    /// <summary>A tour is kept at local noon: every tour of one day is the same instant. 20:00 UTC is noon in Las Vegas in winter.</summary>
    private static DateTimeOffset Noon(int daysFromNow) => new(DateTime.UtcNow.Date.AddDays(daysFromNow).AddHours(20), TimeSpan.Zero);

    private static async Task<int> ConfirmedTourAsync(Seeder seed, HttpClient client, string mls, TourStatus status = TourStatus.Confirmed, int day = 2, DateTimeOffset? updatedAt = null)
    {
        var home = await seed.HomeAsync(mls, mls, Stage.WantToTour);
        await using var db = seed.Db();
        var tour = new Tour { SearchProfileId = seed.ProfileId, PropertyId = home, Status = status, RequestedAt = DateTimeOffset.UtcNow, ScheduledAt = Noon(day), UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow };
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

    // ---------- one day at a time

    [Fact]
    public async Task Tours_from_two_different_days_cannot_be_put_in_one_order_and_nothing_is_saved()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var monday = await ConfirmedTourAsync(seed, client, "D1", day: 2);
        var tuesday = await ConfirmedTourAsync(seed, client, "D2", day: 3);

        var r = await Order(client, tuesday, monday);

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("same day", await r.ErrorAsync());
        await using var db = seed.Db();
        Assert.All(await db.Tours.ToListAsync(), t => Assert.Null(t.StopOrder));
    }

    [Fact]
    public async Task Putting_one_day_in_order_never_touches_another_days_order()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await ConfirmedTourAsync(seed, client, "E1", day: 2);
        var b = await ConfirmedTourAsync(seed, client, "E2", day: 2);
        var other1 = await ConfirmedTourAsync(seed, client, "E3", day: 3);
        var other2 = await ConfirmedTourAsync(seed, client, "E4", day: 3);
        await Order(client, other2, other1);

        await Order(client, b, a);

        await using var db = seed.Db();
        var byId = await db.Tours.ToDictionaryAsync(t => t.Id);
        Assert.Equal((1, 2), (byId[b].StopOrder, byId[a].StopOrder));
        Assert.Equal((1, 2), (byId[other2].StopOrder, byId[other1].StopOrder));       // the other day is exactly as it was
    }

    [Fact]
    public async Task A_page_that_was_out_of_date_still_leaves_the_day_numbered_1_to_n_with_no_repeats()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await ConfirmedTourAsync(seed, client, "F1");
        var b = await ConfirmedTourAsync(seed, client, "F2");
        var c = await ConfirmedTourAsync(seed, client, "F3");
        await Order(client, a, b, c);

        // The page was loaded before c was added to the day, and it only knows about b and a.
        var r = await Order(client, c);

        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        await using var db = seed.Db();
        var orders = (await db.Tours.OrderBy(t => t.StopOrder).ToListAsync()).Select(t => (t.Id, t.StopOrder)).ToList();
        Assert.Equal([(c, 1), (a, 2), (b, 3)], orders);       // c first as asked, the others after it in their old order
    }

    // ---------- the sheet's own list: not limited to the last 30 days

    [Fact]
    public async Task The_sheet_lists_old_finished_tours_that_the_tours_page_no_longer_shows()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var old = await ConfirmedTourAsync(seed, client, "G1", TourStatus.Done, day: -90, updatedAt: DateTimeOffset.UtcNow.AddDays(-90));
        var upcoming = await ConfirmedTourAsync(seed, client, "G2", day: 4);

        var page = (await client.GetFromJsonAsync<TourListDto>("/api/tours", Http.Json))!;
        var sheet = (await client.GetFromJsonAsync<TourSheetDto>("/api/tours/sheet", Http.Json))!;

        Assert.DoesNotContain(page.Recent, t => t.Id == old);                    // the Tours page only keeps 30 days
        Assert.Equal([upcoming, old], sheet.Tours.Select(t => t.Id));            // newest first
    }

    [Fact]
    public async Task The_sheet_leaves_out_undated_requested_and_cancelled_tours()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var good = await ConfirmedTourAsync(seed, client, "H1");
        await ConfirmedTourAsync(seed, client, "H2", TourStatus.Requested);
        await ConfirmedTourAsync(seed, client, "H3", TourStatus.Cancelled);
        var home = await seed.HomeAsync("H4", "H4", Stage.WantToTour);
        await using (var db = seed.Db())
        {
            db.Tours.Add(new Tour { SearchProfileId = seed.ProfileId, PropertyId = home, Status = TourStatus.Confirmed, RequestedAt = DateTimeOffset.UtcNow, ScheduledAt = null, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var sheet = (await client.GetFromJsonAsync<TourSheetDto>("/api/tours/sheet", Http.Json))!;

        Assert.Equal([good], sheet.Tours.Select(t => t.Id));
    }
}
