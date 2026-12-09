using System.Net;
using System.Text.RegularExpressions;
using Homey.Contracts;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace Homey.Web.Tests;

public class MapThumbTests
{
    [Fact]
    public void A_place_gets_the_one_tile_that_holds_it_with_the_pin_inside_the_window()
    {
        // A home near Summerlin, Las Vegas. The tile (and the position inside it) were worked out separately with the standard web map tile formula:
        // x = 737.58948, y = 1606.82645 at zoom 12 (about 2 miles across the window), so tile 737, 1606 with the home at pixel (150.91, 211.57) of its 256-pixel tile.
        var thumb = MapThumb.For(36.1147, -115.1728)!;

        Assert.Equal((12, 737, 1606), (thumb.Zoom, thumb.TileX, thumb.TileY));
        Assert.InRange(thumb.PinX, 0, MapThumb.ViewWidth);
        Assert.InRange(thumb.PinY, 0, MapThumb.ViewHeight);
        Assert.Equal("/tiles/12/737/1606.png", thumb.TileUrl);
        // The window wants to be centred on (150.91, 211.57) but may not pass the tile's right edge (256 - 224 = 32) or bottom edge (256 - 168 = 88),
        // so the pin sits right of and below centre.
        Assert.Equal(32.0, thumb.ViewLeft, 3);
        Assert.Equal(150.91 - 32.0, thumb.PinX, 2);
        Assert.Equal(88.0, thumb.ViewTop, 3);
        Assert.Equal(211.57 - 88.0, thumb.PinY, 2);
    }

    [Fact]
    public void The_window_never_runs_off_its_tile_so_the_picture_is_never_blank()
    {
        // Sweep a stretch of the valley so that homes land everywhere inside tiles, including right on the edges.
        for (var lat = 36.0; lat < 36.3; lat += 0.0037)
        for (var lon = -115.4; lon < -115.0; lon += 0.0041)
        {
            var t = MapThumb.For(lat, lon)!;
            Assert.InRange(t.ViewLeft, 0, MapThumb.TileSize - MapThumb.ViewWidth);
            Assert.InRange(t.ViewTop, 0, MapThumb.TileSize - MapThumb.ViewHeight);
            Assert.InRange(t.PinX, 0, MapThumb.ViewWidth);       // and the pin is always inside what is shown
            Assert.InRange(t.PinY, 0, MapThumb.ViewHeight);
        }
    }

    [Fact]
    public void A_home_in_the_middle_of_a_tile_has_the_pin_in_the_middle_of_the_picture()
    {
        // Find a position exactly at the middle of a tile: pixel (128, 128) of tile (737, 1606).
        const int n = 1 << MapThumb.ZoomLevel;
        var lon = (737 + 0.5) / n * 360.0 - 180.0;
        var lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * (1606 + 0.5) / n))) * 180.0 / Math.PI;

        var t = MapThumb.For(lat, lon)!;

        Assert.Equal(MapThumb.ViewWidth / 2.0, t.PinX, 3);
        Assert.Equal(MapThumb.ViewHeight / 2.0, t.PinY, 3);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(36.1, null)]
    [InlineData(null, -115.1)]
    [InlineData(90.0, 0.0)]
    [InlineData(-89.0, 10.0)]
    [InlineData(36.1, 200.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(1.0, double.PositiveInfinity)]
    public void A_missing_or_impossible_position_gives_no_thumbnail(double? lat, double? lon) => Assert.Null(MapThumb.For(lat, lon));
}

