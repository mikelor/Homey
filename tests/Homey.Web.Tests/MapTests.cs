using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Homey.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Homey.Web.Tests;

public class MapLinkTests
{
    [Fact]
    public void A_home_with_a_position_gets_links_to_that_exact_spot_in_three_map_apps()
    {
        var links = MapLinks.For(36.198765, -115.31234, "3320 Atterberry Ln");

        Assert.Equal(["Google Maps", "Apple Maps", "OpenStreetMap"], links.Select(l => l.Label));
        Assert.Contains("query=36.198765%2C-115.31234", links[0].Url);
        Assert.Contains("ll=36.198765%2C-115.31234", links[1].Url);
        Assert.Contains("mlat=36.198765&mlon=-115.31234", links[2].Url);
        Assert.All(links, l => Assert.StartsWith("https://", l.Url));
    }

    [Fact]
    public void A_home_with_no_position_falls_back_to_its_address_properly_escaped()
    {
        var links = MapLinks.For(null, null, "3320 Atterberry Ln & Co, Las Vegas");

        Assert.Equal(3, links.Count);
        Assert.Contains("3320%20Atterberry%20Ln%20%26%20Co%2C%20Las%20Vegas", links[0].Url);
        Assert.DoesNotContain("&Co", links[0].Url);
    }

    [Fact]
    public void An_impossible_position_is_ignored_in_favour_of_the_address()
    {
        var links = MapLinks.For(double.NaN, -115.3, "10 Main St");
        Assert.Contains("10%20Main%20St", links[0].Url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void No_position_and_no_address_means_no_links(string? address) => Assert.Empty(MapLinks.For(null, null, address));

    [Fact]
    public void The_links_carry_only_the_place_never_who_is_asking()
    {
        var all = string.Join(" ", MapLinks.For(36.2, -115.3, "10 Main St").Select(l => l.Url));
        Assert.DoesNotContain("Mike", all);
        Assert.DoesNotContain("token", all, StringComparison.OrdinalIgnoreCase);
    }
}

public class TileSourceTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static (TileSource Source, Handler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> respond, Action<TileOptions>? tweak = null)
    {
        var handler = new Handler(respond);
        var options = new TileOptions();
        tweak?.Invoke(options);
        return (new TileSource(new HttpClient(handler), options), handler);
    }

    private static HttpResponseMessage Ok(byte[]? body = null) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body ?? Png) };

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(10, 1023, 1023, true)]
    [InlineData(10, 1024, 0, false)]
    [InlineData(10, -1, 0, false)]
    [InlineData(10, 0, -1, false)]
    [InlineData(-1, 0, 0, false)]
    [InlineData(20, 0, 0, false)]
    [InlineData(19, 524287, 524287, true)]
    public void Only_tiles_inside_the_maps_grid_are_asked_for(int z, int x, int y, bool ok) => Assert.Equal(ok, TileSource.InRange(z, x, y, 19));

    [Fact]
    public async Task A_tile_is_fetched_once_from_the_provider_and_then_served_from_the_cache()
    {
        var (source, handler) = Make(_ => Ok());

        var first = await source.GetAsync(12, 701, 1635, default);
        var second = await source.GetAsync(12, 701, 1635, default);

        Assert.Equal(Png, first);
        Assert.Equal(Png, second);
        Assert.Equal(["https://tile.openstreetmap.org/12/701/1635.png"], handler.Requests.Select(r => r.AbsoluteUri));
    }

    [Fact]
    public async Task The_request_identifies_Homey_honestly_without_personal_details()
    {
        string? agent = null;
        var (source, _) = Make(r => { agent = r.Headers.UserAgent.ToString(); return Ok(); });

        await source.GetAsync(1, 0, 0, default);

        Assert.StartsWith("Homey/", agent);
    }

    [Fact]
    public async Task A_tile_outside_the_grid_is_never_requested()
    {
        var (source, handler) = Make(_ => Ok());

        Assert.Null(await source.GetAsync(5, 99, 0, default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Something_that_is_not_a_png_is_refused_whatever_the_server_says_it_is()
    {
        var (source, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>blocked</html>", Encoding.UTF8, "image/png") });

        Assert.Null(await source.GetAsync(3, 1, 1, default));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Found)]            // a redirect is a refusal, never followed
    public async Task A_provider_that_says_no_gives_no_tile_and_nothing_is_cached(HttpStatusCode status)
    {
        var (source, handler) = Make(_ => new HttpResponseMessage(status) { Headers = { Location = new Uri("https://169.254.169.254/x") } });

        Assert.Null(await source.GetAsync(3, 1, 1, default));
        Assert.Null(await source.GetAsync(3, 1, 1, default));
        Assert.Equal(2, handler.Requests.Count);    // it asked again, so a later success is not blocked by an earlier failure
    }

    [Fact]
    public async Task An_oversized_tile_is_refused()
    {
        var big = new byte[400_000];
        Array.Copy(Png, big, Png.Length);
        var (source, _) = Make(_ => Ok(big), o => o.MaxTileBytes = 300_000);

        Assert.Null(await source.GetAsync(3, 1, 1, default));
    }

    [Fact]
    public async Task A_network_failure_gives_no_tile_instead_of_an_error()
    {
        var (source, _) = Make(_ => throw new HttpRequestException("down"));

        Assert.Null(await source.GetAsync(3, 1, 1, default));
    }

    [Fact]
    public async Task No_more_than_two_requests_are_in_flight_at_once_however_many_tiles_are_asked_for()
    {
        var inFlight = 0;
        var worst = 0;
        var handler = new ConcurrencyHandler(async () =>
        {
            var now = Interlocked.Increment(ref inFlight);
            int seen;
            while ((seen = Volatile.Read(ref worst)) < now && Interlocked.CompareExchange(ref worst, now, seen) != seen) { }
            await Task.Delay(40);
            Interlocked.Decrement(ref inFlight);
        });
        using var source = new TileSource(new HttpClient(handler), new TileOptions());

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(x => source.GetAsync(5, x, 3, default)));

        Assert.All(results, r => Assert.NotNull(r));
        Assert.Equal(12, handler.Count);
        Assert.InRange(worst, 1, 2);       // the tile server's policy: at most two connections at a time
    }

    private sealed class ConcurrencyHandler(Func<Task> work) : HttpMessageHandler
    {
        private int _count;
        public int Count => _count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _count);
            await work();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]) };
        }
    }

    [Fact]
    public async Task A_provider_address_that_is_not_https_is_never_used()
    {
        var (source, handler) = Make(_ => Ok(), o => o.UrlTemplate = "http://tiles.example/{z}/{x}/{y}.png");

        Assert.Null(await source.GetAsync(3, 1, 1, default));
        Assert.Empty(handler.Requests);
    }
}

