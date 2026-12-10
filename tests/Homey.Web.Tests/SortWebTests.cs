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
}
