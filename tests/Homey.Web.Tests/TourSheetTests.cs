using System.Net;
using System.Text.RegularExpressions;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class TourRouteTests
{
    private static TourRoute.Stop S(int id, string name, double? lat, double? lon, int? order = null) => new(id, name, lat, lon, order);
    private static int[] Ids(IEnumerable<TourRoute.Stop> stops) => stops.Select(s => s.TourId).ToArray();

    // Real places around Las Vegas, north to south: Centennial, Summerlin, the Strip, Henderson, Southern Highlands.
    private static readonly TourRoute.Stop Centennial = S(1, "Centennial", 36.28, -115.30);
    private static readonly TourRoute.Stop Summerlin = S(2, "Summerlin", 36.19, -115.31);
    private static readonly TourRoute.Stop Strip = S(3, "Strip", 36.11, -115.17);
    private static readonly TourRoute.Stop Henderson = S(4, "Henderson", 36.04, -115.04);
    private static readonly TourRoute.Stop Highlands = S(5, "Highlands", 36.01, -115.19);

    [Fact]
    public void The_distance_between_two_points_is_right_to_within_a_percent()
    {
        // Las Vegas to Los Angeles is about 368 km in a straight line.
        var km = TourRoute.Kilometres(36.1699, -115.1398, 34.0522, -118.2437);
        Assert.InRange(km, 360, 376);
        Assert.Equal(0, TourRoute.Kilometres(36.2, -115.3, 36.2, -115.3), 6);
    }

    [Fact]
    public void With_nothing_arranged_the_route_starts_at_the_northernmost_stop_and_always_goes_to_the_nearest_next()
    {
        var route = TourRoute.Arrange([Highlands, Strip, Centennial, Henderson, Summerlin]);

        // Centennial (northernmost), then Summerlin, then the Strip; from the Strip, Southern Highlands (about 11 km) is nearer than
        // Henderson (about 14 km), so it comes next and Henderson last.
        Assert.Equal([1, 2, 3, 5, 4], Ids(route));
    }

    [Fact]
    public void The_same_stops_in_any_order_give_the_same_route()
    {
        var one = TourRoute.Arrange([Centennial, Summerlin, Strip, Henderson, Highlands]);
        var two = TourRoute.Arrange([Henderson, Highlands, Summerlin, Centennial, Strip]);

        Assert.Equal(Ids(one), Ids(two));
    }

    [Fact]
    public void Stops_the_buyers_arranged_keep_their_places_in_that_order()
    {
        var route = TourRoute.Arrange([S(1, "A", 36.28, -115.30, 3), S(2, "B", 36.19, -115.31, 1), S(3, "C", 36.11, -115.17, 2)]);

        Assert.Equal([2, 3, 1], Ids(route));
    }

    [Fact]
    public void A_stop_added_later_goes_after_the_arranged_ones_at_the_nearest_next_place()
    {
        // Arranged: Summerlin (1), Henderson (2). New: Strip and Centennial. From Henderson the Strip is nearer than Centennial.
        var route = TourRoute.Arrange([S(2, "Summerlin", 36.19, -115.31, 1), S(4, "Henderson", 36.04, -115.04, 2), Centennial, Strip]);

        Assert.Equal([2, 4, 3, 1], Ids(route));
    }

    [Fact]
    public void Stops_with_no_location_go_last_by_name()
    {
        var route = TourRoute.Arrange([S(7, "Zed Street", null, null), Summerlin, S(8, "Alpha Street", null, null), Centennial]);

        Assert.Equal([1, 2, 8, 7], Ids(route));
    }

    [Fact]
    public void A_stop_with_no_location_that_was_arranged_keeps_its_place()
    {
        var route = TourRoute.Arrange([S(7, "No Spot", null, null, 1), Summerlin, Centennial]);

        Assert.Equal([7, 1, 2], Ids(route));      // then Centennial (north) is the nearest start with no earlier located stop
    }

    [Fact]
    public void Nothing_and_one_stop_are_fine()
    {
        Assert.Empty(TourRoute.Arrange([]));
        Assert.Equal([2], Ids(TourRoute.Arrange([Summerlin])));
    }

    [Fact]
    public void Stops_at_the_very_same_place_are_ordered_by_id_so_the_route_never_wobbles()
    {
        var route = TourRoute.Arrange([S(9, "Twin B", 36.2, -115.2), S(8, "Twin A", 36.2, -115.2)]);

        Assert.Equal([8, 9], Ids(route));
    }
}

public class TourDayTests
{
    private static readonly TimeZoneInfo La = TourFormat.ZoneFrom("America/Los_Angeles");

