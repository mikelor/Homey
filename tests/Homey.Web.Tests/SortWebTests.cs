using System.Text.RegularExpressions;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class SortWebTests
{
    private static HomeCardDto In(int id, string name, string? area) => Site.Card(id, name, stage: "new_candidate") with { Area = area, Group = area, QuickActions = [] };

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(string view, params HomeCardDto[] homes)
    {
        var api = new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), view) };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(string view, HomeCardDto[] none, FakeApi api)
    {
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> PageAsync(HttpClient c, string url) => await (await c.GetAsync(url)).Content.ReadAsStringAsync();

    [Fact]
    public async Task The_list_offers_every_sort_with_clusters_north_to_south_chosen_when_none_was_asked_for()
    {
        var (factory, client, api) = await SignedInAsync("active", In(1, "One", null));
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Contains("<form id=\"sort-form\" class=\"sortbar\" method=\"get\" action=\"/\">", html);
        foreach (var label in new[] { "Usual order", "Cluster: north to south", "Cluster: south to north", "Cluster: west to east", "Cluster: east to west",
                                      "Subdivision: north to south", "Subdivision: south to north", "Subdivision: west to east", "Subdivision: east to west", "Price: low to high", "Price: high to low",
                                      "Price per sq ft: low to high", "Price per sq ft: high to low",
                                      "Square feet: low to high", "Square feet: high to low", "Days on market: low to high", "Days on market: high to low" })
            Assert.Contains(">" + label + "</option>", html);
        Assert.Matches("<option value=\"cluster:ns\" selected[^>]*>Cluster: north to south", html);
        Assert.Single(api.SortCalls);
        Assert.Equal(("cluster", "ns"), (api.SortCalls[0].Sort, api.SortCalls[0].Dir));       // the default sort is asked of the api
        Assert.Contains("sort.js", html);
    }

    [Fact]
    public async Task Asking_for_the_usual_order_by_name_is_not_taken_for_no_choice()
    {
        var (factory, client, api) = await SignedInAsync("active", In(1, "One", "Summerlin"));
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/?by="));

        Assert.Matches("<option value=\"\" selected[^>]*>Usual order", html);
        Assert.Equal(("", null), (api.SortCalls.Last().Sort, api.SortCalls.Last().Dir));
        Assert.DoesNotContain("area-head", html);
        Assert.Contains("href=\"/?view=review&by=\"", html);                                  // and the chips keep it: "by=" says so
        Assert.DoesNotContain("sort-size", html);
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
    public async Task The_chips_carry_the_default_sort_when_none_was_asked_for()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "One", null));
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/"));

        Assert.Contains("href=\"/?by=cluster%3Ans\" class=\"on\"", html);
        Assert.Contains("href=\"/?view=review&by=cluster%3Ans\"", html);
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
        Assert.DoesNotContain("area-head", await PageAsync(client, "/?by="));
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

        Assert.Equal(["Summerlin", "No area yet"], MapTable.GroupHeadings(byArea));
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
        Assert.Contains("<a class=\"no-print\" href=\"/map?view=review&by=cluster%3Ans\">Show all of Review</a>", html);
        Assert.Equal([(1, 1, "One"), (2, 3, "Three")], MapTable.Rows(html).Select(r => (r.N, r.Id, r.Nickname)));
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

    // ---------- card details: area, price per square foot, the purple Relisted chip

    [Theory]
    [InlineData(570000, 2593, "$220/sq ft")]
    [InlineData(544900, 2173, "$251/sq ft")]
    [InlineData(1000000, 2000, "$500/sq ft")]
    [InlineData(500000, null, "")]
    [InlineData(null, 2000, "")]
    [InlineData(500000, 0, "")]
    [InlineData(500000, 50, "")]            // not a believable size
    [InlineData(0, 2000, "")]
    public void Price_per_square_foot_is_the_list_price_over_the_living_area_and_empty_without_both(int? price, int? sqft, string expected) =>
        Assert.Equal(expected, Format.PerSquareFoot(price, sqft));

    [Fact]
    public async Task The_card_shows_the_subdivision_under_the_address_and_price_per_square_foot_beside_the_price()
    {
        var card = In(1, "Mesa Park Rock BY", "Mesa Park") with { SquareFeet = 2593, ListPrice = 570000m };
        var (factory, client, _) = await SignedInAsync("active", card, In(2, "No Extras", null) with { ListPrice = 400000m });
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Contains("<div class=\"area\">Mesa Park</div>", html);
        Assert.Matches("<span class=\"price\">\\$570,000</span>\\s*<span class=\"ppsf\">\\$220/sq ft</span>", html);
        Assert.Equal(1, Regex.Matches(html, "class=\"area\"").Count);                      // none for the home with no area
        Assert.Equal(1, Regex.Matches(html, "class=\"ppsf\"").Count);                      // and none for the one with no size
    }

    [Fact]
    public async Task A_subdivision_that_only_repeats_the_name_or_address_is_not_shown_again()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "Estrella", "Estrella"));
        using var _f = factory;

        Assert.DoesNotContain("class=\"area\"", await PageAsync(client, "/"));
    }

    [Fact]
    public async Task A_relisted_home_carries_a_purple_chip_with_the_date_however_long_ago_and_others_do_not()
    {
        var (factory, client, _) = await SignedInAsync("active",
            In(1, "Old relist", null) with { RelistedAt = new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero) },
            In(2, "Plain", null));
        using var _f = factory;

        var html = await PageAsync(client, "/");
        var css = await client.GetStringAsync(Regex.Match(html, "href=\"(/app\\.css[^\"]*)\"").Groups[1].Value);

        Assert.Equal(1, Regex.Matches(html, "<span class=\"tag relist\"").Count);
        Assert.Contains(">Relisted Mar 2</span>", html);
        Assert.Matches("\\.tag\\.relist \\{[^}]*background: #eeedfe;[^}]*color: #3c3489;", css);      // always the same purple
    }

    [Fact]
    public async Task The_map_page_is_wrapped_so_it_can_use_the_whole_window_width()
    {
        var (factory, client, _) = await SignedInAsync("current", Placed(1, "One", null, 36.1));
        using var _f = factory;

        var html = await PageAsync(client, "/map");
        var css = await client.GetStringAsync(Regex.Match(html, "href=\"(/app\\.css[^\"]*)\"").Groups[1].Value);

        Assert.Matches("<div class=\"map-page print-[a-z]+\">", html);
        Assert.Matches("main:has\\(\\.map-page\\) \\{ max-width: none; \\}", css);
    }

    // ---------- clusters

    private static HomeCardDto Grouped(int id, string name, string group, decimal? price = null) => In(id, name, null) with { Group = group, ListPrice = price };

    [Theory]
    [InlineData(480000, 612000, "$480k to $612k")]
    [InlineData(540000, 540000, "$540k")]
    [InlineData(999500, 1250000, "$1,000k to $1.25m")]
    public void A_price_range_is_short_and_one_price_when_they_match(int low, int high, string expected) =>
        Assert.Equal(expected, Format.PriceRange([low, high, null]));

    [Fact]
    public void No_prices_means_no_range() => Assert.Equal("", Format.PriceRange([null, 0m]));

    [Fact]
    public async Task A_clustered_list_has_a_heading_per_cluster_with_the_count_and_price_range_and_a_size_choice()
    {
        var api = new FakeApi { List = new([Grouped(1, "A", "Jade Ridge + 2 nearby", 489000m), Grouped(2, "B", "Jade Ridge + 2 nearby", 601000m), Grouped(3, "C", "Estrella", 540000m), Grouped(4, "D", null, 400000m)], 0, true, FakeApi.Ok(), "active") };
        var (factory, client, _) = await SignedInAsync("active", [], api);
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await PageAsync(client, "/?by=cluster%3Ans&size=tight"));
        var heads = Regex.Matches(html, "<h2 class=\"area-head\">(.*?)<span class=\"muted\">\\((.*?)\\)</span></h2>").Select(m => (m.Groups[1].Value.Trim(), m.Groups[2].Value)).ToList();

        Assert.Equal([("Jade Ridge + 2 nearby", "2 homes · $489k to $601k"), ("Estrella", "1 home · $540k"), ("No location yet", "1 home · $400k")], heads);
        Assert.Equal(("cluster", "ns"), api.SortCalls.Last());
        Assert.Equal("tight", api.SizeCalls.Last());
        Assert.Matches("<select id=\"sort-size\" name=\"size\">", html);
        Assert.Matches("<option value=\"tight\" selected", html);
        Assert.Contains("href=\"/?view=tour&by=cluster%3Ans&size=tight\"", html);                          // the size rides along to the other chips
    }

    [Fact]
    public async Task The_size_choice_appears_only_for_a_clustered_list()
    {
        var (factory, client, _) = await SignedInAsync("active", In(1, "A", "Summerlin"));
        using var _f = factory;

        Assert.Contains("sort-size", await PageAsync(client, "/"));                                  // the default sort is clustered
        Assert.DoesNotContain("sort-size", await PageAsync(client, "/?by="));
        Assert.DoesNotContain("sort-size", await PageAsync(client, "/?by=area%3Ans"));
        Assert.DoesNotContain("sort-size", await PageAsync(client, "/?by=price%3Aasc"));
    }

    [Fact]
    public async Task The_map_follows_the_cluster_sort_and_size_and_names_each_cluster_in_its_list()
    {
        var api = new FakeApi { List = new([Placed(1, "A", null, 36.2) with { Group = "Jade Ridge + 1 nearby" }, Placed(2, "B", null, 36.1) with { Group = "Estrella" }], 0, true, FakeApi.Ok(), "current") };
        var (factory, client, _) = await SignedInAsync("current", [], api);
        using var _f = factory;

        var html = await MapAsync(client, "?by=cluster%3Ans&size=wide");

        Assert.Equal(("cluster", "ns"), api.SortCalls.Last());
        Assert.Equal("wide", api.SizeCalls.Last());
        Assert.Contains("Numbered in the order of the list (clusters, north to south).", html);
        Assert.Equal(["Jade Ridge + 1 nearby", "Estrella"], MapTable.GroupHeadings(html));
        Assert.Contains("by=cluster%3Ans&size=wide", html);                                                 // back to the list keeps both
    }

    // ---------- photos on the map page

    [Fact]
    public async Task The_map_list_shows_each_homes_photo_and_the_pin_data_says_which_homes_have_one()
    {
        var withPhoto = Placed(1, "Has Photo", null, 36.2) with { HasPhoto = true };
        var without = Placed(2, "No Photo", null, 36.1) with { HasPhoto = false };
        var (factory, client, _) = await SignedInAsync("current", withPhoto, without);
        using var _f = factory;

        var html = await MapAsync(client, "");
        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        Assert.Equal(1, Regex.Matches(html, "<img class=\"map-thumb\"").Count);
        Assert.Matches("<img class=\"map-thumb\" src=\"/photo/1\" alt(?:=\"\")? width=\"64\" height=\"48\" loading=\"lazy\"\\s*/?>", html);
        Assert.DoesNotContain("/photo/2", html);
        Assert.Matches("\"id\":1,[^}]*\"hasPhoto\":true", data);
        Assert.Matches("\"id\":2,[^}]*\"hasPhoto\":false", data);
        Assert.Equal([1, 2], MapTable.Rows(html).Select(r => r.N));                                       // the table keeps its numbers
    }

    [Fact]
    public async Task The_map_script_puts_the_photo_in_the_popup_from_the_photo_route_with_a_fixed_size_and_never_as_html()
    {
        var (factory, client, _) = await SignedInAsync("current", Placed(1, "A", null, 36.2));
        using var _f = factory;
        var html = await PageAsync(client, "/map");
        var js = await client.GetStringAsync(Regex.Match(html, "src=\"(/map\\.js[^\"]*)\"").Groups[1].Value);
        var css = await client.GetStringAsync(Regex.Match(html, "href=\"(/app\\.css[^\"]*)\"").Groups[1].Value);

        Assert.Contains("if (p.hasPhoto)", js);
        Assert.Contains("'/photo/' + encodeURIComponent(p.id)", js);
        Assert.Contains("photo.width = 180", js);
        Assert.DoesNotContain("innerHTML", js);
        Assert.Contains(".popup-photo {", css);
    }

    [Fact]
    public async Task The_tour_sheet_map_pins_have_no_photo_flag_so_its_popups_are_unchanged()
    {
        var (factory, client, _) = await SignedInAsync("current", Placed(1, "A", null, 36.2));
        using var _f = factory;
        var js = await client.GetStringAsync(Regex.Match(await PageAsync(client, "/map"), "src=\"(/map\\.js[^\"]*)\"").Groups[1].Value);

        Assert.Contains("p.hasPhoto", js);          // absent on the sheet's pins, so the check is simply false there
    }

    // ---------- the table under the map, and printing it

    private static HomeCardDto Full(int id, string name, string? nickname, double lat) =>
        Placed(id, name, null, lat) with
        {
            Nickname = nickname, MlsNumber = "28" + id.ToString("D5"), Address = $"{id} Main Street, Las Vegas", ListPrice = 600000m, HoaMonthly = 110m, SquareFeet = 2400,
        };

    [Fact]
    public async Task The_homes_under_the_map_are_a_real_table_with_the_seven_columns_in_the_asked_order()
    {
        var (factory, client, _) = await SignedInAsync("current", Full(1, "Pink Spa", "Pink Spa", 36.2));
        using var _f = factory;

        var html = await MapAsync(client, "");

        Assert.Equal(MapTable.Headings, MapTable.Headers(html));
        var row = Assert.Single(MapTable.Rows(html));
        Assert.Equal(new MapTable.Row(1, 1, "Pink Spa", "2800001", "1 Main Street, Las Vegas", "$600,000", "$110/mo", "2,400", "$250"), row);
        Assert.Matches("<td class=\"c-mls\"><div class=\"name-cell\"><span class=\"stop-badge[^>]*>1</span> 2800001</div></td>", html);   // MLS first, with the pin's number before it
        Assert.Contains("<caption class=\"sr-only\">Homes on the map</caption>", html);
        Assert.DoesNotContain("<ol ", html);
    }

    [Fact]
    public async Task Missing_values_are_a_dash_not_zero_or_blank()
    {
        var home = Full(1, "No Extras", null, 36.2) with { HoaMonthly = null, SquareFeet = null, ListPrice = 500000m };
        var noHoa = Full(2, "Zero Hoa", "Zero", 36.1) with { HoaMonthly = 0m, SquareFeet = 50 };
        var (factory, client, _) = await SignedInAsync("current", home, noHoa);
        using var _f = factory;

        var rows = MapTable.Rows(await MapAsync(client, ""));

        Assert.Equal(("-", "-", "-", "$500,000"), (rows[0].Nickname, rows[0].Hoa, rows[0].SquareFeet, rows[0].Price));
        Assert.Equal("-", rows[0].PerSqFt);                                  // no size, so no price per square foot
        Assert.Equal(("-", "50", "-"), (rows[1].Hoa, rows[1].SquareFeet, rows[1].PerSqFt));   // $0 HOA is "none"; 50 sq ft is shown but is not a size to divide by
    }

    [Fact]
    public async Task Each_row_carries_its_pins_number_colour_and_stage_and_a_link_to_the_home()
    {
        var (factory, client, _) = await SignedInAsync("current", Full(5, "Pink Spa", "Pink", 36.2) with { Stage = "want_to_tour", HasOneHomeLink = false });
        using var _f = factory;

        var html = await MapAsync(client, "");

        Assert.Matches("<tr data-n=\"1\" data-id=\"5\">\\s*<td class=\"c-mls\"><div class=\"name-cell\"><span class=\"stop-badge s-want_to_tour\" title=\"Want to tour\">1</span>", html);
        Assert.Contains("<a href=\"/home/5\">Pink</a>", html);
    }

    [Theory]
    [InlineData(1, "print-large")]
    [InlineData(24, "print-large")]
    [InlineData(25, "print-medium")]
    [InlineData(34, "print-medium")]
    [InlineData(35, "print-small")]
    [InlineData(46, "print-small")]
    [InlineData(47, "print-tiny")]
    [InlineData(80, "print-tiny")]
    public async Task The_page_picks_a_print_size_so_more_homes_get_smaller_type_and_still_fit(int homes, string expected)
    {
        var cards = Enumerable.Range(1, homes).Select(i => Full(i, "H" + i, "N" + i, 36.0 + i / 1000.0)).ToArray();
        var (factory, client, _) = await SignedInAsync("current", cards);
        using var _f = factory;

        Assert.Contains($"<div class=\"map-page {expected}\">", await PageAsync(client, "/map?by="));
    }

    [Fact]
    public async Task The_style_sheet_prints_the_table_above_the_map_on_one_portrait_page_without_photos_or_controls()
    {
        var (factory, client, _) = await SignedInAsync("current", Full(1, "A", "A", 36.2));
        using var _f = factory;
        var html = await PageAsync(client, "/map");
        var css = await client.GetStringAsync(Regex.Match(html, "href=\"(/app\\.css[^\"]*)\"").Groups[1].Value);
        var js = await client.GetStringAsync(Regex.Match(html, "src=\"(/map\\.js[^\"]*)\"").Groups[1].Value);
        var print = css[css.IndexOf("@page map-sheet", StringComparison.Ordinal)..];

        Assert.Matches("@page map-sheet \\{ size: portrait;", print);
        Assert.Contains(".map-page { page: map-sheet; }", print);
        Assert.Contains(".map-table-side { order: 1; }", print);                                    // the table first...
        Assert.Contains(".map-side { order: 2; }", print);                                          // ...the map below it
        Assert.Contains("flex-direction: column", print);
        Assert.Matches("\\.map-table \\.map-thumb, \\.map-table \\.thumb-link \\{ display: none; \\}", print);
        Assert.Contains(".leaflet-control-zoom { display: none; }", print);
        Assert.Contains(".stop-badge, .swatch { -webkit-print-color-adjust: exact; print-color-adjust: exact; }", print);   // the numbered colours survive printing, on the map pins too
        Assert.Contains(".print-tiny .map-table { font-size: 5.8pt; }", print);
        Assert.Contains(".map-page .note { display: none; }", print);                           // the long "no location yet" note would push the page over
        // The map lays itself out again for the paper and keeps the attribution OpenStreetMap asks for.
        Assert.Contains("addEventListener('beforeprint'", js);
        Assert.Contains("addEventListener('afterprint'", js);
        Assert.Contains("L.latLngBounds(points)", js);                                              // fitted to every home in the table
        Assert.Contains("map.options.zoomSnap = 0.1;", js);                                         // tightly, with a fractional zoom
        Assert.Contains("map.options.zoomSnap = normalSnap;", js);                                  // and back to normal afterwards
        Assert.Contains("print-prep", js);
        Assert.Contains("id=\"print-map\"", html);
        Assert.Contains("Map data &copy; OpenStreetMap contributors.", html);
        Assert.Contains("<p class=\"no-print\"><a href=", html);                                   // the back link does not print
    }

    [Fact]
    public async Task Group_headings_count_as_lines_on_paper_so_a_grouped_list_gets_smaller_type_than_a_plain_one_of_the_same_size()
    {
        var cards = Enumerable.Range(1, 20).Select(i => Full(i, "H" + i, "N" + i, 36.0 + i / 100.0) with { Group = "Area " + i }).ToArray();
        var (factory, client, _) = await SignedInAsync("current", cards);
        using var _f = factory;

        Assert.Contains("<div class=\"map-page print-large\">", await PageAsync(client, "/map?by="));                   // 20 homes, no headings
        Assert.Contains("<div class=\"map-page print-small\">", await PageAsync(client, "/map?by=area%3Ans"));       // 20 homes + 20 headings = 40 lines
    }

    // ---------- links from the map page go to OneHome

    [Fact]
    public async Task A_home_with_a_onehome_page_opens_it_in_a_new_tab_from_the_table_name_and_photo()
    {
        var home = Full(5, "Pink Spa", "Pink", 36.2) with { HasOneHomeLink = true, HasPhoto = true };
        var (factory, client, _) = await SignedInAsync("current", home);
        using var _f = factory;

        var html = await MapAsync(client, "");

        Assert.Contains("<a href=\"/onehome/5\" target=\"_blank\" rel=\"noopener noreferrer\" title=\"Open in OneHome (new tab)\">Pink</a>", html);
        Assert.Matches("<a href=\"/onehome/5\" target=\"_blank\" rel=\"noopener noreferrer\"[^>]*class=\"thumb-link\"><img class=\"map-thumb\"", html.Replace("\r\n", " "));
        Assert.DoesNotContain("href=\"/home/5\"", html);                                          // no link into Homey's own page from the table
        Assert.Contains("\"oneHome\":true", html);                                                  // and the pin's popup is told to do the same
        Assert.Equal("Pink", MapTable.Rows(html).Single().Nickname);
    }

    [Fact]
    public async Task A_home_without_a_onehome_page_still_opens_its_own_page_and_not_in_a_new_tab()
    {
        var home = Full(6, "Imported", "Imp", 36.2) with { HasOneHomeLink = false };
        var (factory, client, _) = await SignedInAsync("current", home);
        using var _f = factory;

        var html = await MapAsync(client, "");

        Assert.Contains("<a href=\"/home/6\">Imp</a>", html);                                     // a plain link: no new tab, no extra attributes
        Assert.DoesNotContain("/onehome/", html);
        Assert.Contains("\"oneHome\":false", html);
    }

    [Fact]
    public async Task The_pin_popup_script_opens_onehome_in_a_new_tab_for_the_photo_and_the_link_and_falls_back_to_the_home_page()
    {
        var (factory, client, _) = await SignedInAsync("current", Full(1, "A", "A", 36.2));
        using var _f = factory;
        var js = await client.GetStringAsync(Regex.Match(await PageAsync(client, "/map"), "src=\"(/map\\.js[^\"]*)\"").Groups[1].Value);

        Assert.Contains("function homeUrl(p) { return (p.oneHome ? '/onehome/' : '/home/') + encodeURIComponent(p.id); }", js);
        Assert.Contains("photoLink.href = homeUrl(p);", js);
        Assert.Contains("link.href = homeUrl(p);", js);
        Assert.Contains("p.oneHome ? 'Open in OneHome' : 'Open this home'", js);
        Assert.Contains("link.rel = 'noopener noreferrer'", js);
        Assert.DoesNotContain("'/home/' + encodeURIComponent(p.id);\n        link", js);               // no direct Homey link left in the popup
    }

    // ---------- the card always shows the HOA

    [Fact]
    public async Task The_card_shows_the_hoa_beside_the_price_and_the_all_in_cost_too_when_there_is_one()
    {
        var (factory, client, _) = await SignedInAsync("active",
            In(1, "Both", null) with { ListPrice = 500000m, HoaMonthly = 354m, MonthlyCost = 3200m },
            In(2, "Hoa only", null) with { ListPrice = 500000m, HoaMonthly = 110m, MonthlyCost = null },
            In(3, "No hoa", null) with { ListPrice = 500000m, HoaMonthly = null, MonthlyCost = 3000m },
            In(4, "Zero hoa", null) with { ListPrice = 500000m, HoaMonthly = 0m, MonthlyCost = null });
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Equal(["HOA $354/mo", "HOA $110/mo"], Regex.Matches(html, "<span class=\"hoa\">(.*?)</span>").Select(m => m.Groups[1].Value));
        Assert.Contains("$3,200/mo all-in", html);
        Assert.Contains("$3,000/mo all-in", html);
        Assert.Matches("<span class=\"hoa\">HOA \\$354/mo</span>\\s*<span>\\$3,200/mo all-in</span>", html);        // the HOA first, then the all-in cost
    }
}
