using System.Globalization;
using Homey.Contracts;

namespace Homey.Web;

/// <summary>One dot on the price chart: the moment the list price became this amount.</summary>
public sealed record ChartPoint(double X, double Y, DateTimeOffset At, decimal Price, decimal? Change, string? Availability);

/// <summary>Everything the chart page needs to draw an SVG, already scaled. No drawing logic lives in the page.</summary>
public sealed record PriceChartModel(
    int Width, int Height, string Path, IReadOnlyList<ChartPoint> Points,
    decimal Min, decimal Max, double MinY, double MaxY, DateTimeOffset First, DateTimeOffset Last, double PlotLeft, double PlotRight, double PlotBottom)
{
    public string Summary => $"Price history from {First:MMM d} to {Last:MMM d}: {Points.Count} price {(Points.Count == 1 ? "point" : "points")}, between {Min:C0} and {Max:C0}.";
}

/// <summary>
/// Turns a home's price history into a step chart. A list price holds until it changes, so the line runs level and then drops or
/// climbs straight at the moment of the change (not a slanted line between two readings). Readings with no price are skipped and
/// repeats of the same price collapse into one point, so every dot is a real change.
/// </summary>
public static class PriceChart
{
    private const double Top = 12, Right = 10, Left = 56, Bottom = 24;

    public static PriceChartModel? Build(IReadOnlyList<PricePointDto> history, DateTimeOffset now, int width = 320, int height = 150)
    {
        var changes = new List<(DateTimeOffset At, decimal Price, decimal? Change, string? Availability)>();
        foreach (var point in history.Where(p => p.Price is not null).OrderBy(p => p.At))
        {
            var price = point.Price!.Value;
            if (changes.Count > 0 && changes[^1].Price == price) continue;
            changes.Add((point.At, price, changes.Count == 0 ? null : price - changes[^1].Price, point.Availability));
        }
        if (changes.Count < 2) return null; // one price is a number, not a chart

        var min = changes.Min(c => c.Price);
        var max = changes.Max(c => c.Price);
        var start = changes[0].At;
        var end = changes[^1].At < now ? now : changes[^1].At;
        var span = (end - start).TotalSeconds;

        double plotLeft = Left, plotRight = width - Right, plotTop = Top, plotBottom = height - Bottom;
        double X(DateTimeOffset at, int index) => span <= 0
            ? plotLeft + index * (plotRight - plotLeft) / (changes.Count - 1)
            : plotLeft + (at - start).TotalSeconds / span * (plotRight - plotLeft);
        double Y(decimal price) => max == min ? (plotTop + plotBottom) / 2 : plotBottom - (double)((price - min) / (max - min)) * (plotBottom - plotTop);

        var points = changes.Select((c, i) => new ChartPoint(X(c.At, i), Y(c.Price), c.At, c.Price, c.Change, c.Availability)).ToList();

        // Step-after path: level to the next change's time, then straight up or down.
        var path = new System.Text.StringBuilder();
        path.Append(CultureInfo.InvariantCulture, $"M{points[0].X:0.#},{points[0].Y:0.#}");
        for (var i = 1; i < points.Count; i++)
            path.Append(CultureInfo.InvariantCulture, $" H{points[i].X:0.#} V{points[i].Y:0.#}");
        path.Append(CultureInfo.InvariantCulture, $" H{plotRight:0.#}"); // the current price carries on to today

        return new PriceChartModel(width, height, path.ToString(), points, min, max, Y(min), Y(max), start, end, plotLeft, plotRight, plotBottom);
    }
}