    [Fact]
    public void A_tour_kept_at_local_noon_falls_on_the_day_that_was_picked_winter_and_summer()
    {
        Assert.Equal(new DateOnly(2026, 12, 12), TourFormat.Day(TourFormat.ParseLocal("2026-12-12", La)!.Value, La));
        Assert.Equal(new DateOnly(2027, 7, 10), TourFormat.Day(TourFormat.ParseLocal("2027-07-10", La)!.Value, La));
        Assert.Equal(new DateOnly(2027, 3, 14), TourFormat.Day(TourFormat.ParseLocal("2027-03-14", La)!.Value, La));   // the clock-change day
    }

    [Fact]
    public void The_day_is_the_buyers_day_not_utcs()
    {
        var lateEvening = new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.Zero);     // 7 pm on Dec 12 in Las Vegas
        Assert.Equal(new DateOnly(2026, 12, 12), TourFormat.Day(lateEvening, La));
    }

    [Fact]
    public void A_day_reads_as_a_short_date() => Assert.Equal("Sat, Dec 12", TourFormat.DayText(new DateOnly(2026, 12, 12)));
}

public class TourSheetPageTests
{
    private static DateOnly Today => TourFormat.Day(DateTimeOffset.UtcNow);

    private static TourDto Stop(int id, int home, string name, DateOnly day, string status = "confirmed", int? order = null, string? note = null, string? prefer = null) =>
        new(id, home, name, name + " St, Las Vegas", status, prefer, null, TourFormat.ParseLocal(day.ToString("yyyy-MM-dd")), note, null, null,
            DateTimeOffset.UtcNow.AddDays(-5), status == "done" ? DateTimeOffset.UtcNow : null, "want_to_tour", order);

    private static HomeCardDto At(int id, string name, double? lat, double? lon, bool photo = false) =>
        Site.Card(id, name, stage: "want_to_tour") with { Latitude = lat, Longitude = lon, HasPhoto = photo };

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(TourListDto tours, params HomeCardDto[] homes)
    {
        var api = new FakeApi { Tours = tours, List = new(homes, 0, true, FakeApi.Ok(), "all") };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> HtmlAsync(HttpClient c, string path) => await (await c.GetAsync(path)).Content.ReadAsStringAsync();

    [Fact]
    public async Task The_sheet_shows_the_days_stops_numbered_in_driving_order_with_their_details()
    {
        var day = Today.AddDays(3);
        var tours = new TourListDto([Stop(1, 11, "Beta", day, note: "Lockbox 4821, call first", prefer: "Saturday morning"), Stop(2, 12, "Alpha", day)], [], []);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "Beta", 36.04, -115.04, photo: true), At(12, "Alpha", 36.28, -115.30));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet?date=" + day.ToString("yyyy-MM-dd"));

