using System.Net;
using System.Text;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class MapSelectionTests
{
    [Theory]
    [InlineData("3,1", new[] { 3, 1 })]
    [InlineData(" 3 , 1 ,", new[] { 3, 1 })]
    [InlineData("3,x,-2,0,1e3,4.5,7", new[] { 3, 7 })]
    [InlineData("abc", new int[0])]
    public void The_ids_are_positive_whole_numbers_only(string text, int[] expected) => Assert.Equal(expected.Order(), MapSelection.ParseIds(text)!.Order());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void No_ids_means_no_selection(string? text) => Assert.Null(MapSelection.ParseIds(text));

    [Fact]
    public void At_most_two_hundred_ids_are_taken() => Assert.Equal(200, MapSelection.ParseIds(string.Join(",", Enumerable.Range(1, 5000)))!.Count);

    [Theory]
    [InlineData("review", "review")]
    [InlineData("all", "all")]
    [InlineData("current", "current")]
    [InlineData("bogus", "current")]
    [InlineData(null, "current")]
    public void Only_known_chips_are_used(string? view, string expected) => Assert.Equal(expected, MapSelection.View(view));

    [Theory]
    [InlineData("price:desc", "price", "desc")]
    [InlineData("cluster", "cluster", null)]
    [InlineData("", "", null)]
    [InlineData(null, "cluster", "ns")]                       // nothing in the address: the default, clusters north to south
    public void The_sort_is_split_into_sort_and_direction(string? by, string sort, string? dir) => Assert.Equal((sort, dir), MapSelection.ParseSort(by));
}

public class MapCsvTests
{
    private static HomeCardDto Home(int id, string name, double? lat = 36.1) =>
        Site.Card(id, name, stage: "needs_review") with
        {
            Nickname = name, MlsNumber = "28" + id.ToString("D5"), Address = $"{id} Main Street, Las Vegas", ListPrice = 600000m, HoaMonthly = 110m, SquareFeet = 2400,
            Latitude = lat, Longitude = lat is null ? null : -115.1, Group = "Jade Ridge + 1 nearby",
        };

    private static string Text(byte[] csv) => Encoding.UTF8.GetString(csv, 3, csv.Length - 3);       // after the byte order mark

    [Fact]
    public void The_csv_starts_with_a_byte_order_mark_and_the_headings_in_the_tables_column_order_then_the_extras()
    {
        var csv = MapSelection.Csv([]);

        Assert.Equal([0xEF, 0xBB, 0xBF], csv.Take(3));
        Assert.Equal("MLS #,Nickname,Address,Price,HOA per month,Square footage,Price per sq ft,Map #,Stage,Group\r\n", Text(csv));
    }

    [Fact]
    public void Each_home_is_a_row_with_plain_numbers_the_pins_number_the_stage_and_the_group()
    {
        var csv = Text(MapSelection.Csv([Home(1, "Pink Spa"), Home(2, "Blue Door")]));

        Assert.Equal(
            ["MLS #,Nickname,Address,Price,HOA per month,Square footage,Price per sq ft,Map #,Stage,Group",
             "2800001,Pink Spa,\"1 Main Street, Las Vegas\",600000,110,2400,250,1,needs_review,Jade Ridge + 1 nearby",
             "2800002,Blue Door,\"2 Main Street, Las Vegas\",600000,110,2400,250,2,needs_review,Jade Ridge + 1 nearby", ""],
            csv.Split("\r\n"));
    }

