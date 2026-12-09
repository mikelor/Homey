using System.Net;
using System.Net.Http.Json;
using Homey.Connectors.OneHome;
using Availability = Homey.Data.Availability;
using FeeFrequency = Homey.Data.FeeFrequency;
using ChangeEvent = Homey.Data.ChangeEvent;
using ListingSnapshot = Homey.Data.ListingSnapshot;
using HoaFee = Homey.Data.HoaFee;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class SecurityTests(PostgresFixture pg)
{
    [Fact]
    public async Task Health_is_open()
    {
        var cs = await pg.NewDatabaseAsync();
        using var factory = new ApiFactory(cs, serviceKey: "secret");
        var r = await factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [Fact]
    public async Task A_missing_or_wrong_service_key_is_refused()
    {
        var cs = await pg.NewDatabaseAsync();
        await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs, serviceKey: "secret");
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/homes")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Homey-Key", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/homes")).StatusCode);
    }

    [Fact]
    public async Task The_right_key_and_a_real_member_get_through()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs, serviceKey: "secret");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Homey-Key", "secret");
        client.DefaultRequestHeaders.Add("X-Homey-Member", seed.BuyerId.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/homes")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_member_is_refused()
    {
        var cs = await pg.NewDatabaseAsync();
        await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs, serviceKey: "secret");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Homey-Key", "secret");
        client.DefaultRequestHeaders.Add("X-Homey-Member", "9999");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/homes")).StatusCode);
    }

    [Fact]
    public async Task Without_a_key_outside_development_every_api_call_is_refused()
    {
        var cs = await pg.NewDatabaseAsync();
        await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs, serviceKey: null, environment: "Production");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await factory.CreateClient().GetAsync("/api/homes")).StatusCode);
    }

    [Fact]
    public async Task Without_a_key_in_local_development_the_first_buyer_is_used()
    {
        var cs = await pg.NewDatabaseAsync();
        await new Seeder(cs).HouseholdAsync();
        using var factory = new ApiFactory(cs, serviceKey: null, environment: "Development");
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync("/api/homes")).StatusCode);
    }
}

