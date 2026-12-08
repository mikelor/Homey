using Homey.Data;
using Homey.Digest;

namespace Homey.Digest.Tests;

public class DigestBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);
    private static readonly DigestOptions Options = new() { TopN = 5, LowRankFrom = 15 };

    private static HomeContext Home(int id, int? rank, Stage? stage = Stage.NewCandidate, string? name = null) =>
        new(id, $"MLS{id}", name ?? $"Nick{id}", $"{id} Fixture St", stage, rank, 500000m);

    private static EventInput Ev(long id, int propertyId, ChangeEventKind kind, string? oldValue = null, string? newValue = null) =>
        new(id, propertyId, kind, oldValue, newValue, Now.AddHours(-3));

    private static DigestInput Input(IEnumerable<HomeContext> homes, IEnumerable<EventInput> events, bool weekly = false,
        SyncHealthInput? health = null, int tracked = 30, int waiting = 0) =>
        new(Now, weekly, homes.ToList(), events.ToList(), health ?? SyncHealthInput.Ok(Now.AddHours(-8)), tracked, waiting, Options);

    private static string[] Names(IEnumerable<DigestEntry> entries) => entries.Select(e => e.Home.DisplayName).ToArray();

    // ---------- tiers ----------

    [Fact]
    public void A_price_drop_on_a_top_ranked_home_is_urgent()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 2)], [Ev(1, 1, ChangeEventKind.PriceChange, "500000.00", "485000.00")]));
        Assert.Equal(["Nick1"], Names(d.Urgent));
        Assert.Empty(d.Daily);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("active_under_contract")]
    [InlineData("closed")]
    [InlineData("withdrawn")]
    public void Going_off_the_market_on_a_top_ranked_home_is_urgent(string newStatus)
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 1)], [Ev(1, 1, ChangeEventKind.AvailabilityChange, "active", newStatus)]));
        Assert.Single(d.Urgent);
    }

    [Fact]
    public void Back_on_market_on_a_top_ranked_home_is_urgent()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 5)], [Ev(1, 1, ChangeEventKind.BackOnMarket)]));
        Assert.Single(d.Urgent);
    }

    [Fact]
    public void The_same_events_on_a_home_below_the_top_are_daily()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 6), Home(2, rank: null)],
            [Ev(1, 1, ChangeEventKind.PriceChange, "500000.00", "485000.00"), Ev(2, 2, ChangeEventKind.BackOnMarket)]));
        Assert.Empty(d.Urgent);
        Assert.Equal(["Nick1", "Nick2"], Names(d.Daily));
    }

    [Fact]
    public void A_price_rise_on_a_top_home_is_not_urgent()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 1)], [Ev(1, 1, ChangeEventKind.PriceChange, "485000.00", "500000.00")]));
        Assert.Empty(d.Urgent);
        Assert.Single(d.Daily);
    }

    [Fact]
    public void Price_changes_on_low_ranked_homes_wait_for_the_weekly_summary()
    {
        var events = new[] { Ev(1, 1, ChangeEventKind.PriceChange, "500000.00", "490000.00") };
        var mid = DigestBuilder.Build(Input([Home(1, rank: 16)], events, weekly: false));
        Assert.True(mid.IsEmpty);                           // nothing to say on an ordinary day
        Assert.Empty(mid.IncludedEventIds);                 // and the event is left unreported for the weekly day

        var monday = DigestBuilder.Build(Input([Home(1, rank: 16)], events, weekly: true));
        Assert.Equal(["Nick1"], Names(monday.Weekly));
        Assert.Equal([1L], monday.IncludedEventIds);
    }

    [Fact]
    public void New_favorites_and_un_hearting_are_daily_whatever_the_rank()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 1), Home(2, null, stage: null)],
            [Ev(1, 1, ChangeEventKind.Unfavorited), Ev(2, 2, ChangeEventKind.Favorited)]));
        Assert.Empty(d.Urgent);
        Assert.Equal(2, d.Daily.Count);
    }

    [Theory]
    [InlineData(Stage.Passed)]
    [InlineData(Stage.TouredDiscarded)]
    [InlineData(Stage.Closed)]
    [InlineData(Stage.Lost)]
    public void Discarded_homes_never_alert(Stage stage)
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 1, stage)], [Ev(1, 1, ChangeEventKind.BackOnMarket), Ev(2, 1, ChangeEventKind.PriceChange, "5.00", "4.00")]));
        Assert.True(d.IsEmpty);
        Assert.Empty(d.IncludedEventIds);
    }

    [Fact]
    public void A_favorite_with_no_decision_yet_counts_as_a_new_candidate_and_can_alert()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: null, stage: null)], [Ev(1, 1, ChangeEventKind.BackOnMarket)]));
        Assert.Single(d.Daily);
    }

    // ---------- grouping and order ----------

    [Fact]
    public void One_home_appears_once_in_its_highest_tier_with_all_its_changes()
    {
        var d = DigestBuilder.Build(Input([Home(1, rank: 1)],
        [
            Ev(1, 1, ChangeEventKind.PriceChange, "500000.00", "485000.00"),
            Ev(2, 1, ChangeEventKind.PriceChange, "485000.00", "490000.00"),   // a rise: daily on its own
            Ev(3, 1, ChangeEventKind.AvailabilityChange, "active", "pending"),
        ]));
        var entry = Assert.Single(d.Urgent);
        Assert.Empty(d.Daily);
        Assert.Equal(3, entry.Lines.Count);
        Assert.Equal([1L, 2L, 3L], entry.EventIds.OrderBy(i => i));
    }

    [Fact]
    public void Entries_are_ordered_by_rank_with_unranked_last()
    {
        var d = DigestBuilder.Build(Input([Home(1, 4, name: "C"), Home(2, 1, name: "A"), Home(3, null, name: "Z"), Home(4, 9, name: "B")],
            new[] { 1, 2, 3, 4 }.Select(i => Ev(i, i, ChangeEventKind.Favorited))));
        Assert.Equal(["A", "C", "B", "Z"], Names(d.Daily));
    }

    [Fact]
    public void Included_event_ids_cover_exactly_what_is_shown()
    {
        var d = DigestBuilder.Build(Input([Home(1, 1), Home(2, 20)],
        [
            Ev(1, 1, ChangeEventKind.BackOnMarket),
            Ev(2, 2, ChangeEventKind.PriceChange, "5.00", "4.00"),   // weekly, held back
        ]));
        Assert.Equal([1L], d.IncludedEventIds.OrderBy(i => i));
    }

    // ---------- wording ----------

    [Fact]
    public void Price_lines_show_the_amount_and_percent_in_plain_words()
    {
        var drop = DigestBuilder.Build(Input([Home(1, 9)], [Ev(1, 1, ChangeEventKind.PriceChange, "500000.00", "485000.00")]));
        Assert.Equal("Price dropped from $500,000 to $485,000 (-$15,000, -3.0%)", drop.Daily[0].Lines[0]);
        var rise = DigestBuilder.Build(Input([Home(1, 9)], [Ev(1, 1, ChangeEventKind.PriceChange, "485000.00", "500000.00")]));
        Assert.Equal("Price rose from $485,000 to $500,000 (+$15,000, +3.1%)", rise.Daily[0].Lines[0]);
    }

    [Theory]
    [InlineData("pending", "Now pending")]
    [InlineData("active_under_contract", "Now under contract")]
    [InlineData("closed", "Sold (closed)")]
    [InlineData("coming_soon", "Coming soon")]
    [InlineData("active", "Active again")]
    public void Status_lines_use_plain_words(string status, string expected)
    {
        var d = DigestBuilder.Build(Input([Home(1, 1)], [Ev(1, 1, ChangeEventKind.AvailabilityChange, "x", status)]));
        Assert.Equal(expected, d.Urgent.Concat(d.Daily).Single().Lines[0]);
    }

    [Fact]
    public void Other_events_have_plain_lines()
    {
        var d = DigestBuilder.Build(Input([Home(1, 9)],
            [Ev(1, 1, ChangeEventKind.BackOnMarket), Ev(2, 1, ChangeEventKind.Favorited), Ev(3, 1, ChangeEventKind.Unfavorited)]));
        var lines = d.Daily[0].Lines;
        Assert.Contains("Back on the market", lines);
        Assert.Contains("New favorite on OneHome", lines);
        Assert.Contains("No longer a OneHome favorite", lines);
    }

    // ---------- health ----------

    [Fact]
    public void A_rejected_link_makes_a_digest_even_with_no_changes()
    {
        var d = DigestBuilder.Build(Input([], [], health: new(SyncStatus.NeedsNewLink, "OneHome did not accept the link", Now.AddHours(-8))));
        Assert.False(d.IsEmpty);
        Assert.Contains(d.HealthProblems, p => p.Contains("new link", StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("Homey: needs attention", d.Subject);
    }

    [Theory]
    [InlineData(SyncStatus.Blocked, "blocked")]
    [InlineData(SyncStatus.SchemaDrift, "changed")]
    [InlineData(SyncStatus.Failed, "failed")]
    public void Other_sync_problems_are_reported_in_plain_words(SyncStatus status, string word)
    {
        var d = DigestBuilder.Build(Input([], [], health: new(status, "something safe", Now.AddHours(-8))));
        Assert.Contains(d.HealthProblems, p => p.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_sync_that_has_not_succeeded_for_a_day_and_a_half_is_reported()
    {
        var d = DigestBuilder.Build(Input([], [], health: SyncHealthInput.Ok(Now.AddHours(-40))));
        Assert.Contains(d.HealthProblems, p => p.Contains("40"));
    }

    [Fact]
    public void No_sync_at_all_is_reported()
    {
        var d = DigestBuilder.Build(Input([], [], health: new(null, null, null)));
        Assert.Contains(d.HealthProblems, p => p.Contains("never", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_healthy_sync_with_no_changes_gives_an_empty_digest()
    {
        Assert.True(DigestBuilder.Build(Input([], [])).IsEmpty);
    }

    // ---------- subject ----------

    [Fact]
    public void Subject_counts_urgent_items_and_updates()
    {
        var d = DigestBuilder.Build(Input([Home(1, 1), Home(2, 1), Home(3, 9), Home(4, null, null)],
            [Ev(1, 1, ChangeEventKind.BackOnMarket), Ev(2, 2, ChangeEventKind.BackOnMarket), Ev(3, 3, ChangeEventKind.Favorited), Ev(4, 4, ChangeEventKind.Favorited)]));
        Assert.Equal("Homey: 2 urgent, 2 updates", d.Subject);
    }

    [Fact]
    public void Subject_with_one_update_is_singular()
    {
        var d = DigestBuilder.Build(Input([Home(1, 9)], [Ev(1, 1, ChangeEventKind.Favorited)]));
        Assert.Equal("Homey: 1 update", d.Subject);
    }

    [Fact]
    public void Footer_numbers_are_carried_through()
    {
        var d = DigestBuilder.Build(Input([Home(1, 9)], [Ev(1, 1, ChangeEventKind.Favorited)], tracked: 41, waiting: 11));
        Assert.Equal((41, 11), (d.TrackedCount, d.NewFavoritesWaiting));
    }
}