    [Fact]
    public void Unknown_values_are_empty_and_a_price_per_foot_needs_a_real_size()
    {
        var home = Home(1, "X") with { Nickname = null, HoaMonthly = null, SquareFeet = null, Group = null, ListPrice = null };
        var tiny = Home(2, "Y") with { SquareFeet = 50, HoaMonthly = 0m };

        var rows = Text(MapSelection.Csv([home, tiny])).Split("\r\n");

        Assert.Equal("2800001,,\"1 Main Street, Las Vegas\",,,,,1,needs_review,", rows[1]);
        Assert.Equal("2800002,Y,\"2 Main Street, Las Vegas\",600000,,50,,2,needs_review,Jade Ridge + 1 nearby", rows[2]);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")", "\"'=HYPERLINK(\"\"http://x\"\")\"")]
    [InlineData("+1", "'+1")]
    [InlineData("-2", "'-2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void A_cell_that_would_run_as_a_formula_is_defused(string nickname, string expectedCell)
    {
        var row = Text(MapSelection.Csv([Home(1, "A") with { Nickname = nickname }])).Split("\r\n")[1];

        Assert.StartsWith("2800001," + expectedCell + ",", row);
    }

    [Fact]
    public void Quotes_commas_and_line_breaks_in_a_cell_are_quoted()
    {
        var csv = Text(MapSelection.Csv([Home(1, "A") with { Nickname = "The \"big\" one, really", Address = "1 Main\nSt" }]));

        Assert.Contains("\"The \"\"big\"\" one, really\",\"1 Main\nSt\"", csv);
    }

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(params HomeCardDto[] homes)
    {
        var api = new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), "review") };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    [Fact]
    public async Task The_csv_link_serves_the_same_homes_as_the_table_with_the_file_headers_a_spreadsheet_wants()
    {
        var (factory, client, api) = await SignedInAsync(Home(1, "On Map"), Home(2, "No Position", lat: null), Home(3, "Also On Map"));
        using var _f = factory;

        var response = await client.GetAsync("/map.csv?view=review&by=price%3Adesc&size=tight");
        var csv = Text(await response.Content.ReadAsByteArrayAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("homey-map.csv", response.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal(["2800001", "2800003"], csv.Split("\r\n").Skip(1).Where(l => l.Length > 0).Select(l => l.Split(',')[0]));      // the home with no position is not in the table, so not here
        Assert.Equal(("price", "desc"), api.SortCalls.Last());
        Assert.Equal("tight", api.SizeCalls.Last());
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "review");
    }

    [Fact]
    public async Task A_selection_limits_the_csv_to_the_ticked_homes_and_an_unknown_chip_is_the_live_homes()
    {
        var (factory, client, api) = await SignedInAsync(Home(1, "One"), Home(2, "Two"), Home(3, "Three"));
        using var _f = factory;

        var csv = Text(await (await client.GetAsync("/map.csv?view=bogus&ids=3,1,x")).Content.ReadAsByteArrayAsync());

        Assert.Equal(["2800001", "2800003"], csv.Split("\r\n").Skip(1).Where(l => l.Length > 0).Select(l => l.Split(',')[0]));
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "current");
    }

    [Fact]
    public async Task Someone_who_is_not_signed_in_gets_no_csv()
    {
        var (factory, _, _) = await SignedInAsync(Home(1, "One"));
        using var _f = factory;
        var stranger = Site.Client(factory);

        var response = await stranger.GetAsync("/map.csv");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/signin", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_map_page_links_to_the_csv_with_its_own_chip_order_size_and_selection_and_has_a_print_button()
    {
        var (factory, client, _) = await SignedInAsync(Home(1, "One"), Home(2, "Two"));
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await (await client.GetAsync("/map?view=review&by=cluster%3Ans&size=wide&ids=2,1")).Content.ReadAsStringAsync());

        Assert.Contains("<a href=\"/map.csv?view=review&by=cluster%3Ans&size=wide&ids=1,2\" download>Export to CSV</a>", html);
        Assert.Contains("<button type=\"button\" id=\"print-map\" class=\"link\" hidden>Print this page</button>", html);
        Assert.Matches("<p class=\"map-tools no-print\">", html);
    }

    [Fact]
    public async Task Without_a_choice_the_csv_link_carries_the_default_sort_and_the_usual_order_is_said_too()
    {
        var (factory, client, _) = await SignedInAsync(Home(1, "One"));
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await (await client.GetAsync("/map?view=review")).Content.ReadAsStringAsync());

        Assert.Contains("href=\"/map.csv?view=review&by=cluster%3Ans\" download>Export to CSV</a>", html);
        var usual = System.Net.WebUtility.HtmlDecode(await (await client.GetAsync("/map?view=review&by=")).Content.ReadAsStringAsync());
        Assert.Contains("href=\"/map.csv?view=review&by=\" download>Export to CSV</a>", usual);
    }
}