public class MapPageTests
{
    private sealed class FakeTiles(byte[]? tile) : ITileSource
    {
        public List<(int Z, int X, int Y)> Asked { get; } = [];
        public Task<byte[]?> GetAsync(int z, int x, int y, CancellationToken ct) { Asked.Add((z, x, y)); return Task.FromResult(tile); }
    }

    private static HomeCardDto At(int id, string name, string stage, double? lat, double? lon) =>
        Site.Card(id, name, stage: stage) with { Latitude = lat, Longitude = lon };

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi api, ITileSource? tiles = null)
    {
        var factory = new WebFactory(api, tiles: tiles);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> HtmlAsync(HttpClient c, string path) => await (await c.GetAsync(path)).Content.ReadAsStringAsync();

    [Fact]
    public async Task The_map_page_embeds_the_pins_as_data_loads_only_its_own_scripts_and_lists_the_homes()
    {
        var api = new FakeApi { List = new([At(1, "Pink Spa", "needs_review", 36.19, -115.31), At(2, "Blue Door", "want_to_tour", 36.2, -115.2)], 0, true, FakeApi.Ok(), "current") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/map");

        Assert.Contains("id=\"map\"", html);
        Assert.Contains("id=\"map-data\"", html);
        Assert.Contains("\"lat\":36.19", html);
        Assert.Contains("/lib/leaflet/leaflet.js", html);
        Assert.Contains("/map.js", html);
        Assert.DoesNotContain("unpkg", html);
        Assert.DoesNotContain("openstreetmap.org/", html.Replace("&copy; OpenStreetMap contributors", ""));   // the page never points the browser at a tile server
        Assert.Contains("href=\"/home/1\"", html);
        Assert.Contains("2 homes on the map", html);
        Assert.Contains("swatch s-needs_review", html);
        Assert.Contains("swatch s-want_to_tour", html);
    }

    [Fact]
    public async Task Every_pin_has_a_number_and_the_list_below_is_numbered_the_same_way_in_the_same_order()
    {
        var api = new FakeApi { List = new([At(10, "Alpha", "want_to_tour", 36.19, -115.31), At(11, "No Spot", "new_candidate", null, null), At(12, "Bravo", "needs_review", 36.2, -115.2), At(13, "Charlie", "toured_candidate", 36.21, -115.1)], 0, true, FakeApi.Ok(), "current") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/map");
        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        // The pins: 1, 2, 3 in list order (the home with no location is left out and takes no number).
        Assert.Matches("\"n\":1,\"id\":10,.*\"n\":2,\"id\":12,.*\"n\":3,\"id\":13,", data);
        Assert.DoesNotContain("\"id\":11", data);

        // The list: an ordered list, numbered 1, 2, 3 to match, with the same homes in the same order.
        var items = Regex.Matches(html, @"<li value=""(\d+)""><div class=""map-item"">\s*(?:<a[^>]*><img[^>]*></a>\s*)?<span class=""map-row""><a href=""/home/(\d+)""").Select(m => (n: int.Parse(m.Groups[1].Value), id: int.Parse(m.Groups[2].Value))).ToList();
        Assert.Equal([(1, 10), (2, 12), (3, 13)], items);
        Assert.Contains("<ol class=\"map-list\">", html);
        Assert.DoesNotContain("<ul class=\"map-list\">", html);
    }

    [Fact]
    public async Task The_numbers_follow_the_chosen_list_so_the_review_map_starts_again_at_one()
    {
        var api = new FakeApi { List = new([At(21, "Only Review", "needs_review", 36.1, -115.1)], 0, true, FakeApi.Ok(), "review") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/map?view=review");

        Assert.Matches(@"<li value=""1""><div class=""map-item"">\s*(?:<a[^>]*><img[^>]*></a>\s*)?<span class=""map-row""><a href=""/home/21""", html);
        Assert.Contains("\"n\":1,\"id\":21", html);
    }

    [Fact]
    public async Task The_pins_are_numbered_badges_coloured_by_stage_with_the_same_colours_as_the_legend()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi());
        using var _f = factory;
        var js = await HtmlAsync(client, "/map.js");
        var css = await HtmlAsync(client, "/app.css");

        // One kind of pin, a numbered badge; the old plain dots are gone.
        Assert.Contains("stop-badge", js);
        Assert.DoesNotContain("circleMarker", js);
        // On the map page the badge takes the stage's class; on the tour-day sheet (which asks for a route line) it keeps the brand colour.
        Assert.Contains("!data.route", js);
        Assert.Contains("' s-' + p.stage", js);

        // Every stage colour in the legend has the same colour for the badge (so a pin and its legend entry can never disagree).
        var stages = Regex.Matches(css, @"\.swatch\.s-([a-z_]+)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(stages.Count >= 9);
        foreach (var stage in stages)
        {
            var swatch = ColourOf(css, ".swatch.s-" + stage);
            var badge = ColourOf(css, ".stop-badge.s-" + stage);
            Assert.True(swatch is not null && badge is not null, "no colour for " + stage);
            Assert.Equal(swatch, badge);
        }
    }

    [Fact]
    public async Task Pin_numbers_stay_readable_white_text_on_a_colour_dark_enough_for_it()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi());
        using var _f = factory;
        var css = await HtmlAsync(client, "/app.css");

        foreach (var stage in new[] { "new_candidate", "needs_review", "want_to_tour", "toured_candidate", "want_to_offer", "passed" })
        {
            var colour = ColourOf(css, ".stop-badge.s-" + stage)!;
            Assert.True(Contrast(colour, "#ffffff") >= 3.4, $"{stage} {colour} is too pale for white numbers");     // bold 14px text on a 30px badge
        }
    }

    private static string? ColourOf(string css, string selector)
    {
        // The colour of the rule whose selector list includes this selector (selectors can share a rule). Comments are dropped first.
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{\s*background:\s*(#[0-9a-fA-F]{6})\s*;\s*\}"))
            if (rule.Groups[1].Value.Split(',').Select(x => x.Trim()).Contains(selector)) return rule.Groups[2].Value.ToLowerInvariant();
        return null;
    }

    private static double Contrast(string a, string b)
    {
        static double Lum(string hex)
        {
            static double Ch(int v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(Convert.ToInt32(hex[1..3], 16)) + 0.7152 * Ch(Convert.ToInt32(hex[3..5], 16)) + 0.0722 * Ch(Convert.ToInt32(hex[5..7], 16));
        }
        var (hi, lo) = (Math.Max(Lum(a), Lum(b)), Math.Min(Lum(a), Lum(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    [Fact]
    public async Task Homes_without_a_location_are_named_and_left_off_the_map()
    {
        var api = new FakeApi { List = new([At(1, "Has A Spot", "new_candidate", 36.19, -115.31), At(2, "No Spot Yet", "new_candidate", null, null)], 0, true, FakeApi.Ok(), "current") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/map");

        Assert.Contains("1 home has no location yet", html);
        Assert.Contains("No Spot Yet", html);
        Assert.Contains("1 home on the map", html);
        Assert.DoesNotContain("\"name\":\"No Spot Yet\"", html);
    }

    [Fact]
    public async Task A_nickname_leads_the_list_entry_and_the_pin_data_and_is_left_out_when_there_is_none()
    {
        var api = new FakeApi { List = new([At(1, "Pink Spa", "new_candidate", 36.19, -115.31), At(2, "5 Plain St", "new_candidate", 36.2, -115.3) with { Nickname = null, Address = "5 Plain St, Las Vegas" }], 0, true, FakeApi.Ok(), "current") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/map");
        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        Assert.Contains(">Pink Spa · 9537 Wooden Pier Way, Las Vegas</a>", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains(">5 Plain St</a>", html);
        Assert.Contains("\"nickname\":\"Pink Spa\"", data);
        Assert.Contains("\"nickname\":null", data);
    }

    [Fact]
    public async Task A_home_name_can_never_close_the_data_block_or_start_markup()
    {
        var api = new FakeApi { List = new([At(1, "</script><img src=x onerror=alert(1)>", "new_candidate", 36.19, -115.31)], 0, true, FakeApi.Ok(), "current") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/map");
        var data = Regex.Match(html, "<script type=\"application/json\" id=\"map-data\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

        Assert.DoesNotContain("<", data);
        Assert.DoesNotContain("<img src=x", html);
    }

    [Theory]
    [InlineData("review", "review")]
    [InlineData("tour", "tour")]
    [InlineData("nonsense", "current")]
    [InlineData(null, "current")]
    public async Task The_map_shows_the_chip_it_was_opened_from_and_only_known_chips(string? view, string asked)
    {
        var api = new FakeApi();
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        await client.GetAsync(view is null ? "/map" : "/map?view=" + view);

        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == asked);
    }

    [Fact]
    public async Task The_homes_list_links_to_the_map_for_the_chip_being_shown()
    {
        var api = new FakeApi { List = new([At(1, "One", "needs_review", 36.1, -115.1)], 0, true, FakeApi.Ok(), "review") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=review");

        Assert.Contains("href=\"/map?view=review\"", html);
    }

    [Fact]
    public async Task A_home_page_has_map_links_and_a_link_to_its_pin_when_it_has_a_position()
    {
        var api = new FakeApi { Detail = Site.Detail(5) with { Latitude = 36.19, Longitude = -115.31 } };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/home/5");

        Assert.Contains("Where it is", html);
        Assert.Contains("href=\"/map?view=all&amp;home=5\"", html);       // one level of encoding, so the browser reads &home=5
        Assert.DoesNotContain("&amp;amp;", html);
        Assert.Contains("Google Maps", html);
        Assert.Contains("rel=\"noopener noreferrer\"", html);
    }

    [Fact]
    public async Task The_location_section_shows_even_when_the_home_has_only_one_price_reading_and_so_no_price_history_section()
    {
        var one = Site.Detail(5) with { Latitude = 36.19, Longitude = -115.31, PriceHistory = [new PricePointDto(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), 500000m, "active")] };
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = one });
        using var _f = factory;

        var html = await HtmlAsync(client, "/home/5");

        Assert.DoesNotContain("Price history", html);
        Assert.Contains("Where it is", html);
        Assert.Contains("See it on the map", html);
    }

    [Fact]
    public async Task A_home_page_without_a_position_still_offers_address_links_but_no_pin_link()
    {
        var api = new FakeApi { Detail = Site.Detail(5) };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/home/5");

        Assert.Contains("Where it is", html);
        Assert.DoesNotContain("See it on the map", html);
    }

    // ---------- tiles

    [Fact]
    public async Task The_real_app_has_one_tile_source_so_its_cache_and_connection_limit_are_shared_by_every_request()
    {
        using var factory = new WebFactory(new FakeApi());          // no test double for tiles: the real registration
        using var _client = factory.CreateClient();

        var first = factory.Services.GetRequiredService<ITileSource>();
        var second = factory.Services.GetRequiredService<ITileSource>();
        using var scope = factory.Services.CreateScope();
        var third = scope.ServiceProvider.GetRequiredService<ITileSource>();

        Assert.Same(first, second);
        Assert.Same(first, third);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_tile_is_served_to_a_signed_in_buyer_with_a_private_cache()
    {
        var tiles = new FakeTiles([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9]);
        var (factory, client, _) = await SignedInAsync(new FakeApi(), tiles);
        using var _f = factory;

        var r = await client.GetAsync("/tiles/12/701/1635.png");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/png", r.Content.Headers.ContentType!.MediaType);
        Assert.Contains("private", r.Headers.CacheControl!.ToString());
        Assert.Equal([(12, 701, 1635)], tiles.Asked);
    }

    [Fact]
    public async Task A_tile_that_is_not_available_is_a_plain_not_found()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi(), new FakeTiles(null));
        using var _f = factory;

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/tiles/3/1/1.png")).StatusCode);
    }

    [Fact]
    public async Task Tile_addresses_that_are_not_numbers_do_not_reach_the_tile_source()
    {
        var tiles = new FakeTiles([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var (factory, client, _) = await SignedInAsync(new FakeApi(), tiles);
        using var _f = factory;

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/tiles/a/b/c.png")).StatusCode);
        Assert.Empty(tiles.Asked);
    }


}
