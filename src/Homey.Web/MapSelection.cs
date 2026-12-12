using System.Globalization;
using System.Text;
using Homey.Contracts;

namespace Homey.Web;

/// <summary>
/// Which homes the map page shows and in what order, shared by the page and its CSV export so the two can never disagree: the homes of the chosen
/// chip (in the list's order), cut down to the ones that were ticked when there is a selection, and the ones with a position are the pins (numbered 1, 2, 3...).
/// </summary>
public static class MapSelection
{
    public const int MaxSelected = 200;

    /// <summary>The chips the map can show, plus "current" (every live home). Anything else is "current".</summary>
    public static readonly IReadOnlyDictionary<string, string> Views = new Dictionary<string, string>
    {
        ["current"] = "All live homes", ["active"] = "Active", ["review"] = "Review", ["tour"] = "Tour",
        ["toured"] = "Toured", ["passed"] = "Passed", ["all"] = "Every home",
    };

    public static string View(string? view) => view is not null && Views.ContainsKey(view) ? view : "current";

    /// <summary>"3,1,x,-2" gives {3, 1}: positive whole numbers only, at most <see cref="MaxSelected"/>. Null when nothing was asked for.</summary>
    public static HashSet<int>? ParseIds(string? ids) =>
        string.IsNullOrWhiteSpace(ids) ? null
        : ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(MaxSelected)
            .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0).ToHashSet();

    /// <summary>No sort in the address is the default, clusters north to south, as on the list; "by=" with nothing after it is the usual order.</summary>
    public static (string? Sort, string? Dir) ParseSort(string? by)
    {
        var parts = (by ?? "cluster:ns").Split(':', 2);
        return (parts[0], parts.Length > 1 ? parts[1] : null);
    }

    public static List<HomeCardDto> Apply(IEnumerable<HomeCardDto> homes, HashSet<int>? selected) =>
        [.. selected is null ? homes : homes.Where(h => selected.Contains(h.Id))];

    public static List<HomeCardDto> OnTheMap(IEnumerable<HomeCardDto> homes) => [.. homes.Where(h => h.Latitude is not null && h.Longitude is not null)];

    public static readonly string[] CsvHeadings = ["MLS #", "Nickname", "Address", "Price", "HOA per month", "Square footage", "Price per sq ft", "Map #", "Stage", "Group"];

    /// <summary>
    /// The table as CSV, in the table's column order, then the pin number, the stage and the group. Numbers are plain numbers (no $ or commas) so a spreadsheet can
    /// add them up; cells that start like a formula are neutralized. Starts with a byte order mark so Excel reads the characters correctly.
    /// </summary>
    public static byte[] Csv(IReadOnlyList<HomeCardDto> onTheMap)
    {
        var sb = new StringBuilder(string.Join(',', CsvHeadings)).Append("\r\n");
        for (var i = 0; i < onTheMap.Count; i++)
        {
            var h = onTheMap[i];
            var perFoot = h.ListPrice is { } p && p > 0 && h.SquareFeet is { } sq && sq >= 100 ? decimal.Round(p / sq, 0) : (decimal?)null;
            sb.AppendJoin(',',
                Cell(h.MlsNumber), Cell(string.IsNullOrWhiteSpace(h.Nickname) ? null : h.Nickname), Cell(h.Address), Cell(Number(h.ListPrice)),
                Cell(Number(h.HoaMonthly is > 0 ? h.HoaMonthly : null)), Cell(h.SquareFeet is > 0 ? h.SquareFeet.Value.ToString(CultureInfo.InvariantCulture) : null),
                Cell(Number(perFoot)), Cell((i + 1).ToString(CultureInfo.InvariantCulture)), Cell(h.Stage), Cell(h.Group)).Append("\r\n");
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static string? Number(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if ("=+-@\t\r".Contains(value[0])) value = "'" + value;        // a spreadsheet would run it as a formula
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
