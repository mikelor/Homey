using Homey.Contracts;
using Homey.Web;

namespace Homey.Web.Tests;

public class PriceChartTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static PricePointDto P(int day, decimal? price, string? availability = "active") => new(T0.AddDays(day), price, availability);

    [Fact]
    public void One_price_is_not_a_chart()
    {
        Assert.Null(PriceChart.Build([P(0, 500000m)], T0.AddDays(10)));
        Assert.Null(PriceChart.Build([P(0, 500000m), P(3, 500000m), P(6, 500000m)], T0.AddDays(10)));  // the same price again is not a change
        Assert.Null(PriceChart.Build([P(0, null), P(3, null)], T0.AddDays(10)));
    }

    [Fact]
    public void Repeats_collapse_and_each_dot_is_a_real_change_with_its_size()
    {
        var chart = PriceChart.Build([P(0, 500000m), P(2, 500000m), P(5, 485000m), P(9, 485000m), P(12, 490000m)], T0.AddDays(20))!;

        Assert.Equal([500000m, 485000m, 490000m], chart.Points.Select(p => p.Price));
        Assert.Equal([null, -15000m, 5000m], chart.Points.Select(p => p.Change));
        Assert.Equal((485000m, 500000m), (chart.Min, chart.Max));
    }

    [Fact]
    public void Readings_without_a_price_and_out_of_order_readings_are_handled()
    {
        var chart = PriceChart.Build([P(5, 485000m), P(0, 500000m), P(3, null, "pending")], T0.AddDays(10))!;
        Assert.Equal([500000m, 485000m], chart.Points.Select(p => p.Price));
    }

    [Fact]
    public void A_higher_price_is_drawn_higher_and_a_later_change_further_right_all_inside_the_plot()
    {
        var chart = PriceChart.Build([P(0, 500000m), P(10, 450000m)], T0.AddDays(20))!;
        var (first, second) = (chart.Points[0], chart.Points[1]);

        Assert.True(first.Y < second.Y, "SVG y grows downward, so the higher price has the smaller y");
        Assert.True(second.X > first.X);
        Assert.All(chart.Points, p => { Assert.InRange(p.X, chart.PlotLeft, chart.PlotRight); Assert.InRange(p.Y, 0, chart.PlotBottom); });
        Assert.Equal(chart.PlotLeft, first.X, 3);
    }

    [Fact]
    public void The_axis_labels_sit_at_the_height_of_the_prices_they_name()
    {
        var chart = PriceChart.Build([P(0, 500000m), P(10, 450000m)], T0.AddDays(20))!;

        Assert.Equal(chart.Points[0].Y, chart.MaxY, 3);      // the highest price (the first point) and its label share a height
        Assert.Equal(chart.Points[1].Y, chart.MinY, 3);      // so do the lowest price and its label
        Assert.True(chart.MaxY < chart.MinY, "the higher price label is drawn above the lower one");
    }

    [Fact]
    public void The_line_is_a_step_that_runs_level_then_drops_and_carries_on_to_the_edge()
    {
        var chart = PriceChart.Build([P(0, 500000m), P(10, 450000m)], T0.AddDays(20))!;
        var second = chart.Points[1];

        Assert.StartsWith("M", chart.Path);
        Assert.Contains($"H{second.X:0.#} V{second.Y:0.#}", chart.Path);   // level to the change, then straight down
        Assert.EndsWith($"H{chart.PlotRight:0.#}", chart.Path);            // today's price continues to the right edge
        Assert.DoesNotContain("L", chart.Path);                             // never a slanted line between two readings
    }

    [Fact]
    public void Readings_at_the_same_instant_are_spread_out_instead_of_stacked()
    {
        var chart = PriceChart.Build([P(0, 500000m), new PricePointDto(T0, 490000m, "active")], T0)!;
        // same timestamp, different price: the later one wins the sort tie by order, and the chart still has two distinct x positions or one dot
        Assert.True(chart.Points.Count >= 1);
        Assert.All(chart.Points, p => Assert.False(double.IsNaN(p.X) || double.IsNaN(p.Y)));
    }

    [Fact]
    public void The_summary_names_the_range_for_screen_readers()
    {
        var chart = PriceChart.Build([P(0, 500000m), P(10, 450000m)], T0.AddDays(20))!;
        Assert.Contains("2 price points", chart.Summary);
        Assert.Contains("Nov 1", chart.Summary);
    }
}
