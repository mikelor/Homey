using System.Net;
using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class TourTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync(int buyers = 1)
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync(buyers);
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static Task<HttpResponseMessage> ToStage(HttpClient c, int home, string to, params string[] reasons) =>
        c.PostAsync($"/api/homes/{home}/stage", new StageChangeDto(to, reasons, null));

    private static DateTimeOffset Soon(int days = 3) => DateTimeOffset.UtcNow.AddDays(days);

    private static async Task<TourDto> RequestAsync(HttpClient c, int home, string? times = "Saturday morning", string? note = null)
    {
        var response = await c.PostAsync($"/api/homes/{home}/tour", new TourRequestDto(times, note));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TourDto>(Http.Json))!;
    }

    // ---------- the tour follows the stage ----------

    [Fact]
    public async Task Wanting_to_tour_asks_for_a_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.NeedsReview);

        Assert.Equal(HttpStatusCode.NoContent, (await ToStage(client, id, "want_to_tour")).StatusCode);

        await using var db = seed.Db();
        var tour = await db.Tours.SingleAsync();
        Assert.Equal((TourStatus.Requested, id, seed.ProfileId), (tour.Status, tour.PropertyId, tour.SearchProfileId));
        Assert.Equal(seed.BuyerId, tour.RequestedByMemberId);
    }

    [Fact]
    public async Task Passing_on_a_home_cancels_its_open_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        await RequestAsync(client, id);

        Assert.Equal(HttpStatusCode.NoContent, (await ToStage(client, id, "passed", "price")).StatusCode);

        await using var db = seed.Db();
        Assert.Equal(TourStatus.Cancelled, (await db.Tours.SingleAsync()).Status);
    }

    [Fact]
    public async Task Sending_a_home_back_to_review_cancels_its_open_tour_and_it_can_be_toured_again_later()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        await RequestAsync(client, id);

        Assert.Equal(HttpStatusCode.NoContent, (await ToStage(client, id, "needs_review")).StatusCode);

        await using (var db = seed.Db())
        {
            Assert.Equal(TourStatus.Cancelled, (await db.Tours.SingleAsync()).Status);
            var household = await db.HouseholdProperties.SingleAsync(h => h.PropertyId == id);
            Assert.Equal(Stage.NeedsReview, household.Stage);
            Assert.Empty(household.PassReasons);   // not a pass: no reasons kept
        }

        await ToStage(client, id, "want_to_tour");
        await using var again = seed.Db();
        Assert.Equal([TourStatus.Cancelled, TourStatus.Requested], await again.Tours.OrderBy(t => t.Id).Select(t => t.Status).ToListAsync());
    }

    [Fact]
    public async Task Reconsidering_a_passed_home_goes_through_the_inbox_and_review_before_it_asks_for_a_fresh_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        await RequestAsync(client, id);
        await ToStage(client, id, "passed", "price");

        await ToStage(client, id, "new_candidate", "price_dropped");
        await using (var early = seed.Db()) Assert.Equal([TourStatus.Cancelled], await early.Tours.Select(t => t.Status).ToListAsync());   // nothing new asked for yet
        await ToStage(client, id, "needs_review");
        await ToStage(client, id, "want_to_tour");

        await using var db = seed.Db();
        Assert.Equal([TourStatus.Cancelled, TourStatus.Requested], await db.Tours.OrderBy(t => t.Id).Select(t => t.Status).ToListAsync());
    }

    // ---------- requesting ----------

    [Fact]
    public async Task A_request_keeps_the_times_and_the_note_to_the_agent_and_changing_them_does_not_add_a_second_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);

        var first = await RequestAsync(client, id, "  weekday evenings  ", "ask about the roof");
        var second = await RequestAsync(client, id, "Saturday", null);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(("weekday evenings", "ask about the roof"), (first.PreferredTimes, first.NoteToAgent));
        Assert.Equal(("Saturday", null), (second.PreferredTimes, second.NoteToAgent));
        await using var db = seed.Db();
        Assert.Equal(1, await db.Tours.CountAsync());
    }

    [Fact]
    public async Task A_tour_can_only_be_asked_for_on_a_home_the_buyers_want_to_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.NewCandidate);

        var response = await client.PostAsync($"/api/homes/{id}/tour", new TourRequestDto("Saturday", null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Want to tour", await response.ErrorAsync());
    }

    [Fact]
    public async Task Overlong_text_is_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{id}/tour", new TourRequestDto(new string('x', 501), null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{id}/tour", new TourRequestDto(null, new string('x', 1001)))).StatusCode);
    }

    [Fact]
    public async Task Asking_again_after_a_decline_reopens_the_request()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);
        await using (var db = seed.Db())
        {
            var t = await db.Tours.SingleAsync();
            (t.Status, t.DeclinedReason) = (TourStatus.Declined, "Out of town that week");
            await db.SaveChangesAsync();
        }

        var again = await RequestAsync(client, id, "Any time next week");

        Assert.Equal(tour.Id, again.Id);
        Assert.Equal(("requested", null), (again.Status, again.DeclinedReason));
    }

    // ---------- the date ----------

    [Fact]
    public async Task Entering_the_date_the_agent_gave_confirms_the_tour_and_it_shows_up_as_upcoming()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour, nickname: "Pink Spa");
        var tour = await RequestAsync(client, id);
        var when = Soon();

        var response = await client.PutAsync($"/api/tours/{tour.Id}/date", new TourDateDto(when, "  Lockbox 1234, call first  "));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<TourDto>(Http.Json))!;
        Assert.Equal("confirmed", dto.Status);
        Assert.Equal("Lockbox 1234, call first", dto.AgentNote);
        Assert.True(Math.Abs((dto.ScheduledAt!.Value - when).TotalSeconds) < 1);

        var list = (await client.GetAsync<TourListDto>("/api/tours"))!;
        var upcoming = Assert.Single(list.Upcoming);
        Assert.Equal(("Pink Spa", id), (upcoming.HomeName, upcoming.HomeId));
        Assert.Empty(list.Waiting);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(400)]
    public async Task A_date_far_in_the_past_or_future_is_refused(int days)
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);

        var response = await client.PutAsync($"/api/tours/{tour.Id}/date", new TourDateDto(Soon(days), null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = seed.Db();
        Assert.Equal(TourStatus.Requested, (await db.Tours.SingleAsync()).Status);
    }

    [Fact]
    public async Task Tours_waiting_for_a_date_and_finished_ones_are_listed_apart_from_upcoming_ones()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var b = await seed.HomeAsync("B1", stage: Stage.WantToTour);
        var c = await seed.HomeAsync("C1", stage: Stage.WantToTour);
        await RequestAsync(client, a);
        var tb = await RequestAsync(client, b);
        var tc = await RequestAsync(client, c);
        await client.PutAsync($"/api/tours/{tb.Id}/date", new TourDateDto(Soon(2), null));
        await client.PostAsync($"/api/tours/{tc.Id}/cancel", new { });

        var list = (await client.GetAsync<TourListDto>("/api/tours"))!;

        Assert.Equal([a], list.Waiting.Select(t => t.HomeId));
        Assert.Equal([b], list.Upcoming.Select(t => t.HomeId));
        Assert.Equal([c], list.Recent.Select(t => t.HomeId));
    }

    [Fact]
    public async Task Upcoming_tours_are_in_date_order()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var later = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var sooner = await seed.HomeAsync("B1", stage: Stage.WantToTour);
        var t1 = await RequestAsync(client, later);
        var t2 = await RequestAsync(client, sooner);
        await client.PutAsync($"/api/tours/{t1.Id}/date", new TourDateDto(Soon(5), null));
        await client.PutAsync($"/api/tours/{t2.Id}/date", new TourDateDto(Soon(1), null));

        var list = (await client.GetAsync<TourListDto>("/api/tours"))!;

        Assert.Equal([sooner, later], list.Upcoming.Select(t => t.HomeId));
    }

    [Fact]
    public async Task Changing_the_date_of_a_confirmed_tour_keeps_one_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);
        await client.PutAsync($"/api/tours/{tour.Id}/date", new TourDateDto(Soon(2), null));

        var response = await client.PutAsync($"/api/tours/{tour.Id}/date", new TourDateDto(Soon(4), "moved"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = seed.Db();
        Assert.Equal(1, await db.Tours.CountAsync());
    }

    // ---------- cancelling ----------

    [Fact]
    public async Task Cancelling_ends_the_tour_but_leaves_the_home_wanted_and_a_new_request_is_possible()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/tours/{tour.Id}/cancel", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/tours/{tour.Id}/cancel", new { })).StatusCode);   // already ended

        var fresh = await RequestAsync(client, id);
        Assert.NotEqual(tour.Id, fresh.Id);
        await using var db = seed.Db();
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    // ---------- recording how it went ----------

    [Fact]
    public async Task Still_in_the_running_finishes_the_tour_moves_the_home_and_keeps_only_the_ratings_that_were_filled_in()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour, rank: 3);
        var tour = await RequestAsync(client, id);
        await client.PutAsync($"/api/homes/{id}/assessment", new AssessmentUpdateDto(3, "first look", new() { [seed.Categories["Kitchen"]] = "med" }, null));

        var response = await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("candidate", null, "Loved the yard",
            new() { [seed.Categories["Kitchen"]] = "high", [seed.Categories["Outside"]] = "high", [seed.Categories["Location"]] = "" }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<TourDto>(Http.Json))!;
        Assert.Equal(("done", "candidate"), (dto.Status, dto.Outcome));
        Assert.NotNull(dto.CompletedAt);

        await using var db = seed.Db();
        Assert.Equal(Stage.TouredCandidate, (await db.HouseholdProperties.SingleAsync()).Stage);
        var assessment = await db.Assessments.Include(a => a.Ratings).SingleAsync();
        Assert.Equal(3, assessment.Rank);                                   // the rank is left alone
        Assert.Contains("first look", assessment.Notes);                    // earlier notes are kept
        Assert.Contains("Loved the yard", assessment.Notes);
        Assert.Matches(@"Tour \d{4}-\d{2}-\d{2}: Loved the yard", assessment.Notes);
        Assert.Equal(RatingValue.High, assessment.Ratings.Single(r => r.CategoryId == seed.Categories["Kitchen"]).Value);
        Assert.Equal(RatingValue.High, assessment.Ratings.Single(r => r.CategoryId == seed.Categories["Outside"]).Value);
        Assert.DoesNotContain(assessment.Ratings, r => r.CategoryId == seed.Categories["Location"]);   // a blank is not a rating
        Assert.Contains(await db.StageHistories.ToListAsync(), h => h.ToStage == Stage.TouredCandidate);
    }

    [Fact]
    public async Task Not_for_us_needs_a_reason_and_without_one_nothing_at_all_changes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);

        var response = await client.PostAsync($"/api/tours/{tour.Id}/complete",
            new TourCompleteDto("discarded", null, "too dark", new() { [seed.Categories["Kitchen"]] = "low" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = seed.Db();
        Assert.Equal(TourStatus.Requested, (await db.Tours.SingleAsync()).Status);        // still open
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);
        Assert.Empty(db.Assessments);                                                       // the ratings were not saved either
    }

    [Fact]
    public async Task Not_for_us_with_reasons_discards_the_home_and_keeps_why()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);

        var response = await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("discarded", ["condition", "layout"], "smelled of smoke", null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = seed.Db();
        var household = await db.HouseholdProperties.SingleAsync();
        Assert.Equal(Stage.TouredDiscarded, household.Stage);
        Assert.Equal(["condition", "layout"], household.PassReasons);
        Assert.Equal("smelled of smoke", household.PassNote);
    }

    [Fact]
    public async Task Undecided_finishes_the_tour_and_leaves_the_home_where_it_was()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);

        var response = await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("undecided", null, null, null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = seed.Db();
        Assert.Equal(TourStatus.Done, (await db.Tours.SingleAsync()).Status);
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    [Fact]
    public async Task A_home_already_moved_on_by_hand_only_has_its_tour_finished()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);
        await ToStage(client, id, "toured_candidate");

        var response = await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("candidate", null, null, null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = seed.Db();
        Assert.Equal(Stage.TouredCandidate, (await db.HouseholdProperties.SingleAsync()).Stage);
        Assert.Equal(TourStatus.Done, (await db.Tours.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("loved it")]
    public async Task An_outcome_has_to_be_one_of_the_three(string? outcome)
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);

        var response = await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto(outcome, null, null, null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_finished_tour_cannot_be_finished_again_or_given_a_date()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(client, id);
        await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("undecided", null, null, null));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("candidate", null, null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"/api/tours/{tour.Id}/date", new TourDateDto(Soon(), null))).StatusCode);
    }

    // ---------- the detail page, other households, and the database rule ----------

    [Fact]
    public async Task The_home_detail_carries_its_tour()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);

        Assert.Null((await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!.Tour);
        await RequestAsync(client, id, "Saturday", "ask about the roof");

        var detail = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal(("requested", "Saturday", "ask about the roof"), (detail.Tour!.Status, detail.Tour.PreferredTimes, detail.Tour.NoteToAgent));
    }

    [Fact]
    public async Task Another_household_cannot_see_or_change_a_tour()
    {
        var cs = await pg.NewDatabaseAsync();
        var mine = await new Seeder(cs).HouseholdAsync();
        var other = await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs);
        var me = factory.CreateClient();
        var them = factory.CreateClient();
        them.DefaultRequestHeaders.Add("X-Homey-Member", other.BuyerId.ToString());
        var id = await mine.HomeAsync("A1", stage: Stage.WantToTour);
        var tour = await RequestAsync(me, id);

        Assert.Empty((await them.GetAsync<TourListDto>("/api/tours"))!.Waiting);
        Assert.Equal(HttpStatusCode.NotFound, (await them.PutAsync($"/api/tours/{tour.Id}/date", new TourDateDto(Soon(), null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await them.PostAsync($"/api/tours/{tour.Id}/cancel", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await them.PostAsync($"/api/tours/{tour.Id}/complete", new TourCompleteDto("undecided", null, null, null))).StatusCode);
        Assert.Single((await me.GetAsync<TourListDto>("/api/tours"))!.Waiting);
    }

    [Fact]
    public async Task The_database_itself_allows_only_one_open_tour_per_home()
    {
        var (seed, factory, _) = await StartAsync();
        using var _f = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        await using var db = seed.Db();
        db.Tours.Add(new Tour { SearchProfileId = seed.ProfileId, PropertyId = id, RequestedAt = Seeder.Now, UpdatedAt = Seeder.Now });
        await db.SaveChangesAsync();

        db.Tours.Add(new Tour { SearchProfileId = seed.ProfileId, PropertyId = id, Status = TourStatus.Confirmed, RequestedAt = Seeder.Now, UpdatedAt = Seeder.Now });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_finished_tour_does_not_block_a_new_one_in_the_database()
    {
        var (seed, factory, _) = await StartAsync();
        using var _f = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);
        await using var db = seed.Db();
        db.Tours.Add(new Tour { SearchProfileId = seed.ProfileId, PropertyId = id, Status = TourStatus.Done, Outcome = TourOutcome.Undecided, RequestedAt = Seeder.Now, UpdatedAt = Seeder.Now });
        db.Tours.Add(new Tour { SearchProfileId = seed.ProfileId, PropertyId = id, Status = TourStatus.Cancelled, RequestedAt = Seeder.Now, UpdatedAt = Seeder.Now });
        db.Tours.Add(new Tour { SearchProfileId = seed.ProfileId, PropertyId = id, RequestedAt = Seeder.Now, UpdatedAt = Seeder.Now });
        await db.SaveChangesAsync();
        Assert.Equal(3, await db.Tours.CountAsync());
    }
}