        Assert.Contains("2 stops", html);
        Assert.True(html.IndexOf("Alpha", StringComparison.Ordinal) < html.IndexOf("Beta", StringComparison.Ordinal));   // the northern stop first
        Assert.Contains("Lockbox 4821, call first", html);
        Assert.Contains("You asked for: Saturday morning", html);
        Assert.Contains("src=\"/photo/11\"", html);
        Assert.Contains("href=\"/home/11#tour\"", html);       // record how it went
        Assert.Contains("Google Maps", html);
    }

    [Fact]
    public async Task With_no_date_given_the_sheet_opens_on_the_next_day_with_tours()
    {
        var soon = Today.AddDays(2);
        var later = Today.AddDays(9);
        var tours = new TourListDto([Stop(1, 11, "Later One", later), Stop(2, 12, "Sooner One", soon)], [], []);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "Later One", 36.1, -115.1), At(12, "Sooner One", 36.2, -115.2));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");

        Assert.Contains(TourFormat.DayText(soon), html);
        Assert.Contains("Sooner One", html);
        Assert.DoesNotContain("href=\"/home/11\"", html);       // only the chosen day's stops are listed
        Assert.Contains("href=\"/tour-sheet?date=" + later.ToString("yyyy-MM-dd") + "\"", html);   // the other day is one tap away
    }

    [Fact]
    public async Task A_day_that_has_no_tours_falls_back_to_a_day_that_does()
    {
        var day = Today.AddDays(2);
        var (factory, client, _) = await SignedInAsync(new TourListDto([Stop(1, 11, "Only One", day)], [], []), At(11, "Only One", 36.1, -115.1));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet?date=2020-01-01");

        Assert.Contains("Only One", html);
        Assert.Contains(TourFormat.DayText(day), html);
    }

    [Fact]
    public async Task A_finished_tour_with_a_date_is_on_its_days_sheet_marked_toured()
    {
        var yesterday = Today.AddDays(-1);
        var tours = new TourListDto([], [], [Stop(1, 11, "Done One", yesterday, status: "done")]);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "Done One", 36.1, -115.1));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet?date=" + yesterday.ToString("yyyy-MM-dd"));

        Assert.Contains("Done One", html);
        Assert.Contains(">Toured<", html);
    }

    [Fact]
    public async Task A_cancelled_or_undated_tour_is_not_on_any_sheet()
    {
        var day = Today.AddDays(2);
        var undated = new TourDto(3, 13, "Waiting One", "x", "requested", null, null, null, null, null, null, DateTimeOffset.UtcNow, null, "want_to_tour");
        var tours = new TourListDto([Stop(1, 11, "On The Sheet", day)], [undated], [Stop(2, 12, "Cancelled One", day, status: "cancelled")]);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "On The Sheet", 36.1, -115.1));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");

        Assert.Contains("On The Sheet", html);
        Assert.DoesNotContain("Cancelled One", html);
        Assert.DoesNotContain("Waiting One", html);
    }

    [Fact]
    public async Task The_map_data_has_numbered_pins_in_order_and_asks_for_the_route_line()
    {
        var day = Today.AddDays(3);
        var tours = new TourListDto([Stop(1, 11, "South", day), Stop(2, 12, "North", day)], [], []);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "South", 36.04, -115.04), At(12, "North", 36.28, -115.30));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");

        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("\"route\":true", data);
        Assert.Contains("\"n\":1,\"id\":12,\"name\":\"North\"", data);
        Assert.Contains("\"n\":2,\"id\":11,\"name\":\"South\"", data);
        Assert.Contains("/map.js", html);
        Assert.Contains("/lib/leaflet/leaflet.js", html);
    }

    [Fact]
    public async Task A_home_name_can_never_close_the_data_block_or_start_markup()
    {
        var day = Today.AddDays(3);
        const string evil = "</script><img src=x onerror=alert(1)>";
        var (factory, client, _) = await SignedInAsync(new TourListDto([Stop(1, 11, evil, day)], [], []), At(11, evil, 36.1, -115.1));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");
        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        Assert.DoesNotContain("<", data);
        Assert.DoesNotContain("<img src=x", html);
    }

    [Fact]
    public async Task Stops_with_no_location_are_named_left_off_the_map_and_listed_last()
    {
        var day = Today.AddDays(3);
        var tours = new TourListDto([Stop(1, 11, "No Spot Yet", day), Stop(2, 12, "Has A Spot", day)], [], []);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "No Spot Yet", null, null), At(12, "Has A Spot", 36.1, -115.1));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");

        Assert.Contains("No Spot Yet has no location yet", html);
        Assert.True(html.IndexOf("Has A Spot", StringComparison.Ordinal) < html.IndexOf("No Spot Yet", StringComparison.Ordinal));
        Assert.DoesNotContain("\"name\":\"No Spot Yet\"", html);
    }

    [Fact]
    public async Task Each_stop_has_up_and_down_arrows_that_post_the_days_order_and_the_ends_cannot_move_off_the_list()
    {
        var day = Today.AddDays(3);
        var tours = new TourListDto([Stop(1, 11, "South", day), Stop(2, 12, "North", day)], [], []);
        var (factory, client, _) = await SignedInAsync(tours, At(11, "South", 36.04, -115.04), At(12, "North", 36.28, -115.30));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");

        Assert.Contains("action=\"/actions/tour-sheet/order\"", html);
        Assert.Contains("name=\"date\" value=\"" + day.ToString("yyyy-MM-dd") + "\"", html);
        Assert.Equal(2, Regex.Matches(html, "name=\"id\" value=\"\\d+\"").Count);
        Assert.Contains("name=\"op\" value=\"down:2\"", html);
        Assert.Matches("name=\"op\" value=\"up:2\"[^>]*disabled", html);          // the first stop cannot move up
        Assert.Matches("name=\"op\" value=\"down:1\"[^>]*disabled", html);        // the last cannot move down
    }

    [Fact]
    public async Task A_print_layout_exists_and_the_print_button_needs_only_a_tiny_script_of_our_own()
    {
        var day = Today.AddDays(3);
        var (factory, client, _) = await SignedInAsync(new TourListDto([Stop(1, 11, "One", day)], [], []), At(11, "One", 36.1, -115.1));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");
        var css = await HtmlAsync(client, "/app.css");

        Assert.Contains("id=\"print-sheet\"", html);
        Assert.Contains("/print.js", html);
        Assert.Contains("@media print", css);
        Assert.Contains("Notes: ____", html);           // a line to write on, shown only on paper
    }

    [Fact]
    public async Task With_no_dated_tours_the_sheet_says_how_to_get_one()
    {
        var (factory, client, _) = await SignedInAsync(new TourListDto([], [], []));
        using var _f = factory;

        var html = await HtmlAsync(client, "/tour-sheet");

        Assert.Contains("No tours have a date yet", html);
        Assert.Contains("href=\"/tours\"", html);
    }

    [Fact]
    public async Task The_tours_page_links_to_the_sheet_when_something_is_coming_up()
    {
        var day = Today.AddDays(3);
        var (factory, client, _) = await SignedInAsync(new TourListDto([Stop(1, 11, "One", day)], [], []), At(11, "One", 36.1, -115.1));
        using var _f = factory;

        Assert.Contains("href=\"/tour-sheet\"", await HtmlAsync(client, "/tours"));
    }

    // ---------- the arrows

    [Fact]
    public async Task An_arrow_press_sends_the_new_order_to_the_api_and_comes_back_to_the_same_day()
    {
        var day = Today.AddDays(3);
        var tours = new TourListDto([Stop(1, 11, "South", day), Stop(2, 12, "North", day), Stop(3, 13, "Mid", day)], [], []);
        var (factory, client, api) = await SignedInAsync(tours, At(11, "South", 36.04, -115.04), At(12, "North", 36.28, -115.30), At(13, "Mid", 36.1, -115.1));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/tour-sheet", "/actions/tour-sheet/order",
            ("date", day.ToString("yyyy-MM-dd")), ("id", "2"), ("id", "3"), ("id", "1"), ("op", "down:2"));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/tour-sheet?date=" + day.ToString("yyyy-MM-dd"), r.Headers.Location!.OriginalString);
        Assert.Equal([3, 2, 1], (IReadOnlyList<int>)Assert.Single(api.Calls, c => c.Op == "tourorder").Arg!);
    }

    [Theory]
    [InlineData("not-a-date")]
    [InlineData("https://evil.example")]
    [InlineData("")]
    public async Task Only_a_real_date_is_put_back_in_the_address(string date)
    {
        var day = Today.AddDays(3);
        var (factory, client, _) = await SignedInAsync(new TourListDto([Stop(1, 11, "One", day)], [], []), At(11, "One", 36.1, -115.1));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/tour-sheet", "/actions/tour-sheet/order", ("date", date), ("id", "1"), ("id", "2"), ("op", "down:1"));

        Assert.Equal("/tour-sheet", r.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_move_that_makes_no_sense_changes_nothing_and_says_so()
    {
        var day = Today.AddDays(3);
        var (factory, client, api) = await SignedInAsync(new TourListDto([Stop(1, 11, "One", day)], [], []), At(11, "One", 36.1, -115.1));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/tour-sheet", "/actions/tour-sheet/order", ("date", day.ToString("yyyy-MM-dd")), ("op", "sideways:1"));

        Assert.Contains("err=", r.Headers.Location!.OriginalString);
        Assert.DoesNotContain(api.Calls, c => c.Op == "tourorder");
    }

    [Fact]
    public async Task The_apis_refusal_is_shown_on_the_same_day()
    {
        var day = Today.AddDays(3);
        var api = new FakeApi { Tours = new TourListDto([Stop(1, 11, "One", day)], [], []), List = new([At(11, "One", 36.1, -115.1)], 0, true, FakeApi.Ok(), "all") };
        var factory = new WebFactory(api);
        using var _f = factory;
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        var token = await Site.TokenFromAsync(client, "/tour-sheet");
        api.Fail = new ApiException(400, "One of those tours is not on your sheet. Reload the page and try again.");

        var r = await Site.PostWithTokenAsync(client, token, "/actions/tour-sheet/order", ("date", day.ToString("yyyy-MM-dd")), ("id", "1"), ("id", "2"), ("op", "down:1"));

        Assert.StartsWith("/tour-sheet?date=" + day.ToString("yyyy-MM-dd") + "&err=", r.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_finished_tour_from_months_ago_is_still_on_its_days_sheet()
    {
        var longAgo = Today.AddDays(-100);
        var old = Stop(1, 11, "Old Tour", longAgo, status: "done");
        var api = new FakeApi { Tours = new TourListDto([], [], []), SheetTours = [old], List = new([At(11, "Old Tour", 36.1, -115.1)], 0, true, FakeApi.Ok(), "all") };
        var factory = new WebFactory(api);
        using var _f = factory;
        var client = Site.Client(factory);
        await Site.SignInAsync(client);

        var html = await HtmlAsync(client, "/tour-sheet?date=" + longAgo.ToString("yyyy-MM-dd"));

        Assert.Contains("Old Tour", html);
        Assert.Contains(TourFormat.DayText(longAgo), html);
    }
}