[Collection("postgres")]
public class ReadEndpointTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync(int buyers = 1)
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync(buyers);
        var factory = new ApiFactory(cs);
        return (seed, factory, factory.CreateClient());
    }

    [Fact]
    public async Task The_active_list_is_ordered_by_rank_with_unranked_last_and_excludes_passed_homes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("M1", "Third", rank: 3);
        await seed.HomeAsync("M2", "First", rank: 1);
        await seed.HomeAsync("M3", "Unranked");
        await seed.HomeAsync("M4", "Gone", Stage.Passed, rank: 2);

        var list = (await client.GetAsync<HomeListDto>("/api/homes"))!;

        Assert.Equal(["First", "Third", "Unranked"], list.Homes.Select(h => h.DisplayName));
        Assert.Equal("active", list.View);
    }

    [Fact]
    public async Task The_passed_view_shows_passed_and_discarded_homes_and_all_shows_everything()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("M1", "Live");
        await seed.HomeAsync("M2", "Passed one", Stage.Passed);
        await seed.HomeAsync("M3", "Discarded", Stage.TouredDiscarded);

        var passed = (await client.GetAsync<HomeListDto>("/api/homes?view=passed"))!;
        Assert.Equal(["Discarded", "Passed one"], passed.Homes.Select(h => h.DisplayName).Order());
        Assert.Equal(3, (await client.GetAsync<HomeListDto>("/api/homes?view=all"))!.Homes.Count);
    }

    [Fact]
    public async Task The_active_view_leaves_out_homes_that_have_their_own_review_tour_and_toured_chips()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("M1", "Candidate");
        await seed.HomeAsync("M6", "Waiting for review", Stage.NeedsReview);
        await seed.HomeAsync("M2", "Want to tour", Stage.WantToTour);
        await seed.HomeAsync("M3", "Toured and in", Stage.TouredCandidate);
        await seed.HomeAsync("M4", "Toured and out", Stage.TouredDiscarded);
        await seed.HomeAsync("M5", "Ready to offer", Stage.WantToOffer);

        var active = (await client.GetAsync<HomeListDto>("/api/homes"))!;
        var review = (await client.GetAsync<HomeListDto>("/api/homes?view=review"))!;
        var tour = (await client.GetAsync<HomeListDto>("/api/homes?view=tour"))!;
        var current = (await client.GetAsync<HomeListDto>("/api/homes?view=current"))!;

        Assert.Equal(["Candidate", "Ready to offer"], active.Homes.Select(h => h.DisplayName).Order());
        Assert.Equal(["Waiting for review"], review.Homes.Select(h => h.DisplayName));
        Assert.Equal("review", review.View);
        Assert.Equal(["Want to tour"], tour.Homes.Select(h => h.DisplayName));
        Assert.Equal("tour", tour.View);
        // "current" is what the ranking board and the CSV use: every live home, including the two with their own chips.
        Assert.Equal(["Candidate", "Ready to offer", "Toured and in", "Waiting for review", "Want to tour"], current.Homes.Select(h => h.DisplayName).Order());
    }

    [Fact]
    public async Task The_toured_view_shows_only_toured_in_the_running_homes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("M1", "Just a candidate");
        await seed.HomeAsync("M2", "Want to tour", Stage.WantToTour);
        await seed.HomeAsync("M3", "Toured and in", Stage.TouredCandidate);
        await seed.HomeAsync("M4", "Toured and out", Stage.TouredDiscarded);
        await seed.HomeAsync("M5", "Passed one", Stage.Passed);
        await seed.HomeAsync("M6", "Also toured and in", Stage.TouredCandidate);

        var toured = (await client.GetAsync<HomeListDto>("/api/homes?view=toured"))!;

        Assert.Equal("toured", toured.View);
        Assert.Equal(["Also toured and in", "Toured and in"], toured.Homes.Select(h => h.DisplayName).Order());
        Assert.All(toured.Homes, h => Assert.Equal("toured_candidate", h.Stage));
    }

    [Fact]
    public async Task A_favorite_with_no_decision_is_a_new_candidate_flagged_and_counted()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("N1", nickname: null, stage: null);

        var list = (await client.GetAsync<HomeListDto>("/api/homes"))!;
        var card = Assert.Single(list.Homes);
        Assert.True(card.IsNewFavorite);
        Assert.Equal("new_candidate", card.Stage);
        Assert.Equal("100 Fixture, Las Vegas", card.DisplayName);   // the address stands in for the nickname
        Assert.Equal(1, list.NewFavoritesWaiting);
    }

    [Fact]
    public async Task A_home_that_is_not_a_favorite_and_has_no_decision_is_not_listed()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("X1", nickname: null, stage: null, favorite: false);
        Assert.Empty((await client.GetAsync<HomeListDto>("/api/homes"))!.Homes);
    }

    [Fact]
    public async Task Hoa_comes_from_onehome_when_it_has_fees_and_falls_back_to_the_imported_fee()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var withOneHome = await seed.HomeAsync("H1", "WithOneHome");
        await seed.FeeAsync(withOneHome, "Master", 76m, FeeFrequency.Monthly, FeeSource.OneHome);
        await seed.FeeAsync(withOneHome, "Sub", 118m, FeeFrequency.Quarterly, FeeSource.OneHome);
        await seed.FeeAsync(withOneHome, "HOA (imported)", 999m, FeeFrequency.Monthly, FeeSource.Manual);
        var importedOnly = await seed.HomeAsync("H2", "ImportedOnly");
        await seed.FeeAsync(importedOnly, "HOA (imported)", 173m, FeeFrequency.Monthly, FeeSource.Manual);
        await seed.HomeAsync("H3", "Unknown");

        var homes = (await client.GetAsync<HomeListDto>("/api/homes"))!.Homes.ToDictionary(h => h.DisplayName);
        Assert.Equal(115.33m, Math.Round(homes["WithOneHome"].HoaMonthly!.Value, 2));
        Assert.Equal(173m, homes["ImportedOnly"].HoaMonthly);
        Assert.Null(homes["Unknown"].HoaMonthly);
    }

    [Fact]
    public async Task Monthly_cost_appears_only_when_the_owner_has_set_assumptions()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("C1", "Costed");

        var before = (await client.GetAsync<HomeListDto>("/api/homes"))!;
        Assert.False(before.CostAssumptionsComplete);
        Assert.Null(before.Homes[0].MonthlyCost);

        await seed.AssumptionsAsync();
        var after = (await client.GetAsync<HomeListDto>("/api/homes"))!;
        Assert.True(after.CostAssumptionsComplete);
        Assert.Equal(2748.20m, Math.Round(after.Homes[0].MonthlyCost!.Value, 2));  // P&I 2,398.20 + tax 250 (listing 3,000) + insurance 100, no HOA
    }

    [Fact]
    public async Task Score_and_coverage_use_the_buyers_ratings_and_weights()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("S1", "Scored");
        await using (var db = seed.Db())
        {
            var a = new Assessment { MemberId = seed.BuyerId, PropertyId = id, UpdatedAt = Seeder.Now };
            db.Assessments.Add(a);
            await db.SaveChangesAsync();
            // Location (weight 2) High, Kitchen Med, Bathrooms High, Outside Low: the worked example, 80
            db.Ratings.AddRange(
                new Rating { AssessmentId = a.Id, CategoryId = seed.Categories["Location"], Value = RatingValue.High, UpdatedAt = Seeder.Now },
                new Rating { AssessmentId = a.Id, CategoryId = seed.Categories["Kitchen"], Value = RatingValue.Med, UpdatedAt = Seeder.Now },
                new Rating { AssessmentId = a.Id, CategoryId = seed.Categories["Bathrooms"], Value = RatingValue.High, UpdatedAt = Seeder.Now },
                new Rating { AssessmentId = a.Id, CategoryId = seed.Categories["Outside"], Value = RatingValue.Low, UpdatedAt = Seeder.Now });
            await db.SaveChangesAsync();
        }
        var card = (await client.GetAsync<HomeListDto>("/api/homes"))!.Homes.Single();
        Assert.Equal(80m, card.Score);
        Assert.Equal((4, 4), (card.RatedCategories, card.TotalCategories));
    }

    [Fact]
    public async Task A_home_with_no_ratings_has_no_score_rather_than_zero()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("S2");
        var card = (await client.GetAsync<HomeListDto>("/api/homes"))!.Homes.Single();
        Assert.Null(card.Score);
        Assert.Equal(0, card.RatedCategories);
    }

    [Fact]
    public async Task Recent_changes_show_on_the_card_in_plain_words()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("R1", "Dropped");
        await seed.EventAsync(id, ChangeEventKind.PriceChange, "500000.00", "485000.00");
        var card = (await client.GetAsync<HomeListDto>("/api/homes"))!.Homes.Single();
        Assert.Equal("Price dropped from $500,000 to $485,000 (-$15,000, -3.0%)", card.RecentChange);
    }

    [Fact]
    public async Task The_detail_page_has_facts_fees_history_and_the_stage_options()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.AssumptionsAsync();
        var id = await seed.HomeAsync("D1", "Detail", Stage.WantToTour, rank: 2);
        await seed.FeeAsync(id, "Master", 76m, FeeFrequency.Monthly, FeeSource.OneHome);
        await seed.FeeAsync(id, "Sub", 118m, FeeFrequency.Quarterly, FeeSource.OneHome);
        await seed.FeeAsync(id, "Move-in", 500m, FeeFrequency.OneTime, FeeSource.OneHome);
        await seed.EventAsync(id, ChangeEventKind.AvailabilityChange, "active", "pending");

        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;

        Assert.Equal(("Detail", "D1", 3m, 2m, 1800, 2010), (d.DisplayName, d.MlsNumber, d.Beds, d.Baths, d.SquareFeet, d.YearBuilt));
        Assert.Equal("want_to_tour", d.Stage);
        Assert.Equal(115.33m, Math.Round(d.HoaMonthlyTotal, 2));
        Assert.Equal(500m, d.HoaOneTimeTotal);
        Assert.Equal(3, d.HoaFees.Count);
        Assert.NotNull(d.MonthlyCost);
        Assert.Equal(2, d.Assessment.Rank);
        Assert.Equal(4, d.Categories.Count);
        Assert.Equal("Now pending", d.Changes[0].Text);
        Assert.Equal(["toured_candidate", "toured_discarded", "passed", "needs_review", "lost"], d.StageOptions.Select(o => o.To));
        Assert.Contains(d.StageOptions, o => o.To == "passed" && o.NeedsReasons && o.ReasonChoices.Contains("price"));
    }

    [Fact]
    public async Task Price_history_keeps_only_the_points_where_something_changed()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("P1");
        await using (var db = seed.Db())
        {
            var listing = await db.SourceListings.SingleAsync(l => l.PropertyId == id);
            foreach (var (day, price) in new[] { (0, 500000m), (1, 500000m), (2, 485000m), (3, 485000m), (4, 485000m) })
                db.ListingSnapshots.Add(new ListingSnapshot { SourceListingId = listing.Id, CapturedAt = Seeder.Now.AddDays(day), ListPrice = price, Availability = Availability.Active });
            await db.SaveChangesAsync();
        }
        var d = (await client.GetAsync<HomeDetailDto>($"/api/homes/{id}"))!;
        Assert.Equal([500000m, 485000m], d.PriceHistory.Select(p => p.Price!.Value));
    }

    [Fact]
    public async Task An_unknown_home_is_404()
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/homes/9999")).StatusCode);
    }

    [Fact]
    public async Task The_change_feed_is_newest_first_and_leaves_out_discarded_homes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var live = await seed.HomeAsync("F1", "Live");
        var gone = await seed.HomeAsync("F2", "Gone", Stage.Passed);
        await seed.EventAsync(live, ChangeEventKind.BackOnMarket, age: TimeSpan.FromHours(30));
        await seed.EventAsync(live, ChangeEventKind.PriceChange, "500000.00", "490000.00", age: TimeSpan.FromHours(2));
        await seed.EventAsync(gone, ChangeEventKind.BackOnMarket);

        var feed = (await client.GetAsync<ChangeFeedDto>("/api/changes?days=7"))!;
        Assert.Equal(["Live", "Live"], feed.Changes.Select(c => c.HomeName));
        Assert.StartsWith("Price dropped", feed.Changes[0].Text);
        Assert.Equal("Back on the market", feed.Changes[1].Text);
    }

    [Fact]
    public async Task The_sync_status_says_so_when_no_sync_has_ever_run_and_when_the_link_needs_replacing()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var none = (await client.GetAsync<SyncStatusDto>("/api/sync/status"))!;
        Assert.True(none.NeedsAttention);

        await using (var db = seed.Db())
        {
            db.SyncRuns.Add(new SyncRun { Trigger = SyncTrigger.Daily, StartedAt = Seeder.Now, Status = SyncStatus.NeedsNewLink, Error = "Ask the agent for a new link." });
            await db.SaveChangesAsync();
        }
        var bad = (await client.GetAsync<SyncStatusDto>("/api/sync/status"))!;
        Assert.Equal(("needs_new_link", true), (bad.Status, bad.NeedsAttention));
        Assert.Contains("new link", bad.Message);
    }

    [Fact]
    public async Task The_csv_export_still_includes_homes_to_tour_and_toured_homes()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        await seed.HomeAsync("X1", "Plain candidate");
        await seed.HomeAsync("X2", "Going to tour", Stage.WantToTour);
        await seed.HomeAsync("X3", "Toured one", Stage.TouredCandidate);

        var csv = System.Text.Encoding.UTF8.GetString(await (await client.GetAsync("/api/export/homes.csv")).Content.ReadAsByteArrayAsync());

        Assert.Contains("Plain candidate", csv);
        Assert.Contains("Going to tour", csv);
        Assert.Contains("Toured one", csv);
    }

    [Fact]
    public async Task The_csv_export_quotes_commas_and_neutralizes_formulas()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var id = await seed.HomeAsync("E1", "Has, comma", rank: 1);
        await using (var db = seed.Db())
        {
            db.Assessments.Update(await db.Assessments.SingleAsync(a => a.PropertyId == id));
            (await db.Assessments.SingleAsync(a => a.PropertyId == id)).Notes = "=HYPERLINK(\"http://bad\")";
            await db.SaveChangesAsync();
        }
        var response = await client.GetAsync("/api/export/homes.csv");
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));                       // BOM so Excel reads it as UTF-8
        var csv = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('﻿');
        Assert.StartsWith("Rank,Nickname,Address,MLS #,Stage,Price,HOA per month,Monthly cost,Score,Availability,Notes", csv);
        Assert.Contains("\"Has, comma\"", csv);
        Assert.DoesNotContain(",=HYPERLINK", csv);
        Assert.Contains("'=HYPERLINK", csv);
    }
}

