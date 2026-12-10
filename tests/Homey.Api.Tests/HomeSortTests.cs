using Homey.Api;
using Homey.Contracts;

namespace Homey.Api.Tests;

public class HomeSortTests
{
    private static HomeCardDto Card(int id, string? area = null, double? lat = null, double? lon = null, decimal? price = null, int? sqft = null, int? days = null) =>
        new(id, "Home " + id, null, null, "M" + id, "new_candidate", "active", price, null, null, null, null, null, 0, 0, true, false, null, null,
            Latitude: lat, Longitude: lon, SquareFeet: sqft, Area: area, DaysOnMarket: days);

    private static int[] Ids(IEnumerable<HomeCardDto> cards) => [.. cards.Select(c => c.Id)];

    // ---------- which sort and direction

    [Theory]
    [InlineData("price", "desc", "price", "desc")]
    [InlineData("PRICE", " ASC ", "price", "asc")]
    [InlineData("price", null, "price", "asc")]               // no direction: the first one that belongs to the sort
    [InlineData("price", "ns", "price", "asc")]               // a direction from another sort
    [InlineData("area", "we", "area", "we")]
    [InlineData("area", "asc", "area", "ns")]
    [InlineData("area", null, "area", "ns")]
    [InlineData("dom", "desc", "dom", "desc")]
    [InlineData("sqft", "asc", "sqft", "asc")]
    [InlineData("bogus", "asc", "", "")]
    [InlineData(null, "asc", "", "")]
    [InlineData("", "", "", "")]
    public void The_sort_and_direction_are_checked(string? sort, string? dir, string expectedSort, string expectedDir) =>
        Assert.Equal((expectedSort, expectedDir), HomeSort.Normalize(sort, dir));

    // ---------- price, square feet, days on market

    [Fact]
    public void Price_runs_low_to_high_or_high_to_low_with_homes_without_a_price_last_either_way()
    {
        var cards = new List<HomeCardDto> { Card(1, price: 500m), Card(2), Card(3, price: 300m), Card(4, price: 900m) };

        Assert.Equal([3, 1, 4, 2], Ids(HomeSort.Apply(cards, "price", "asc")));
        Assert.Equal([4, 1, 3, 2], Ids(HomeSort.Apply(cards, "price", "desc")));
    }

    [Fact]
    public void Square_feet_and_days_on_market_sort_the_same_way()
    {
        var cards = new List<HomeCardDto> { Card(1, sqft: 2200, days: 40), Card(2, sqft: 1700, days: 3), Card(3, days: 200), Card(4, sqft: 2900) };

        Assert.Equal([2, 1, 4, 3], Ids(HomeSort.Apply(cards, "sqft", "asc")));
        Assert.Equal([4, 1, 2, 3], Ids(HomeSort.Apply(cards, "sqft", "desc")));
        Assert.Equal([2, 1, 3, 4], Ids(HomeSort.Apply(cards, "dom", "asc")));
        Assert.Equal([3, 1, 2, 4], Ids(HomeSort.Apply(cards, "dom", "desc")));
    }

    [Fact]
    public void Equal_values_keep_the_usual_order_because_the_sort_is_stable()
    {
        var cards = new List<HomeCardDto> { Card(7, price: 500m), Card(5, price: 500m), Card(6, price: 400m), Card(8, price: 500m) };

        Assert.Equal([6, 7, 5, 8], Ids(HomeSort.Apply(cards, "price", "asc")));
        Assert.Equal([7, 5, 8, 6], Ids(HomeSort.Apply(cards, "price", "desc")));
    }

    [Fact]
    public void No_sort_leaves_the_usual_order_alone()
    {
        var cards = new List<HomeCardDto> { Card(3, price: 9m), Card(1, price: 1m), Card(2, price: 5m) };
        Assert.Equal([3, 1, 2], Ids(HomeSort.Apply(cards, "", "")));
    }

    // ---------- areas