public class AssetUrlsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "homey-assets-" + Guid.NewGuid().ToString("N"));

    public AssetUrlsTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Env(string root) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new PhysicalFileProvider(root);
        public string ApplicationName { get; set; } = "Test";
        public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(root);
        public string ContentRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Development";
    }

    private AssetUrls Make() => new(new Env(_root));

    [Fact]
    public void A_file_gets_an_address_with_a_version_taken_from_its_contents()
    {
        File.WriteAllText(Path.Combine(_root, "app.css"), "body { color: red }");

        var url = Make().Url("app.css");

        Assert.Matches("^/app\\.css\\?v=[0-9a-f]{10}$", url);
        Assert.Equal(url, Make().Url("/app.css"));             // with or without the leading slash
    }

    [Fact]
    public void The_version_changes_when_the_file_changes_and_not_otherwise()
    {
        var path = Path.Combine(_root, "app.css");
        File.WriteAllText(path, "body { color: red }");
        var assets = Make();
        var first = assets.Url("app.css");
        Assert.Equal(first, assets.Url("app.css"));            // same contents, same version

        File.WriteAllText(path, "body { color: blue; }");      // different length, so the change is seen at once
        var second = assets.Url("app.css");

        Assert.NotEqual(first, second);
        File.WriteAllText(path, "body { color: red }");
        Assert.Equal(first, assets.Url("app.css"));            // back to the old contents, back to the old version
    }

    [Fact]
    public void A_file_in_a_folder_is_versioned_too()
    {
        Directory.CreateDirectory(Path.Combine(_root, "lib", "leaflet"));
        File.WriteAllText(Path.Combine(_root, "lib", "leaflet", "leaflet.js"), "var L;");

        Assert.Matches("^/lib/leaflet/leaflet\\.js\\?v=[0-9a-f]{10}$", Make().Url("lib/leaflet/leaflet.js"));
    }

    [Theory]
    [InlineData("missing.css", "/missing.css")]
    [InlineData("../secret.txt", "/../secret.txt")]
    [InlineData("a/../../b.css", "/a/../../b.css")]
    [InlineData("app.css?x=1", "/app.css?x=1")]
    [InlineData("a\\b.css", "/a\\b.css")]
    public void A_missing_file_or_an_odd_path_gets_the_plain_address_and_never_an_error(string path, string expected) => Assert.Equal(expected, Make().Url(path));
}

public class CardMediaPageTests
{
    private static HomeCardDto Home(int id, string name, bool photo = true, bool oneHome = true, double? lat = 36.1147, double? lon = -115.1728) =>
        Site.Card(id, name, stage: "needs_review") with { HasPhoto = photo, HasOneHomeLink = oneHome, Latitude = lat, Longitude = lon };

    private static async Task<(WebFactory Factory, HttpClient Client)> SignedInAsync(params HomeCardDto[] homes)
    {
        var factory = new WebFactory(new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), "review") });
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client);
    }

    private static async Task<string> CardAsync(HttpClient c)
    {
        var html = await (await c.GetAsync("/?view=review")).Content.ReadAsStringAsync();
        return Regex.Match(html, "<div class=\"card\">.*?<a class=\"card-main\"", RegexOptions.Singleline).Value;
    }

    [Fact]
    public async Task The_picture_opens_the_home_in_onehome_in_a_new_tab_through_homey_never_with_the_key_in_the_page()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Pink Spa"));
        using var _f = factory;

        var media = await CardAsync(client);

        Assert.Matches("<a href=\"/onehome/7\" target=\"_blank\" rel=\"noopener noreferrer\"[^>]*>\\s*<img class=\"thumb\" src=\"/photo/7\"", media);
        Assert.DoesNotContain("token=", media);
        Assert.DoesNotContain("portal.onehome.com", media);
    }

    [Fact]
    public async Task A_picture_for_a_home_onehome_does_not_have_opens_the_home_here_not_in_a_new_tab()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Pink Spa", oneHome: false));
        using var _f = factory;

        var media = await CardAsync(client);

        Assert.Matches("<a href=\"/home/7\"[^>]*>\\s*<img class=\"thumb\"", media);
        Assert.DoesNotContain("/onehome/7", media);
        Assert.DoesNotContain("target=", Regex.Match(media, "<a href=\"/home/7\"[^>]*>").Value);
    }

    [Fact]
    public async Task The_map_thumbnail_shows_the_home_s_tile_with_a_pin_and_opens_google_maps_in_a_new_tab()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Pink Spa"));
        using var _f = factory;

        var media = await CardAsync(client);

        Assert.Matches("<a href=\"https://www\\.google\\.com/maps/search/\\?api=1&amp;query=36\\.1147%2C-115\\.1728\" target=\"_blank\" rel=\"noopener noreferrer\"", media);
        Assert.Contains("<svg class=\"mapthumb\" viewBox=\"0 0 224 168\"", media);
        Assert.Contains("href=\"/tiles/12/737/1606.png\"", media);       // the tile comes through Homey, never from a tile server
        Assert.Contains("class=\"mapthumb-pin\"", media);
    }

    [Fact]
    public async Task The_card_shows_the_beds_baths_and_square_feet_when_known_and_nothing_when_not()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Pink Spa") with { Beds = 4, Baths = 3, SquareFeet = 2262 }, Home(8, "Plain") with { SquareFeet = null });
        using var _f = factory;

        var html = System.Net.WebUtility.HtmlDecode(await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync());

        Assert.Contains("<div class=\"facts\">4 bd · 3 ba · 2,262 sq ft</div>", html);
        Assert.Equal(1, Regex.Matches(html, "class=\"facts\"").Count);
        Assert.Contains("class=\"cards homes-grid\"", html);
    }

    [Fact]
    public async Task A_home_with_no_location_yet_has_its_picture_but_no_map_thumbnail()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Pink Spa", lat: null, lon: null));
        using var _f = factory;

        var media = await CardAsync(client);

        Assert.Contains("class=\"thumb\"", media);
        Assert.DoesNotContain("mapthumb", media);
        Assert.DoesNotContain("google.com", media);
    }

    [Fact]
    public async Task A_home_with_no_picture_still_gets_its_map_and_a_home_with_neither_gets_no_media_column()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Map Only", photo: false), Home(8, "Bare", photo: false, lat: null, lon: null));
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync();
        var cards = Regex.Matches(html, "<div class=\"card\">.*?<a class=\"card-main\"", RegexOptions.Singleline).Select(m => m.Value).ToList();

        Assert.Contains("mapthumb", cards[0]);
        Assert.DoesNotContain("class=\"thumb\"", cards[0]);
        Assert.DoesNotContain("class=\"media\"", cards[1]);
    }

    [Fact]
    public async Task The_media_links_are_beside_the_cards_main_link_never_inside_it_and_use_no_inline_styles()
    {
        var (factory, client) = await SignedInAsync(Home(7, "Pink Spa"));
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync();
        var main = Regex.Match(html, "<a class=\"card-main\".*?</a>", RegexOptions.Singleline).Value;
        var card = Regex.Match(html, "<div class=\"card-wrap.*?<div class=\"quick\">", RegexOptions.Singleline).Value;

        Assert.DoesNotContain("<a ", main.Substring(5));                        // an anchor inside an anchor is invalid HTML
        Assert.DoesNotContain("<svg", main);
        Assert.DoesNotContain(" style=", card);                                  // the page's security policy blocks style attributes
    }

    [Fact]
    public async Task The_home_list_and_the_home_page_names_are_safe_in_the_labels()
    {
        const string evil = "\"><script>alert(1)</script>";
        var (factory, client) = await SignedInAsync(Home(7, evil));
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("<script>alert(1)</script>", html);
    }
}

