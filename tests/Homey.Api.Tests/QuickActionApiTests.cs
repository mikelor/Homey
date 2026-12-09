using System.Net;
using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class QuickActionApiTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static Task<HttpResponseMessage> Bulk(HttpClient c, IEnumerable<int> ids, string to, string[]? reasons = null, string? note = null) =>
        c.PostAsync("/api/homes/stage", new BulkStageDto([.. ids], to, reasons, note));

    private static async Task<HomeDetailDto> DetailAsync(HttpClient c, int id) => (await c.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{id}", Http.Json))!;

    // ---------- what each card offers

    [Fact]
    public async Task Each_card_offers_only_the_quick_moves_its_stage_allows()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var inbox = await seed.HomeAsync("Q1", "Inbox");
        var review = await seed.HomeAsync("Q2", "Review", Stage.NeedsReview);
        var tour = await seed.HomeAsync("Q3", "Tour", Stage.WantToTour);
        var toured = await seed.HomeAsync("Q4", "Toured", Stage.TouredCandidate);
        var passed = await seed.HomeAsync("Q5", "Passed", Stage.Passed);

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        string[] Offers(int id) => list.Homes.Single(h => h.Id == id).QuickActions!.Select(a => a.To).ToArray();

        Assert.Equal(["needs_review", "passed"], Offers(inbox));
        Assert.Equal(["new_candidate", "want_to_tour", "passed"], Offers(review));
        Assert.Equal(["needs_review", "passed"], Offers(tour));
        Assert.Equal(["toured_discarded"], Offers(toured));      // we toured it, so "not for us" rather than a plain pass
        Assert.Empty(Offers(passed));
    }

    [Fact]
    public async Task Pass_on_a_card_says_it_needs_reasons_and_lists_the_chips()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var review = await seed.HomeAsync("Q2", "Review", Stage.NeedsReview);

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=review", Http.Json))!;
        var pass = list.Homes.Single(h => h.Id == review).QuickActions!.Single(a => a.To == "passed");

        Assert.True(pass.NeedsReasons);
        Assert.Contains("price", pass.ReasonChoices);
        Assert.DoesNotContain("imported_unspecified", pass.ReasonChoices);
    }

    // ---------- select several

    [Fact]
    public async Task Several_homes_move_together_with_a_history_line_each()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("B1", "A");
        var b = await seed.HomeAsync("B2", "B");
        var c = await seed.HomeAsync("B3", "C");

        var r = await Bulk(client, [a, b, c], "needs_review");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var result = (await r.Content.ReadFromJsonAsync<BulkStageResultDto>(Http.Json))!;
        Assert.Equal((3, 0), (result.Changed, result.Skipped));
        Assert.Equal("Sent 3 homes to review.", result.Message);
        foreach (var id in new[] { a, b, c })
        {
            var d = await DetailAsync(client, id);
            Assert.Equal("needs_review", d.Stage);
            Assert.Contains(d.History, h => h.Contains("new candidate to needs review"));
        }
    }

    [Fact]
    public async Task A_home_in_the_inbox_can_be_passed_with_reasons_in_bulk_and_one_at_a_time_but_not_without_a_reason()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("P1", "A");
        var b = await seed.HomeAsync("P2", "B");
        var c = await seed.HomeAsync("P3", "C");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{a}/stage", new StageChangeDto("passed", [], null))).StatusCode);
        Assert.Equal("new_candidate", (await DetailAsync(client, a)).Stage);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/homes/{a}/stage", new StageChangeDto("passed", ["price"], null))).StatusCode);
        var r = await Bulk(client, [b, c], "passed", ["no_longer_available"]);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        foreach (var id in new[] { a, b, c }) Assert.Equal("passed", (await DetailAsync(client, id)).Stage);
        Assert.Contains("new candidate to passed", (await DetailAsync(client, a)).History.Last());
    }

    [Fact]
    public async Task A_new_favorite_with_no_decision_row_yet_can_be_sent_to_review_in_bulk()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var fresh = await seed.HomeAsync("B9", nickname: null, stage: null);

        var r = await Bulk(client, [fresh], "needs_review");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var d = await DetailAsync(client, fresh);
        Assert.Equal("needs_review", d.Stage);
        Assert.Equal(2, d.History.Count);      // first opened, then sent to review
    }

    [Fact]
    public async Task Homes_that_cannot_make_the_move_are_skipped_and_counted_and_the_rest_still_move()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var movable = await seed.HomeAsync("B1", "Movable");
        var stale = await seed.HomeAsync("B2", "Already toured", Stage.TouredCandidate);

        var r = await Bulk(client, [movable, stale, 999999], "needs_review");

        var result = (await r.Content.ReadFromJsonAsync<BulkStageResultDto>(Http.Json))!;
        Assert.Equal((1, 2), (result.Changed, result.Skipped));
        Assert.Contains("2 could not move", result.Message);
        Assert.Equal("needs_review", (await DetailAsync(client, movable)).Stage);
        Assert.Equal("toured_candidate", (await DetailAsync(client, stale)).Stage);
    }

    [Fact]
    public async Task When_none_can_move_it_is_a_plain_error_and_nothing_changes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var inbox = await seed.HomeAsync("B1", "Inbox");

        var r = await Bulk(client, [inbox], "want_to_tour");   // a New candidate must go to review first

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("cannot be moved", await r.ErrorAsync());
        Assert.Equal("new_candidate", (await DetailAsync(client, inbox)).Stage);
    }

    [Fact]
    public async Task Passing_several_needs_a_shared_reason_and_records_it_on_every_home()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("B1", "A", Stage.NeedsReview);
        var b = await seed.HomeAsync("B2", "B", Stage.NeedsReview);

        var refused = await Bulk(client, [a, b], "passed");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("reason", await refused.ErrorAsync());
        Assert.Equal("needs_review", (await DetailAsync(client, a)).Stage);

        var ok = await Bulk(client, [a, b], "passed", ["price", "location"], "too far out");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        foreach (var id in new[] { a, b })
        {
            var d = await DetailAsync(client, id);
            Assert.Equal("passed", d.Stage);
            Assert.Equal(["price", "location"], d.PassReasons);
            Assert.Equal("too far out", d.PassNote);
        }
    }

    [Fact]
    public async Task Wanting_to_tour_several_asks_for_a_tour_for_each()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("B1", "A", Stage.NeedsReview);
        var b = await seed.HomeAsync("B2", "B", Stage.NeedsReview);

        await Bulk(client, [a, b], "want_to_tour");

        await using var db = seed.Db();
        Assert.Equal(2, await db.Tours.CountAsync(t => t.Status == TourStatus.Requested));
    }

    [Fact]
    public async Task Sending_several_back_to_review_cancels_their_open_tours()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("B1", "A", Stage.NeedsReview);
        var b = await seed.HomeAsync("B2", "B", Stage.NeedsReview);
        await Bulk(client, [a, b], "want_to_tour");

        await Bulk(client, [a, b], "needs_review");

        await using var db = seed.Db();
        Assert.Equal(2, await db.Tours.CountAsync(t => t.Status == TourStatus.Cancelled));
        Assert.Equal(0, await db.Tours.CountAsync(t => t.Status == TourStatus.Requested));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task Too_few_or_too_many_homes_is_refused(int count)
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;

        var r = await Bulk(client, Enumerable.Range(1, count), "needs_review");

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task An_unknown_stage_is_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var a = await seed.HomeAsync("B1", "A");

        Assert.Equal(HttpStatusCode.BadRequest, (await Bulk(client, [a], "flying")).StatusCode);
    }

    // ---------- only this household's homes

    private static async Task<int> StrangerAsync(Seeder seed)
    {
        // A home that exists but is on nobody's list here and is not a OneHome favorite (for example another search profile's).
        await using var db = seed.Db();
        var stranger = new Property { MlsNumber = "7777", StreetNumber = "7", StreetName = "Elsewhere St", CreatedAt = DateTimeOffset.UtcNow };
        db.Properties.Add(stranger);
        await db.SaveChangesAsync();
        return stranger.Id;
    }

    [Fact]
    public async Task A_home_outside_this_household_is_skipped_in_bulk_and_gets_no_decision_row()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var mine = await seed.HomeAsync("B1", "Mine");
        var stranger = await StrangerAsync(seed);

        var r = await Bulk(client, [mine, stranger], "needs_review");

        var result = (await r.Content.ReadFromJsonAsync<BulkStageResultDto>(Http.Json))!;
        Assert.Equal((1, 1), (result.Changed, result.Skipped));
        await using var db = seed.Db();
        Assert.False(await db.HouseholdProperties.AnyAsync(h => h.PropertyId == stranger));
        Assert.False(await db.StageHistories.AnyAsync(h => h.PropertyId == stranger));
    }

    [Fact]
    public async Task Bulk_with_only_a_foreign_home_is_an_error_and_creates_nothing()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var stranger = await StrangerAsync(seed);

        var r = await Bulk(client, [stranger], "needs_review");

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        await using var db = seed.Db();
        Assert.False(await db.HouseholdProperties.AnyAsync(h => h.PropertyId == stranger));
    }

    [Fact]
    public async Task A_single_stage_change_nickname_and_assessment_on_a_foreign_home_are_not_found_and_create_nothing()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var stranger = await StrangerAsync(seed);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/homes/{stranger}/stage", new StageChangeDto("needs_review", [], null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsync($"/api/homes/{stranger}/nickname", new NicknameUpdateDto("mine now"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsync($"/api/homes/{stranger}/assessment", new AssessmentUpdateDto(1, "notes", [], null))).StatusCode);
        await using var db = seed.Db();
        Assert.False(await db.HouseholdProperties.AnyAsync(h => h.PropertyId == stranger));
        Assert.False(await db.Assessments.AnyAsync(a => a.PropertyId == stranger));
    }

    [Fact]
    public async Task Every_option_on_a_card_and_on_the_home_page_carries_its_place_and_comes_in_that_order()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var review = await seed.HomeAsync("O1", "Review", Stage.NeedsReview);

        var card = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=review", Http.Json))!.Homes.Single(h => h.Id == review).QuickActions!;
        var detail = (await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{review}", Http.Json))!.StageOptions;

        Assert.Equal(card.Select(o => o.Order).Order(), card.Select(o => o.Order));
        Assert.Equal(detail.Select(o => o.Order).Order(), detail.Select(o => o.Order));
        Assert.Equal(card.Select(o => o.To), detail.Where(o => card.Any(c => c.To == o.To)).Select(o => o.To));   // the card and the page agree
        Assert.Equal("Back to inbox", card[0].Label);
    }
}