    private static List<HomeCardDto> Neighbourhoods() =>
    [
        // North: Centennial, middle: Summerlin, south: Henderson. Longitude: Summerlin is west, then Centennial, then Henderson east.
        Card(1, "Summerlin", 36.17, -115.31), Card(2, "Centennial", 36.28, -115.20), Card(3, "Henderson", 36.00, -115.05),
        Card(4, "Summerlin", 36.19, -115.33), Card(5, "centennial", 36.30, -115.22), Card(6, "Henderson", 35.99, -115.02),
    ];

    [Fact]
    public void Areas_run_north_to_south_with_the_homes_of_an_area_together_and_north_first_inside_it()
    {
        Assert.Equal([5, 2, 4, 1, 3, 6], Ids(HomeSort.Apply(Neighbourhoods(), "area", "ns")));
    }

    [Fact]
    public void Areas_run_south_to_north_west_to_east_and_east_to_west()
    {
        Assert.Equal([6, 3, 1, 4, 2, 5], Ids(HomeSort.Apply(Neighbourhoods(), "area", "sn")));
        Assert.Equal([4, 1, 5, 2, 3, 6], Ids(HomeSort.Apply(Neighbourhoods(), "area", "we")));
        Assert.Equal([6, 3, 2, 5, 1, 4], Ids(HomeSort.Apply(Neighbourhoods(), "area", "ew")));
    }

    [Fact]
    public void Homes_with_no_area_or_no_position_come_last_in_a_group_of_their_own()
    {
        var cards = new List<HomeCardDto>
        {
            Card(1), Card(2, "Summerlin", 36.17, -115.31), Card(3, "Lonely"), Card(4, "Summerlin"), Card(5, "Henderson", 36.0, -115.0),
        };

        var ns = HomeSort.Apply(cards, "area", "ns");

        Assert.Equal([2, 4, 5, 3, 1], Ids(ns));          // a located home leads its group; no-position areas, then no area at all, are last
    }

    // ---------- area names

