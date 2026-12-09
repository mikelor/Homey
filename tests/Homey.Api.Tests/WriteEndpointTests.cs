using System.Net;
using System.Net.Http.Json;
using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;
using Availability = Homey.Data.Availability;
using ChangeEvent = Homey.Data.ChangeEvent;
using ListingSnapshot = Homey.Connectors.OneHome.ListingSnapshot;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class WriteEndpointTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync(int buyers = 1)
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync(buyers);
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    private static AssessmentUpdateDto Update(int? rank = null, string? notes = null, Dictionary<int, string?>? ratings = null, uint? version = null) =>
        new(rank, notes, ratings ?? [], version);

    // ---------- assessment ----------

    [Fact]
    public async Task Saving_rank_notes_and_ratings_shows_up_with_a_score()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A1");

        var response = await client.PutAsync($"/api/homes/{id}/assessment", Update(2, "  nice yard  ", new()
        {
            [seed.Categories["Kitchen"]] = "high", [seed.Categories["Location"]] = "med",
        }));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal((2, "nice yard"), (d.Assessment.Rank, d.Assessment.Notes));
        Assert.Equal("high", d.Assessment.Ratings.Single(r => r.Category == "Kitchen").Value);
        Assert.Null(d.Assessment.Ratings.Single(r => r.Category == "Outside").Value);
        Assert.Equal(77.8m, Math.Round(d.Assessment.Score!.Value, 1));      // (1*3 + 2*2) / (3 * 3) * 100
    }

    [Fact]
    public async Task A_blank_rating_clears_it_and_a_blank_rank_and_notes_clear_too()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A2");
        var kitchen = seed.Categories["Kitchen"];
        await client.PutAsync($"/api/homes/{id}/assessment", Update(3, "x", new() { [kitchen] = "low" }));

        await client.PutAsync($"/api/homes/{id}/assessment", Update(null, "   ", new() { [kitchen] = "" }));

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Null(d.Assessment.Rank);
        Assert.Null(d.Assessment.Notes);
        Assert.All(d.Assessment.Ratings, r => Assert.Null(r.Value));
        Assert.Null(d.Assessment.Score);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(-3)]
    public async Task A_rank_outside_one_to_999_is_refused(int rank)
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A3");
        var r = await client.PutAsync($"/api/homes/{id}/assessment", Update(rank));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Rank", await r.ErrorAsync());
    }

    [Fact]
    public async Task A_bad_rating_word_or_unknown_category_is_refused_and_nothing_is_saved()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A4");
        var kitchen = seed.Categories["Kitchen"];

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"/api/homes/{id}/assessment", Update(4, "keep?", new() { [kitchen] = "awesome" }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"/api/homes/{id}/assessment", Update(4, "keep?", new() { [987654] = "high" }))).StatusCode);

        await using var db = seed.Db();
        Assert.Empty(db.Assessments);
    }

    [Fact]
    public async Task Notes_longer_than_4000_characters_are_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A5");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"/api/homes/{id}/assessment", Update(notes: new string('n', 4001)))).StatusCode);
    }

    [Fact]
    public async Task Saving_from_a_stale_page_is_refused_so_nobody_overwrites_a_newer_edit()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A6", rank: 1);
        var opened = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;   // two pages open on the same version

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/homes/{id}/assessment", Update(5, "first", version: opened.Assessment.Version))).StatusCode);
        var stale = await client.PutAsync($"/api/homes/{id}/assessment", Update(9, "second", version: opened.Assessment.Version));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("changed", await stale.ErrorAsync());
        var now = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal((5, "first"), (now.Assessment.Rank, now.Assessment.Notes));
    }

    [Fact]
    public async Task The_first_edit_of_a_new_favorite_creates_its_household_row_as_a_new_candidate()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("A7", nickname: null, stage: null);

        await client.PutAsync($"/api/homes/{id}/assessment", Update(1));

        await using var db = seed.Db();
        var household = await db.HouseholdProperties.SingleAsync();
        Assert.Equal(Stage.NewCandidate, household.Stage);
        Assert.Equal(1, await db.StageHistories.CountAsync());
        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.False(d.IsNewFavorite);
    }

    [Fact]
    public async Task One_buyers_notes_are_not_visible_to_the_other()
    {
        var (seed, factory, client) = await StartAsync(buyers: 2);
        using var _ = factory;
        var id = await seed.HomeAsync("A8");
        await client.PutAsync($"/api/homes/{id}/assessment", Update(1, "Mike's private note"));

        int partnerId;
        await using (var db = seed.Db()) partnerId = (await db.Members.SingleAsync(m => m.DisplayName == "Partner")).Id;
        var partner = factory.CreateClient();
        partner.DefaultRequestHeaders.Add("X-Homey-Member", partnerId.ToString());

        var theirs = (await partner.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Null(theirs.Assessment.Notes);
        Assert.Null(theirs.Assessment.Rank);
    }

    // ---------- nickname ----------

    [Fact]
    public async Task A_nickname_is_trimmed_shared_and_can_be_cleared()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("N1", nickname: null);

        await client.PutAsync($"/api/homes/{id}/nickname", new NicknameUpdateDto("  Clean Pink Spa  "));
        Assert.Equal("Clean Pink Spa", (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!.Nickname);

        await client.PutAsync($"/api/homes/{id}/nickname", new NicknameUpdateDto("   "));
        var cleared = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Null(cleared.Nickname);
        Assert.Equal("100 Fixture, Las Vegas", cleared.DisplayName);
    }

    [Fact]
    public async Task A_nickname_over_40_characters_is_refused()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("N2");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"/api/homes/{id}/nickname", new NicknameUpdateDto(new string('n', 41)))).StatusCode);
    }

    [Fact]
    public async Task Editing_an_unknown_home_is_404()
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsync("/api/homes/9999/nickname", new NicknameUpdateDto("x"))).StatusCode);
    }

    // ---------- stage ----------

    [Fact]
    public async Task Passing_needs_a_reason_then_records_the_reasons_note_and_history()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S1", stage: Stage.NeedsReview);

        var refused = await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("passed", [], "no thanks"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var ok = await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("passed", ["price", "hoa_fees"], "too much"));
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal("passed", d.Stage);
        Assert.Equal(["price", "hoa_fees"], d.PassReasons);
        Assert.Equal("too much", d.PassNote);
        Assert.Contains("needs review to passed", d.History[0]);
        Assert.Equal(["new_candidate"], d.StageOptions.Select(o => o.To));      // only reconsider is left, and it goes back to the inbox
    }

    [Fact]
    public async Task Reconsidering_needs_a_reconsider_reason_and_keeps_the_original_pass_reason_in_history()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S2", stage: Stage.NeedsReview);
        await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("passed", ["price"], null));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("new_candidate", ["price"], null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("want_to_tour", ["price_dropped"], null))).StatusCode);   // no skipping the inbox
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("new_candidate", ["price_dropped"], "listing cut by 20k"))).StatusCode);

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal("new_candidate", d.Stage);
        Assert.Empty(d.PassReasons);                                            // no longer passed, so no pass reasons or note on the home...
        Assert.Null(d.PassNote);
        Assert.Equal(2, d.History.Count);                                       // passed, reconsidered (the home already had a decision row)
        Assert.Contains(d.History, h => h.Contains("passed to new candidate") && h.Contains("price dropped"));
        Assert.Contains(d.History, h => h.Contains("needs review to passed") && h.Contains("price"));
    }

    [Fact]
    public async Task An_impossible_move_is_refused_with_a_plain_message()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S3");
        var r = await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("offered", [], null));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("cannot be moved", await r.ErrorAsync());
        var unknown = await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("flying", [], null));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Discarding_a_toured_home_needs_the_partner_when_there_are_two_buyers()
    {
        var (seed, factory, client) = await StartAsync(buyers: 2);
        using var _ = factory;
        var id = await seed.HomeAsync("S4", stage: Stage.TouredCandidate);
        var r = await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("toured_discarded", ["condition"], null));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("partner", await r.ErrorAsync());
        await using var db = seed.Db();
        Assert.Equal(Stage.TouredCandidate, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    [Fact]
    public async Task A_stage_change_never_touches_ratings_or_notes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S5");
        await client.PutAsync($"/api/homes/{id}/assessment", Update(1, "keep me", new() { [seed.Categories["Kitchen"]] = "high" }));
        await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("passed", ["other"], null));

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal("keep me", d.Assessment.Notes);
        Assert.Equal("high", d.Assessment.Ratings.Single(r => r.Category == "Kitchen").Value);
    }

    [Fact]
    public async Task A_new_favorite_has_to_go_through_review_before_it_can_be_passed()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S6", nickname: null, stage: null);

        var direct = await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("passed", ["no_longer_available"], null));
        Assert.Equal(HttpStatusCode.BadRequest, direct.StatusCode);
        Assert.Contains("cannot be moved", await direct.ErrorAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("needs_review", [], null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("passed", ["no_longer_available"], null))).StatusCode);
        Assert.Equal("passed", (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!.Stage);
    }

    [Fact]
    public async Task A_new_candidate_cannot_be_sent_straight_to_tour_but_can_go_to_review_and_back_to_the_inbox()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S7");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("want_to_tour", [], null))).StatusCode);
        Assert.Equal(["needs_review", "lost"], (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!.StageOptions.Select(o => o.To));

        await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("needs_review", [], null));
        var inReview = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal("needs_review", inReview.Stage);
        Assert.Equal(["want_to_tour", "passed", "new_candidate", "lost"], inReview.StageOptions.Select(o => o.To));

        await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("new_candidate", [], null));
        var back = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal("new_candidate", back.Stage);
        Assert.Contains(back.History, h => h.Contains("new candidate to needs review"));
        Assert.Contains(back.History, h => h.Contains("needs review to new candidate"));
    }

    // ---------- assumptions ----------

    [Fact]
    public async Task Assumptions_round_trip_and_unlock_the_monthly_cost()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("C1");
        Assert.Null((await client.GetAsync<CostAssumptionsDto>("/api/assumptions"))!.InterestRate);

        var saved = new CostAssumptionsDto(0.065m, 30, 0.10m, 0.006m, 1500m, 0.006m);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/assumptions", saved)).StatusCode);

        Assert.Equal(saved, await client.GetAsync<CostAssumptionsDto>("/api/assumptions"));
        var list = (await client.GetAsync<HomeListDto>("/api/homes"))!;
        Assert.True(list.CostAssumptionsComplete);
        Assert.NotNull(list.Homes[0].MonthlyCost);
    }

    [Theory]
    [InlineData(0.9, 30, 0.2)]     // interest rate 90%
    [InlineData(0.06, 3, 0.2)]     // 3-year term
    [InlineData(0.06, 30, 1.5)]    // 150% down
    public async Task Silly_assumptions_are_refused(double rate, int years, double down)
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        var r = await client.PutAsync("/api/assumptions", new CostAssumptionsDto((decimal)rate, years, (decimal)down, null, 1000m, 0m));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    // ---------- sync trigger ----------

    private sealed class FakeOneHome : IOneHomeClient
    {
        public int FavoriteCalls { get; private set; }
        public Task<IReadOnlyList<ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default)
        {
            FavoriteCalls++;
            return Task.FromResult<IReadOnlyList<ListingSnapshot>>([]);
        }
        public Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<Connectors.OneHome.ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Connectors.OneHome.ListingSuggestion>>([]);
    }

    [Fact]
    public async Task The_refresh_button_runs_a_manual_sync_and_a_second_press_is_throttled()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var fake = new FakeOneHome();
        using var factory = new ApiFactory(cs, oneHome: fake);
        var client = factory.CreateClient();

        var first = (await (await client.PostAsync("/api/sync", new { })).Content.ReadFromJsonAsync<SyncRunDto>(Http.Json))!;
        Assert.Equal("Succeeded", first.Outcome);

        var second = (await (await client.PostAsync("/api/sync", new { })).Content.ReadFromJsonAsync<SyncRunDto>(Http.Json))!;
        Assert.Equal("Throttled", second.Outcome);
        Assert.True(second.RetryAfterSeconds > 0);
        Assert.Equal(1, fake.FavoriteCalls);

        await using var db = seed.Db();
        Assert.Equal(SyncTrigger.Manual, (await db.SyncRuns.SingleAsync()).Trigger);
    }

    [Fact]
    public async Task Reconsidering_a_discarded_toured_home_also_clears_its_discard_reasons_but_keeps_them_in_the_history()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S9", stage: Stage.TouredCandidate);
        await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("toured_discarded", ["layout"], "too dark"));
        Assert.Equal(["layout"], (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!.PassReasons);

        await client.PostAsync($"/api/homes/{id}/stage", new StageChangeDto("toured_candidate", ["new_information"], null));

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal("toured_candidate", d.Stage);
        Assert.Empty(d.PassReasons);
        Assert.Null(d.PassNote);
        Assert.Contains(d.History, h => h.Contains("toured candidate to toured discarded") && h.Contains("layout"));   // the story is still there
    }
}