[Collection("postgres")]
public class MemberLookupTests(PostgresFixture pg)
{
    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        await using (var db = seed.Db())
        {
            var mike = await db.Members.SingleAsync();
            mike.Email = "mike@example.invalid";
            db.Members.Add(new Member { SearchProfileId = seed.ProfileId, DisplayName = "No email", Role = MemberRole.Buyer });
            db.Members.Add(new Member { SearchProfileId = seed.ProfileId, DisplayName = "Agent", Role = MemberRole.Agent, Email = "agent@example.invalid" });
            await db.SaveChangesAsync();
        }
        var factory = new ApiFactory(cs, serviceKey: "secret");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Homey-Key", "secret");
        return (seed, factory, client);
    }

    [Fact]
    public async Task A_buyer_with_that_email_is_found_whatever_the_capitalization()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        foreach (var typed in new[] { "mike@example.invalid", "  Mike@Example.INVALID ", "MIKE@EXAMPLE.INVALID" })
        {
            var member = (await client.GetAsync<MemberDto>("/api/members/by-email?email=" + Uri.EscapeDataString(typed)))!;
            Assert.Equal((seed.BuyerId, "Mike"), (member.Id, member.Name));
        }
    }

    [Fact]
    public async Task An_email_that_is_not_on_the_list_is_a_plain_404()
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        var r = await client.GetAsync("/api/members/by-email?email=stranger%40example.invalid");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("No such member.", await r.ErrorAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_email_never_matches_a_member_who_has_no_email(string email)
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/members/by-email?email=" + Uri.EscapeDataString(email))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/members/by-email")).StatusCode);
    }

    [Fact]
    public async Task Only_buyers_can_sign_in_so_the_agents_email_does_not_count()
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/members/by-email?email=agent%40example.invalid")).StatusCode);
    }

    [Fact]
    public async Task The_lookup_needs_the_service_key()
    {
        var (_, factory, _) = await StartAsync();
        using var _f = factory;
        var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/members/by-email?email=mike%40example.invalid")).StatusCode);
    }

    [Fact]
    public async Task A_wildcard_or_partial_email_matches_nobody()
    {
        var (_, factory, client) = await StartAsync();
        using var _f = factory;
        foreach (var typed in new[] { "%@example.invalid", "mike@", "mike", "*@example.invalid" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/members/by-email?email=" + Uri.EscapeDataString(typed))).StatusCode);
    }

    [Fact]
    public async Task A_flood_of_events_on_passed_homes_cannot_push_a_live_homes_news_out_of_the_feed()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var live = await seed.HomeAsync("N1", "Live one");
        var passed = await seed.HomeAsync("N2", "Passed one", Stage.Passed);
        await seed.EventAsync(live, ChangeEventKind.PriceChange, "$500,000", "$480,000", age: TimeSpan.FromDays(5));
        await using (var db = seed.Db())
        {
            var listing = await db.SourceListings.FirstAsync(l => l.PropertyId == passed);
            for (var i = 0; i < 520; i++)
                db.ChangeEvents.Add(new ChangeEvent { PropertyId = passed, SourceListingId = listing.Id, Kind = ChangeEventKind.PriceChange, DetectedAt = DateTimeOffset.UtcNow.AddHours(-1).AddSeconds(-i), OldValue = "$1", NewValue = "$2" });
            await db.SaveChangesAsync();
        }

        var feed = (await client.GetAsync<ChangeFeedDto>("/api/changes?days=30"))!;

        Assert.Contains(feed.Changes, c => c.HomeName == "Live one");              // newer passed-home events used to fill all 500 places
        Assert.DoesNotContain(feed.Changes, c => c.HomeName == "Passed one");
    }

    [Fact]
    public async Task Another_households_decision_never_hides_a_home_from_this_households_feed()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var home = await seed.HomeAsync("N5", "Shared home");           // live for this household
        await seed.EventAsync(home, ChangeEventKind.PriceChange, "$500,000", "$480,000", age: TimeSpan.FromDays(2));
        await using (var db = seed.Db())
        {
            // A second household that passed on the very same home.
            var other = new SearchProfile { Name = "Another household" };
            db.SearchProfiles.Add(other);
            await db.SaveChangesAsync();
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = other.Id, PropertyId = home, Stage = Stage.Passed, StageChangedAt = DateTimeOffset.UtcNow, PassReasons = ["price"] });
            await db.SaveChangesAsync();
        }

        var feed = (await client.GetAsync<ChangeFeedDto>("/api/changes?days=30"))!;

        Assert.Contains(feed.Changes, c => c.HomeName == "Shared home");
    }

    [Fact]
    public async Task This_households_own_pass_still_hides_the_home_even_when_another_household_keeps_it_live()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        var home = await seed.HomeAsync("N6", "We passed", Stage.Passed);
        await seed.EventAsync(home, ChangeEventKind.PriceChange, "$500,000", "$480,000", age: TimeSpan.FromDays(2));
        await using (var db = seed.Db())
        {
            var other = new SearchProfile { Name = "Another household" };
            db.SearchProfiles.Add(other);
            await db.SaveChangesAsync();
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = other.Id, PropertyId = home, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var feed = (await client.GetAsync<ChangeFeedDto>("/api/changes?days=30"))!;

        Assert.DoesNotContain(feed.Changes, c => c.HomeName == "We passed");
    }
}