public class StaticFileCachingTests
{
    private static async Task<(WebFactory Factory, HttpClient Client)> StartAsync()
    {
        var factory = new WebFactory(new FakeApi());
        return (factory, Site.Client(factory));
    }

    [Fact]
    public async Task Every_page_links_its_stylesheet_with_a_version_of_its_contents()
    {
        var (factory, client) = await StartAsync();
        using var _f = factory;

        var html = await (await client.GetAsync("/signin")).Content.ReadAsStringAsync();

        Assert.Matches("<link rel=\"stylesheet\" href=\"/app\\.css\\?v=[0-9a-f]{10}\"", html);
    }

    [Fact]
    public async Task A_versioned_file_may_be_kept_for_a_year_and_an_unversioned_one_must_be_rechecked()
    {
        var (factory, client) = await StartAsync();
        using var _f = factory;
        var html = await (await client.GetAsync("/signin")).Content.ReadAsStringAsync();
        var versioned = Regex.Match(html, "href=\"(/app\\.css\\?v=[0-9a-f]{10})\"").Groups[1].Value;

        var withVersion = await client.GetAsync(versioned);
        var without = await client.GetAsync("/app.css");

        Assert.Equal(HttpStatusCode.OK, withVersion.StatusCode);
        Assert.Contains("immutable", withVersion.Headers.CacheControl!.ToString());
        Assert.Contains("max-age=31536000", withVersion.Headers.CacheControl!.ToString());
        Assert.Contains("no-cache", without.Headers.CacheControl!.ToString());
        Assert.DoesNotContain("immutable", without.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_version_in_the_page_is_the_hash_of_the_file_actually_served()
    {
        var (factory, client) = await StartAsync();
        using var _f = factory;
        var html = await (await client.GetAsync("/signin")).Content.ReadAsStringAsync();
        var version = Regex.Match(html, "app\\.css\\?v=([0-9a-f]{10})").Groups[1].Value;

        var served = await (await client.GetAsync("/app.css")).Content.ReadAsByteArrayAsync();

        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(served))[..10].ToLowerInvariant(), version);
    }
}
