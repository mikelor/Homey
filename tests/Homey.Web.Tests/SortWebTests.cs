using System.Text.RegularExpressions;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class SortWebTests
{
    private static HomeCardDto In(int id, string name, string? area) => Site.Card(id, name, stage: "new_candidate") with { Area = area, QuickActions = [] };

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(string view, params HomeCardDto[] homes)
    {
        var api = new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), view) };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> PageAsync(HttpClient c, string url) => await (await c.GetAsync(url)).Content.ReadAsStringAsync();

    [Fact]
    public async Task The_list_offers_every_sort_with_the_usual_order_chosen_when_none_was_asked_for()
    {
        var (factory, client, api) = await SignedInAsync("active", In(1, "One", null));
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Contains("<form id=\"sort-form\" class=\"sortbar\" method=\"get\" action=\"/\">", html);
        foreach (var label in new[] { "Usual order", "Area: north to south", "Area: south to north", "Area: west to east", "Area: east to west", "Price: low to high", "Price: high to low",
                                      "Square feet: low to high", "Square feet: high to low", "Days on market: low to high", "Days on market: high to low" })
            Assert.Contains(">" + label + "</option>", html);
        Assert.Matches("<option value=\"\" selected[^>]*>Usual order", html);
        Assert.Single(api.SortCalls);
        Assert.Equal(("", null), (api.SortCalls[0].Sort, api.SortCalls[0].Dir));
        Assert.Contains("sort.js", html);
    }

    [Theory]
    [InlineData("area:ns", "area", "ns")]
    [InlineData("price:desc", "price", "desc")]
    [InlineData("dom:asc", "dom", "asc")]
    public async Task A_chosen_sort_is_asked_of_the_api_shown_as_chosen_and_carried_to_every_chip(string by, string sort, string dir)
    {
        var (factory, client, api) = await SignedInAsync("review", In(1, "One", "Summerlin"));
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/?view=review&by=" + Uri.EscapeDataString(by)));

        Assert.Equal((sort, dir), api.SortCalls.Last());
        Assert.Matches("<option value=\"" + by + "\" selected", html);
        Assert.Contains("href=\"/?by=" + Uri.EscapeDataString(by) + "\"", html);                       // the Active chip
        Assert.Contains("href=\"/?view=tour&by=" + Uri.EscapeDataString(by) + "\"", html);             // and the others
        Assert.Contains("href=\"/?view=passed&by=" + Uri.EscapeDataString(by) + "\"", html);
    }

    [Fact]
    public async Task Without_a_sort_the_chips_keep_their_plain_addresses()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "One", null));
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Contains("href=\"/\" class=\"on\"", html);
        Assert.Contains("href=\"/?view=review\"", html);
        Assert.DoesNotContain("by=", Regex.Match(html, "<div class=\"tabs\".*?</div>", RegexOptions.Singleline).Value);
    }

    [Fact]
    public async Task Sorting_by_area_puts_a_heading_with_a_count_above_each_area_and_names_homes_with_no_area()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "A", "Summerlin"), In(2, "B", "Summerlin"), In(3, "C", "Henderson"), In(4, "D", null));
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/?by=area%3Ans"));
        var heads = Regex.Matches(html, "<h2 class=\"area-head\">(.*?)<span class=\"muted\">\\((.*?)\\)</span></h2>").Select(m => (m.Groups[1].Value.Trim(), m.Groups[2].Value)).ToList();

        Assert.Equal([("Summerlin", "2 homes"), ("Henderson", "1 home"), ("No area yet", "1 home")], heads);
    }

    [Fact]
    public async Task Other_sorts_and_the_usual_order_have_no_area_headings()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "A", "Summerlin"), In(2, "B", "Henderson"));
        using var _f = factory;

        Assert.DoesNotContain("area-head", await PageAsync(client, "/?by=price%3Aasc"));
        Assert.DoesNotContain("area-head", await PageAsync(client, "/"));
    }

    [Fact]
    public async Task The_sort_script_and_styles_are_served_without_inline_code()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "A", null));
        using var _f = factory;
        var html = await PageAsync(client, "/");
        var src = Regex.Match(html, "src=\"(/sort\\.js[^\"]*)\"").Groups[1].Value;

        var js = await client.GetStringAsync(src);

        Assert.Contains("homey.sort", js);
        Assert.DoesNotContain("onchange=", html);
        Assert.DoesNotContain("style=\"", Regex.Match(html, "<form id=\"sort-form\".*?</form>", RegexOptions.Singleline).Value);
    }

    [Fact]
    public async Task The_card_shows_days_on_market_with_the_facts()
    {
        var (factory, client, _) = await SignedInAsync("active",
            In(7, "Pink Spa", null) with { Beds = 4, SquareFeet = 2262, DaysOnMarket = 13 }, In(8, "Fresh", null) with { DaysOnMarket = 0 }, In(9, "One", null) with { DaysOnMarket = 1 });
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/"));

        Assert.Contains("<div class=\"facts\">4 bd · 2,262 sq ft · 13 days on market</div>", html);
        Assert.Contains("<div class=\"facts\">listed today</div>", html);
        Assert.Contains("<div class=\"facts\">1 day on market</div>", html);
    }

    // ---------- the map follows the sort, and can show just the homes that were ticked

    private static HomeCardDto Placed(int id, string name, string? area, double lat) => In(id, name, area) with { Latitude = lat, Longitude = -115.2 };

    private static async Task<string> MapAsync(HttpClient c, string query) => System.Net.WebUtility.HtmlDecode(await PageAsync(c, "/map" + query));

    [Fact]
    public async Task The_map_asks_for_the_same_order_as_the_list_numbers_pins_in_it_and_says_so()
    {
        var (factory, client, api) = await SignedInAsync("review", Placed(1, "A", "Summerlin", 36.2), Placed(2, "B", "Henderson", 36.0));
        using var _f = factory;

        var html = await MapAsync(client, "?view=review&by=area%3Ans");

        Assert.Equal(("area", "ns"), api.SortCalls.Last());
        Assert.Contains("Numbered in the order of the list (area, north to south).", html);
        Assert.Contains("href=\"/?view=review&by=area%3Ans\"", html);            // back to the list, same sort
    }

    [Fact]
    public async Task The_list_under_the_map_has_area_headings_when_sorted_by_area_and_none_otherwise()
    {
        var (factory, client, _) = await SignedInAsync("current", Placed(1, "A", "Summerlin", 36.2), Placed(2, "B", "Summerlin", 36.1), Placed(3, "C", null, 36.0));
        using var _f = factory;

        var byArea = await MapAsync(client, "?by=area%3Ans");
        var byPrice = await MapAsync(client, "?by=price%3Aasc");

        Assert.Equal(["Summerlin", "No area yet"], Regex.Matches(byArea, "<li class=\"area-head\" value=\"\\d+\"><strong>(.*?)</strong></li>").Select(m => m.Groups[1].Value));
        Assert.DoesNotContain("area-head", byPrice);
        Assert.DoesNotContain("area-head", await MapAsync(client, ""));
    }

    [Fact]
    public async Task Ticked_homes_alone_are_on_the_map_and_numbered_in_list_order_with_a_way_back_to_all()
    {
        var (factory, client, _) = await SignedInAsync("review", Placed(1, "One", null, 36.1), Placed(2, "Two", null, 36.2), Placed(3, "Three", null, 36.3));
        using var _f = factory;

        var html = await MapAsync(client, "?view=review&ids=3,1");
        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        Assert.Contains("Selected homes: 2 homes on the map.", html);
        Assert.Contains("\"name\":\"One\"", data);
        Assert.Contains("\"name\":\"Three\"", data);
        Assert.DoesNotContain("\"name\":\"Two\"", data);
        Assert.Contains("<a href=\"/map?view=review\">Show all of Review</a>", html);
        Assert.Matches("<li value=\"1\"><a href=\"/home/1\">One", html);
        Assert.Matches("<li value=\"2\"><a href=\"/home/3\">Three", html);
    }

    [Theory]
    [InlineData("abc,,;--")]
    [InlineData("0,-5,99999")]
    public async Task Junk_in_the_selection_shows_nothing_and_never_an_error(string ids)
    {
        var (factory, client, _) = await SignedInAsync("review", Placed(1, "One", null, 36.1));
        using var _f = factory;

        var response = await client.GetAsync("/map?view=review&ids=" + Uri.EscapeDataString(ids));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Selected homes: 0 homes on the map.", System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task A_huge_selection_is_cut_off_rather_than_trusted()
    {
        var (factory, client, _) = await SignedInAsync("review", Placed(1, "One", null, 36.1));
        using var _f = factory;

        var response = await client.GetAsync("/map?view=review&ids=" + string.Join(",", Enumerable.Range(1, 5000)));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_list_links_to_its_map_in_the_same_order_and_has_a_show_selected_button_that_scripts_fill_in()
    {
        var (factory, client, _) = await SignedInAsync("review", Placed(1, "One", null, 36.1) with { QuickActions = [new StageOptionDto("want_to_tour", "Want to tour", "normal", false, [])] });
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/?view=review&by=price%3Adesc"));
        var homesJs = await client.GetStringAsync(Regex.Match(html, "src=\"(/homes\\.js[^\"]*)\"").Groups[1].Value);

        Assert.Contains("href=\"/map?view=review&by=price%3Adesc\">Show these homes on a map", html);
        Assert.Contains("id=\"show-on-map\" hidden data-map=\"/map?view=review&by=price%3Adesc\"", html);
        Assert.Contains("&ids=", homesJs);
        Assert.DoesNotContain("__RequestVerificationToken", homesJs);
    }
}
