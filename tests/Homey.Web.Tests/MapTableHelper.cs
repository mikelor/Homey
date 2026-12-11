using System.Text.RegularExpressions;

namespace Homey.Web.Tests;

/// <summary>Reads the table under the map out of a page: one entry per home, with its pin number, id and the seven cells in column order.</summary>
static class MapTable
{
    public static readonly string[] Headings = ["MLS #", "Nickname", "Address", "Price", "HOA", "Square footage", "Price per sq ft"];

    public sealed record Row(int N, int Id, string Nickname, string Mls, string Address, string Price, string Hoa, string SquareFeet, string PerSqFt);

    public static List<Row> Rows(string html)
    {
        var rows = new List<Row>();
        foreach (Match tr in Regex.Matches(html, "<tr data-n=\"(\\d+)\" data-id=\"(\\d+)\">(.*?)</tr>", RegexOptions.Singleline))
        {
            var cells = Regex.Matches(tr.Groups[3].Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline).Select(c => c.Groups[1].Value).ToList();
            string Text(string cell) => System.Net.WebUtility.HtmlDecode(Regex.Replace(cell, "<[^>]+>", " ")).Trim();
            var nameLinks = Regex.Matches(cells[1], "<a href=\"/(?:home|onehome)/\\d+\"[^>]*>(.*?)</a>").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
            var mls = Regex.Match(cells[0], "</span>\\s*(.*?)\\s*</div>", RegexOptions.Singleline).Groups[1].Value.Trim();      // the pin's numbered badge comes first in this cell
            rows.Add(new Row(int.Parse(tr.Groups[1].Value), int.Parse(tr.Groups[2].Value), nameLinks.Last(), mls, Text(cells[2]), Text(cells[3]), Text(cells[4]), Text(cells[5]), Text(cells[6])));
        }
        return rows;
    }

    public static List<string> Headers(string html) =>
        Regex.Matches(Regex.Match(html, "<thead>(.*?)</thead>", RegexOptions.Singleline).Value, "<th scope=\"col\"[^>]*>(.*?)</th>").Select(m => m.Groups[1].Value).ToList();

    public static List<string> GroupHeadings(string html) =>
        Regex.Matches(html, "<tr class=\"group-head\"><th colspan=\"7\" scope=\"colgroup\">(.*?)</th></tr>").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
}
