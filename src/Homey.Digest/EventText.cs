using System.Globalization;
using Homey.Data;

namespace Homey.Digest;

/// <summary>Plain-words text for a change event. Shared by the digest and the web pages so they never disagree.</summary>
public static class EventText
{
    public static string Describe(ChangeEventKind kind, string? oldValue, string? newValue)
    {
        switch (kind)
        {
            case ChangeEventKind.PriceChange when TryPrices(oldValue, newValue, out var before, out var after):
                var change = after - before;
                var pct = before == 0 ? 0 : change / before * 100m;
                var sign = change < 0 ? "-" : "+";
                return $"Price {(change < 0 ? "dropped" : "rose")} from {Money(before)} to {Money(after)} " +
                       $"({sign}{Money(Math.Abs(change))}, {sign}{Math.Abs(pct).ToString("0.0", CultureInfo.InvariantCulture)}%)";
            case ChangeEventKind.PriceChange:
                return "Price changed";
            case ChangeEventKind.AvailabilityChange:
                return newValue switch
                {
                    "pending" => "Now pending",
                    "active_under_contract" => "Now under contract",
                    "closed" => "Sold (closed)",
                    "canceled" => "Listing canceled",
                    "expired" => "Listing expired",
                    "withdrawn" => "Listing withdrawn",
                    "deleted" => "Listing removed",
                    "hold" => "On hold",
                    "active" => "Active again",
                    "coming_soon" => "Coming soon",
                    _ => $"Status changed to {newValue}",
                };
            case ChangeEventKind.Relisted: return DescribeRelist(oldValue, newValue);
            case ChangeEventKind.BackOnMarket: return "Back on the market";
            case ChangeEventKind.Favorited: return "New favorite on OneHome";
            case ChangeEventKind.Unfavorited: return "No longer a OneHome favorite";
            case ChangeEventKind.NewListing: return "New listing";
            default: return kind.ToString();
        }
    }


    /// <summary>
    /// "Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days." The old value carries "old MLS|how it ended|days".
    /// </summary>
    public static string DescribeRelist(string? oldValue, string? newValue)
    {
        var parts = (oldValue ?? "").Split('|');
        var oldMls = parts.Length > 0 ? parts[0] : "";
        var how = parts.Length > 1 ? parts[1] switch
        {
            "withdrawn" => "withdrawn", "expired" => "expired", "canceled" => "canceled", "closed" => "sold", "deleted" => "removed", _ => "taken off the market",
        } : "taken off the market";
        var after = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var days) ? $" after {days} {(days == 1 ? "day" : "days")}" : "";
        return $"Relisted under MLS {newValue}; the old listing, MLS {oldMls}, was {how}{after}";
    }

    public static bool TryPrices(string? oldValue, string? newValue, out decimal before, out decimal after)
    {
        before = after = 0;
        return decimal.TryParse(oldValue, NumberStyles.Number, CultureInfo.InvariantCulture, out before)
            && decimal.TryParse(newValue, NumberStyles.Number, CultureInfo.InvariantCulture, out after);
    }

    private static string Money(decimal d) => "$" + decimal.Round(d, 0).ToString("N0", CultureInfo.InvariantCulture);
}
