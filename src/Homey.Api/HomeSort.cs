using System.Text.RegularExpressions;
using Homey.Contracts;

namespace Homey.Api;

/// <summary>
/// The sort choices of the homes list. Pure: it only reorders cards, so it is tested directly.
/// area  = homes grouped by subdivision, groups and homes north to south (ns), south to north (sn), west to east (we) or east to west (ew);
/// price, sqft, dom (days on market) = low to high (asc) or high to low (desc). A home with no value goes last, whichever way.
/// No sort asked for (or one that makes no sense) keeps the usual order: ranked homes first, then by score and name.
/// </summary>
public static partial class HomeSort
{
    public const string None = "";
    public static readonly IReadOnlyList<string> Sorts = ["area", "price", "sqft", "dom"];
    public static readonly IReadOnlyList<string> AreaDirections = ["ns", "sn", "we", "ew"];
    public static readonly IReadOnlyList<string> NumberDirections = ["asc", "desc"];

    /// <summary>The sort and direction to use: a known sort with a direction that belongs to it (the first one when it does not), else none.</summary>
    public static (string Sort, string Dir) Normalize(string? sort, string? dir)
    {
        var s = (sort ?? "").Trim().ToLowerInvariant();
        if (!Sorts.Contains(s)) return (None, None);
        var allowed = s == "area" ? AreaDirections : NumberDirections;
        var d = (dir ?? "").Trim().ToLowerInvariant();
        return (s, allowed.Contains(d) ? d : allowed[0]);
    }

    /// <summary>The cards in the asked order. They arrive already in the usual order, which settles every tie (the sort is stable).</summary>
    public static List<HomeCardDto> Apply(List<HomeCardDto> cards, string sort, string dir)
    {
        switch (sort)
        {
            case "price": return ByNumber(cards, c => c.ListPrice, dir);
            case "sqft": return ByNumber(cards, c => c.SquareFeet, dir);
            case "dom": return ByNumber(cards, c => c.DaysOnMarket, dir);
            case "area": return ByArea(cards, dir);
            default: return cards;
        }
    }

    private static List<HomeCardDto> ByNumber<T>(List<HomeCardDto> cards, Func<HomeCardDto, T?> value, string dir) where T : struct, IComparable<T>
    {
        var with = cards.Where(c => value(c) is not null);
        var ordered = dir == "desc" ? with.OrderByDescending(c => value(c)!.Value) : with.OrderBy(c => value(c)!.Value);
        return [.. ordered, .. cards.Where(c => value(c) is null)];
    }

    /// <summary>
    /// Groups by area; the groups run along the chosen direction by where their homes are on average, and the homes inside a group run the same
    /// way. Homes with no area, or no position, come last in a group of their own ("No area yet").
    /// </summary>
    private static List<HomeCardDto> ByArea(List<HomeCardDto> cards, string dir)
    {
        // North is the larger latitude, east the larger longitude.
        Func<HomeCardDto, double?> axis = dir is "we" or "ew" ? c => c.Longitude : c => c.Latitude;
        var descending = dir is "ns" or "ew";

        var groups = cards.GroupBy(c => c.Area ?? "", StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var located = g.Where(c => axis(c) is not null).ToList();
            var middle = located.Count == 0 ? (double?)null : located.Average(c => axis(c)!.Value);
            var inside = g.OrderBy(c => axis(c) is null ? 1 : 0);
            inside = descending ? inside.ThenByDescending(c => axis(c) ?? 0) : inside.ThenBy(c => axis(c) ?? 0);
            return (Name: g.Key, Middle: middle, Homes: inside.ToList());
        }).ToList();

        var real = groups.Where(g => g.Name.Length > 0 && g.Middle is not null);
        var ordered = descending ? real.OrderByDescending(g => g.Middle) : real.OrderBy(g => g.Middle);
        var rest = groups.Where(g => g.Name.Length == 0 || g.Middle is null).OrderBy(g => g.Name.Length == 0 ? 1 : 0).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase);
        return [.. ordered.Concat(rest).SelectMany(g => g.Homes)];
    }

    /// <summary>
    /// The area name from a subdivision: the same place written a few ways is one area ("Rochelle &amp; Durango Amd" and "Rochelle &amp; Durango"),
    /// and the phase or unit is dropped ("Remington Crossing-Phase 3"), so a neighbourhood is not split into many groups of one.
    /// </summary>
    public static string? AreaOf(string? subdivision)
    {
        var text = (subdivision ?? "").Trim();
        string before;
        do
        {
            before = text;
            text = AmendedTail().Replace(text, "");
            text = PhaseTail().Replace(text, "");
            text = text.Trim().TrimEnd('-', ',', ' ');
        } while (text != before);
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"\s+(amd|amended|amd\.)$", RegexOptions.IgnoreCase)]
    private static partial Regex AmendedTail();

    [GeneratedRegex(@"\s*[-–,]?\s*\b(phase|ph|unit|parcel|lot)\.?\s*#?\s*[0-9]{1,3}[a-z]?$", RegexOptions.IgnoreCase)]
    private static partial Regex PhaseTail();
}
