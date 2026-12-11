using System.Globalization;

namespace Homey.Web;

/// <summary>Plain-words formatting for the pages. Pure, so it is tested directly.</summary>
public static class Format
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static string Money(decimal? value) => value is { } v ? "$" + decimal.Round(v, 0).ToString("N0", Us) : "-";

    /// <summary>"4 bd · 3 ba · 2,262 sq ft" (and "built 1998" when given): whatever is known, in that order; empty when nothing is.</summary>
    public static string Facts(decimal? beds, decimal? baths, int? squareFeet, int? yearBuilt = null)
    {
        var parts = new List<string>();
        if (beds is { } bd) parts.Add($"{bd.ToString("0.#", Us)} bd");
        if (baths is { } ba) parts.Add($"{ba.ToString("0.#", Us)} ba");
        if (squareFeet is { } sq) parts.Add($"{sq.ToString("N0", Us)} sq ft");
        if (yearBuilt is { } year) parts.Add($"built {year}");
        return string.Join(" · ", parts);
    }

    /// <summary>"$480k" / "$1.2m": a price in few characters, for a group heading.</summary>
    public static string MoneyShort(decimal price) =>
        price >= 1_000_000m ? "$" + (price / 1_000_000m).ToString("0.##", Us) + "m" : "$" + decimal.Round(price / 1000m, 0).ToString("N0", Us) + "k";

    /// <summary>"$480k to $612k", or one price when they are the same; empty when no home has a price.</summary>
    public static string PriceRange(IEnumerable<decimal?> prices)
    {
        var known = prices.Where(p => p is > 0).Select(p => p!.Value).ToList();
        if (known.Count == 0) return "";
        var (low, high) = (MoneyShort(known.Min()), MoneyShort(known.Max()));
        return low == high ? low : $"{low} to {high}";
    }

    /// <summary>"$251/sq ft": the list price over the living area. Empty when either is missing or the area is not a real size.</summary>
    public static string PerSquareFoot(decimal? price, int? squareFeet) => PricePerSqFt(price, squareFeet) is { Length: > 0 } text ? text + "/sq ft" : "";

    /// <summary>"$251": the list price over the living area, for a table column that says "per sq ft" in its heading. Empty when either is missing.</summary>
    public static string PricePerSqFt(decimal? price, int? squareFeet) =>
        price is { } p && p > 0 && squareFeet is { } sq && sq >= 100 ? "$" + decimal.Round(p / sq, 0).ToString("N0", Us) : "";

    /// <summary>"13 days on market", "1 day on market", "new today"; empty when the list day is not known.</summary>
    public static string DaysOnMarket(int? days, IReadOnlyList<int>? parts = null)
    {
        var text = days switch
        {
            null => "",
            0 => "listed today",
            1 => "1 day on market",
            var d => $"{d.Value.ToString("N0", Us)} days on market",
        };
        // A relisted home: the sum, then what it is the sum of ("100 days on market (99 + 1)").
        return text.Length > 0 && parts is { Count: > 1 } ? $"{text} ({string.Join(" + ", parts)})" : text;
    }

    public static string MoneyPerMonth(decimal? value) => value is { } v ? Money(v) + "/mo" : "-";

    public static string Score(decimal? score) => score is { } s ? decimal.Round(s, 0).ToString("0", Us) : "-";

    public static string Stage(string snake) => snake switch
    {
        "new_candidate" => "New candidate",
        "needs_review" => "Needs review",
        "passed" => "Passed",
        "want_to_tour" => "Want to tour",
        "toured_candidate" => "Toured, in the running",
        "toured_discarded" => "Toured, discarded",
        "want_to_offer" => "Want to offer",
        "offered" => "Offered",
        "under_contract" => "Under contract",
        "closed" => "Closed",
        "lost" => "Lost",
        _ => snake.Replace('_', ' '),
    };

    public static string Availability(string? snake) => snake switch
    {
        null => "",
        "active" => "Active",
        "coming_soon" => "Coming soon",
        "active_under_contract" => "Under contract",
        "pending" => "Pending",
        "hold" => "On hold",
        "closed" => "Sold",
        "canceled" => "Canceled",
        "expired" => "Expired",
        "withdrawn" => "Withdrawn",
        "deleted" => "Removed",
        _ => snake.Replace('_', ' '),
    };

    /// <summary>True for availability states a buyer should notice (the home may be gone).</summary>
    public static bool IsWarning(string? availability) =>
        availability is "pending" or "active_under_contract" or "hold" or "closed" or "canceled" or "expired" or "withdrawn" or "deleted";

    public static string Frequency(string snake) => snake switch
    {
        "monthly" => "per month",
        "quarterly" => "per quarter",
        "semiannual" => "every 6 months",
        "annual" => "per year",
        "one_time" => "one time",
        _ => snake.Replace('_', ' '),
    };

    public static string Reason(string snake) => snake switch
    {
        "hoa_fees" => "HOA or fees",
        "outside_lot" => "Outside or lot",
        "no_longer_available" => "No longer available",
        "partner_or_agent_suggestion" => "Partner or agent suggestion",
        "imported_unspecified" => "Imported, reason not recorded",
        _ => char.ToUpperInvariant(snake[0]) + snake[1..].Replace('_', ' '),
    };

    public static string TaxSource(string snake) => snake switch
    {
        "override" => "your figure",
        "listing" => "from the listing",
        "estimated" => "estimated from your tax rate",
        _ => "unknown",
    };

    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var d = now - at;
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalMinutes < 2) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} minutes ago";
        if (d.TotalHours < 2) return "1 hour ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} hours ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 14) return $"{(int)d.TotalDays} days ago";
        return at.ToString("MMM d", Us);
    }

    public static string DayHeading(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone).Date;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (local == today) return "Today";
        if (local == today.AddDays(-1)) return "Yesterday";
        return local.ToString("dddd, MMM d", Us);
    }

    /// <summary>Percent as typed in a form ("6.5") to the fraction the Api stores (0.065). Blank is null.</summary>
    public static decimal? PercentToFraction(string? text) =>
        TryDecimal(text, out var v) ? v / 100m : null;

    public static string FractionToPercent(decimal? fraction) =>
        fraction is { } f ? (f * 100m).ToString("0.###", CultureInfo.InvariantCulture) : "";

    public static decimal? ParseDecimal(string? text) => TryDecimal(text, out var v) ? v : null;

    public static int? ParseInt(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static bool TryDecimal(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cleaned = text.Trim().Replace("$", "").Replace("%", "").Replace(",", "");
        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Points for a small SVG line of the price history, scaled into the given box. Empty when there is nothing to draw.</summary>
    public static string SparklinePoints(IReadOnlyList<decimal> prices, int width, int height, int pad = 4)
    {
        if (prices.Count < 2) return "";
        var min = prices.Min();
        var max = prices.Max();
        var range = max - min;
        var step = (width - 2 * pad) / (double)(prices.Count - 1);
        return string.Join(" ", prices.Select((p, i) =>
        {
            var x = pad + i * step;
            var y = range == 0 ? height / 2.0 : height - pad - (double)((p - min) / range) * (height - 2 * pad);
            return $"{x.ToString("0.#", CultureInfo.InvariantCulture)},{y.ToString("0.#", CultureInfo.InvariantCulture)}";
        }));
    }
}

/// <summary>Names shared by sign-in and the Api client.</summary>
public static class Auth
{
    public const string MemberIdClaim = "homey:member";
    public const string Scheme = "HomeyCookie";
    /// <summary>A short-lived cookie that holds who Google said someone is, only until we decide whether to let them in.</summary>
    public const string ExternalScheme = "HomeyExternal";
}