    [Theory]
    [InlineData("Mesa Park", "Mesa Park")]
    [InlineData("  Jade Ridge ", "Jade Ridge")]
    [InlineData("Rochelle & Durango Amd", "Rochelle & Durango")]
    [InlineData("Remington Crossing-Phase 3", "Remington Crossing")]
    [InlineData("Summerlin Village 16 Ladera Phase 1", "Summerlin Village 16 Ladera")]
    [InlineData("Lakes Amd", "Lakes")]
    [InlineData("Estrella Unit 2 Amd", "Estrella")]
    [InlineData("Sun Colony At Summerlin", "Sun Colony At Summerlin")]
    [InlineData("Phlox Gardens", "Phlox Gardens")]
    [InlineData("Phase 1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void An_area_name_drops_amended_and_phase_tails(string? subdivision, string? expected) =>
        Assert.Equal(expected, HomeSort.AreaOf(subdivision));

    // ---------- clusters (complete linkage: no group wider than the chosen size)

    private const double MileInDegreesLat = 1.0 / 69.0;

    /// <summary>A home <paramref name="miles"/> north of a fixed point in Las Vegas, on a line, so distances are easy to reason about.</summary>
    private static HomeCardDto North(int id, double miles, string? area = null, double eastMiles = 0) =>
        Card(id, area, 36.10 + miles * MileInDegreesLat, -115.20 + eastMiles / (69.0 * Math.Cos(36.1 * Math.PI / 180.0)));

    private static double Spread(IEnumerable<HomeCardDto> homes) =>
        homes.SelectMany(a => homes.Select(b => Math.Abs(a.Latitude!.Value - b.Latitude!.Value) / MileInDegreesLat)).DefaultIfEmpty().Max();

    [Theory]
    [InlineData("cluster", "ew", "cluster", "ew")]
    [InlineData("cluster", "asc", "cluster", "ns")]
    [InlineData("ppsf", "desc", "ppsf", "desc")]
    [InlineData("ppsf", "ns", "ppsf", "asc")]
    public void The_new_sorts_have_their_own_directions(string sort, string dir, string expectedSort, string expectedDir) =>
        Assert.Equal((expectedSort, expectedDir), HomeSort.Normalize(sort, dir));

    [Theory]
    [InlineData("tight", "tight", 1.0)]
    [InlineData("WIDE", "wide", 2.0)]
    [InlineData("neighborhood", "neighborhood", 1.5)]
    [InlineData("", "neighborhood", 1.5)]
    [InlineData("huge", "neighborhood", 1.5)]
    [InlineData(null, "neighborhood", 1.5)]
    public void The_cluster_size_is_one_of_three_and_a_neighbourhood_when_unknown(string? size, string expected, double miles)
    {
        Assert.Equal(expected, HomeSort.NormalizeSize(size));
        Assert.Equal(miles, HomeSort.ClusterMiles(size));
    }

    [Fact]
    public void Price_per_square_foot_sorts_by_price_over_size_with_homes_missing_either_last()
    {
        var cards = new List<HomeCardDto>
        {
            Card(1, price: 600000m, sqft: 2000),    // 300
            Card(2, price: 500000m, sqft: 2500),    // 200
            Card(3, price: 900000m, sqft: 3000),    // 300 (ties keep the usual order)
            Card(4, price: 400000m),                // no size
            Card(5, sqft: 2000),                    // no price
            Card(6, price: 400000m, sqft: 50),      // not a believable size
        };

        Assert.Equal([2, 1, 3, 4, 5, 6], Ids(HomeSort.Apply(cards, "ppsf", "asc")));
        Assert.Equal([1, 3, 2, 4, 5, 6], Ids(HomeSort.Apply(cards, "ppsf", "desc")));
    }

    [Fact]
    public void A_chain_of_homes_each_closer_than_the_size_is_not_one_big_cluster()
    {
        // Six homes in a line, 0.6 mile apart: 3 miles end to end. Chaining house to house would make one blob; complete linkage must not.
        var line = Enumerable.Range(0, 6).Select(i => North(i + 1, i * 0.6)).ToList();

        foreach (var size in new[] { "tight", "neighborhood", "wide" })
        {
            var clusters = HomeSort.Complete(line, HomeSort.ClusterMiles(size));
            Assert.True(clusters.Count > 1, size);
            Assert.All(clusters, c => Assert.True(Spread(c) <= HomeSort.ClusterMiles(size) + 1e-6, $"{size}: a cluster is {Spread(c):0.00} miles across"));
            Assert.Equal(6, clusters.Sum(c => c.Count));                                                         // every home is in exactly one
        }
    }

    [Fact]
    public void A_bigger_size_never_makes_more_clusters()
    {
        var homes = new List<HomeCardDto>();
        for (var i = 0; i < 25; i++) homes.Add(North(i + 1, i % 5 * 0.7 + i / 5 * 3.1, null, i / 5 * 1.3));

        var counts = new[] { "tight", "neighborhood", "wide" }.Select(s => HomeSort.Complete(homes, HomeSort.ClusterMiles(s)).Count).ToList();

        Assert.True(counts[0] >= counts[1] && counts[1] >= counts[2], string.Join(", ", counts));
        Assert.True(counts[0] > counts[2]);
    }

    [Fact]
    public void Clusters_are_named_after_the_main_subdivision_with_how_many_others_are_nearby()
    {
        var cards = new List<HomeCardDto>
        {
            North(1, 0.0, "Jade Ridge"), North(2, 0.1, "Jade Ridge"), North(3, 0.2, "Russell Fort Apache"), North(4, 0.3, "Sedona I"),    // 2 others nearby
            North(5, 8.0, "Estrella"), North(6, 8.1, "Estrella"),                                                                          // one subdivision
            North(7, 16.0), North(8, 16.1),                                                                                                // no subdivision known
            North(9, 24.0, "Aspen"), North(10, 24.1, "Birch"),                                                                             // tie: the first alphabetically leads
        };

        var result = HomeSort.Apply(cards, "cluster", "sn", "neighborhood");
        string GroupOf(int id) => result.Single(c => c.Id == id).Group!;

        Assert.Equal("Jade Ridge + 2 nearby", GroupOf(1));
        Assert.Equal("Jade Ridge + 2 nearby", GroupOf(4));
        Assert.Equal("Estrella", GroupOf(5));
        Assert.StartsWith("Near ", GroupOf(7));
        Assert.Equal("Aspen + 1 nearby", GroupOf(9));
    }

    [Fact]
    public void Two_clusters_that_would_share_a_name_are_told_apart()
    {
        var cards = new List<HomeCardDto> { North(1, 0, "Estrella"), North(2, 10, "Estrella"), North(3, 20, "Estrella") };

        var groups = HomeSort.Apply(cards, "cluster", "sn", "tight").Select(c => c.Group).ToList();

        Assert.Equal(["Estrella", "Estrella (2)", "Estrella (3)"], groups);
    }

    [Fact]
    public void Clusters_and_the_homes_in_them_run_along_the_chosen_direction_with_unplaced_homes_last()
    {
        var cards = new List<HomeCardDto>
        {
            Card(9),                                                                  // no position
            North(1, 0.0, "South"), North(2, 0.3, "South"),
            North(3, 10.0, "North"), North(4, 10.3, "North"),
        };

        var ns = HomeSort.Apply(cards, "cluster", "ns", "neighborhood");
        var sn = HomeSort.Apply(cards, "cluster", "sn", "neighborhood");

        Assert.Equal([4, 3, 2, 1, 9], Ids(ns));
        Assert.Equal([1, 2, 3, 4, 9], Ids(sn));
        Assert.Null(ns.Last().Group);
        Assert.All(ns.Take(4), c => Assert.NotNull(c.Group));
    }

    [Fact]
    public void West_to_east_and_east_to_west_order_clusters_by_longitude()
    {
        var cards = new List<HomeCardDto> { North(1, 0, "East", eastMiles: 12), North(2, 0, "West", eastMiles: 0), North(3, 0, "Middle", eastMiles: 6) };

        Assert.Equal([2, 3, 1], Ids(HomeSort.Apply(cards, "cluster", "we", "tight")));
        Assert.Equal([1, 3, 2], Ids(HomeSort.Apply(cards, "cluster", "ew", "tight")));
    }

    [Fact]
    public void No_homes_one_home_and_all_homes_without_positions_are_fine()
    {
        Assert.Empty(HomeSort.Apply([], "cluster", "ns", "tight"));
        Assert.Equal([1], Ids(HomeSort.Apply([North(1, 0, "Solo")], "cluster", "ns", "tight")));
        var unplaced = HomeSort.Apply([Card(1), Card(2)], "cluster", "ns", "tight");
        Assert.Equal([1, 2], Ids(unplaced));
        Assert.All(unplaced, c => Assert.Null(c.Group));
    }

    [Fact]
    public void The_same_homes_always_cluster_the_same_way()
    {
        var homes = Enumerable.Range(0, 20).Select(i => North(i + 1, i * 0.45, i % 3 == 0 ? "A" : "B", i % 4 * 0.5)).ToList();

        var first = HomeSort.Apply(homes, "cluster", "ns", "neighborhood").Select(c => (c.Id, c.Group)).ToList();
        var second = HomeSort.Apply(homes, "cluster", "ns", "neighborhood").Select(c => (c.Id, c.Group)).ToList();

        Assert.Equal(first, second);
    }

    [Fact]
    public void The_subdivision_sort_also_says_which_group_a_home_is_in()
    {
        var result = HomeSort.Apply([Card(1, "Summerlin", 36.2, -115.3), Card(2)], "area", "ns");

        Assert.Equal(["Summerlin", null], result.Select(c => c.Group));
    }
}
