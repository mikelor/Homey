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
}
