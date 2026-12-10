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
    public static readonly IReadOnlyList<string> Sorts = ["cluster", "area", "price", "ppsf", "sqft", "dom"];
    public static readonly IReadOnlyList<string> Sizes = ["tight", "neighborhood", "wide"];
    public static readonly IReadOnlyList<string> AreaDirections = ["ns", "sn", "we", "ew"];
    public static readonly IReadOnlyList<string> NumberDirections = ["asc", "desc"];

    /// <summary>The sort and direction to use: a known sort with a direction that belongs to it (the first one when it does not), else none.</summary>
    public static (string Sort, string Dir) Normalize(string? sort, string? dir)
    {
        var s = (sort ?? "").Trim().ToLowerInvariant();
        if (!Sorts.Contains(s)) return (None, None);
        var allowed = s is "area" or "cluster" ? AreaDirections : NumberDirections;
        var d = (dir ?? "").Trim().ToLowerInvariant();
        return (s, allowed.Contains(d) ? d : allowed[0]);
    }

    /// <summary>How wide a cluster may be: tight 1 mile across, neighborhood 1.5, wide 2. Anything else is a neighborhood.</summary>
    public static string NormalizeSize(string? size) => Sizes.Contains((size ?? "").Trim().ToLowerInvariant()) ? size!.Trim().ToLowerInvariant() : "neighborhood";

    public static double ClusterMiles(string? size) => NormalizeSize(size) switch { "tight" => 1.0, "wide" => 2.0, _ => 1.5 };

    /// <summary>
    /// The cards in the asked order. They arrive already in the usual order, which settles every tie (the sort is stable). Sorts that group the list
    /// (area, cluster) also say which group each card is in (<see cref="HomeCardDto.Group"/>), so the page can put a heading above each.
    /// </summary>
    public static List<HomeCardDto> Apply(List<HomeCardDto> cards, string sort, string dir, string? size = null)
    {
        switch (sort)
        {
            case "cluster": return ByCluster(cards, dir, ClusterMiles(size));
            case "ppsf": return ByNumber(cards, c => c.ListPrice is { } p && c.SquareFeet is { } sq && p > 0 && sq >= 100 ? p / sq : (decimal?)null, dir);
            case "price": return ByNumber(cards, c => c.ListPrice, dir);
            case "sqft": return ByNumber(cards, c => c.SquareFeet, dir);
            case "dom": return ByNumber(cards, c => c.DaysOnMarket, dir);
            case "area": return [.. ByArea(cards, dir).Select(c => c with { Group = c.Area })];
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
    /// Clusters by place: homes are merged, closest first, until a group would be wider than <paramref name="miles"/> from its two farthest homes
    /// ("complete linkage"). Groups stay compact and the answer is the same every time, unlike chaining house to house (one big blob) or fixed grid cells
    /// (neighbourhoods cut in half). Each group is named after its main subdivision ("Jade Ridge + 2 nearby"). Groups, and homes inside a group, run along
    /// the chosen direction; homes with no position come last as "No location yet" (a null group).
    /// </summary>
    private static List<HomeCardDto> ByCluster(List<HomeCardDto> cards, string dir, double miles)
    {
        var located = cards.Where(c => c.Latitude is not null && c.Longitude is not null).ToList();
        var clusters = Complete(located, miles);
        var names = Names(clusters);

        Func<HomeCardDto, double> axis = dir is "we" or "ew" ? c => c.Longitude!.Value : c => c.Latitude!.Value;
        var descending = dir is "ns" or "ew";
        var ordered = clusters.Select((members, i) => (Name: names[i], Middle: members.Average(axis), Homes: descending ? members.OrderByDescending(axis).ToList() : members.OrderBy(axis).ToList()));
        ordered = descending ? ordered.OrderByDescending(g => g.Middle) : ordered.OrderBy(g => g.Middle);

        return [.. ordered.SelectMany(g => g.Homes.Select(h => h with { Group = g.Name })), .. cards.Where(c => c.Latitude is null || c.Longitude is null).Select(c => c with { Group = null })];
    }

    /// <summary>Complete-linkage clusters of homes: the farthest two homes in a group are never more than <paramref name="miles"/> apart.</summary>
    public static List<List<HomeCardDto>> Complete(List<HomeCardDto> homes, double miles)
    {
        var n = homes.Count;
        var groups = Enumerable.Range(0, n).Select(i => new List<int> { i }).ToList();
        var d = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++) d[i, j] = d[j, i] = Miles(homes[i].Latitude!.Value, homes[i].Longitude!.Value, homes[j].Latitude!.Value, homes[j].Longitude!.Value);

        // Cluster-to-cluster distance is the farthest pair; merging two clusters takes the larger of their distances to every other one.
        var alive = Enumerable.Range(0, n).ToList();
        while (alive.Count > 1)
        {
            var (best, a, b) = (double.MaxValue, -1, -1);
            for (var x = 0; x < alive.Count; x++)
                for (var y = x + 1; y < alive.Count; y++)
                    if (d[alive[x], alive[y]] < best) (best, a, b) = (d[alive[x], alive[y]], alive[x], alive[y]);
            if (a < 0 || best > miles) break;
            foreach (var k in alive) if (k != a && k != b) d[a, k] = d[k, a] = Math.Max(d[a, k], d[b, k]);
            groups[a].AddRange(groups[b]);
            alive.Remove(b);
        }
        return [.. alive.Select(i => groups[i].OrderBy(x => x).Select(x => homes[x]).ToList())];
    }

    /// <summary>"Main subdivision + N nearby" (N = how many other subdivisions are in the group); the main one is the most common, then the first alphabetically.</summary>
    private static List<string> Names(List<List<HomeCardDto>> clusters)
    {
        var names = new List<string>();
        foreach (var members in clusters)
        {
            var areas = members.Where(m => !string.IsNullOrWhiteSpace(m.Area)).GroupBy(m => m.Area!, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            var name = areas.Count == 0 ? "Near " + (members[0].Address ?? members[0].DisplayName)
                : areas.Count == 1 ? areas[0].Key : $"{areas[0].Key} + {areas.Count - 1} nearby";
            // Two groups can end up with the same name: tell them apart so a heading never covers two groups.
            var unique = name;
            for (var n = 2; names.Contains(unique, StringComparer.OrdinalIgnoreCase); n++) unique = $"{name} ({n})";
            names.Add(unique);
        }
        return names;
    }

    private static double Miles(double lat1, double lon1, double lat2, double lon2)
    {
        const double EarthMiles = 3958.8;
        double Rad(double d) => d * Math.PI / 180.0;
        var h = Math.Pow(Math.Sin(Rad(lat2 - lat1) / 2), 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(Rad(lon2 - lon1) / 2), 2);
        return 2 * EarthMiles * Math.Asin(Math.Sqrt(h));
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
