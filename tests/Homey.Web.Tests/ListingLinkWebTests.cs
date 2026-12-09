using System.Net;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class ListingLinkWebTests
{
    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi api)
    {
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> HtmlAsync(HttpClient c, string path) => await (await c.GetAsync(path)).Content.ReadAsStringAsync();

    [Fact]
    public async Task The_page_has_an_open_in_onehome_button_that_points_back_at_homey_and_never_contains_the_key()
    {
        var api = new FakeApi { Detail = Site.Detail(5) with { HasOneHomeLink = true } };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/home/5");

        Assert.Contains("href=\"/onehome/5\"", html);
        Assert.Contains("Open in OneHome", html);
        Assert.DoesNotContain("token=", html);
        Assert.DoesNotContain("portal.onehome.com", html);
        Assert.Contains("rel=\"noopener noreferrer\"", html);
    }

    [Fact]
    public async Task Pasted_listing_links_are_shown_as_buttons_that_open_in_a_new_tab_safely()
    {
        var api = new FakeApi { Detail = Site.Detail(5) with { Links = [new("Zillow", "https://www.zillow.com/homedetails/x/1_zpid/"), new("Redfin", "https://www.redfin.com/NV/x/home/2")] } };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/home/5");

        Assert.Contains("Open on Zillow", html);
        Assert.Contains("Open on Redfin", html);
        Assert.Contains("href=\"https://www.zillow.com/homedetails/x/1_zpid/\"", html);
        Assert.Contains("target=\"_blank\"", html);
        Assert.DoesNotContain("Open in OneHome", html);
    }

    [Fact]
    public async Task A_link_that_is_not_one_of_the_three_sites_is_never_shown_as_a_link()
    {
        var api = new FakeApi { Detail = Site.Detail(5) with { Links = [new("Zillow", "javascript:alert(1)"), new("Zillow", "https://evilzillow.com/x"), new("Zillow", "https://www.zillow.com/homedetails/x/1_zpid/?utm=1")] } };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await HtmlAsync(client, "/home/5");

        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("evilzillow", html);
        Assert.DoesNotContain("Listing links", html);
    }

    [Fact]
    public async Task A_home_with_no_links_has_no_links_section()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(5) });
        using var _f = factory;

        Assert.DoesNotContain("Listing links", await HtmlAsync(client, "/home/5"));
    }

    // ---------- the redirect

    [Fact]
    public async Task The_onehome_address_redirects_to_the_portal_and_is_marked_not_to_be_kept()
    {
        var api = new FakeApi { OneHomeUrl = "https://portal.onehome.com/en-US/property/aotf~1~GLVAR?token=example" };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var r = await client.GetAsync("/onehome/5");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("https://portal.onehome.com/en-US/property/aotf~1~GLVAR?token=example", r.Headers.Location!.OriginalString);
        Assert.Contains("no-store", r.Headers.CacheControl!.ToString());
        Assert.Contains(api.Calls, c => c.Op == "onehome" && c.Id == 5);
    }

    [Theory]
    [InlineData("https://evil.example/en-US/property/x?token=example")]
    [InlineData("http://portal.onehome.com/x?token=example")]
    [InlineData("https://portal.onehome.com.evil.example/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    public async Task Whatever_the_api_says_the_buyer_is_only_ever_sent_to_onehomes_own_site(string url)
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { OneHomeUrl = url });
        using var _f = factory;

        var r = await client.GetAsync("/onehome/5");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("/home/5?err=", r.Headers.Location!.OriginalString);
        Assert.DoesNotContain("example", r.Headers.Location.OriginalString);
    }

    [Fact]
    public async Task When_the_api_has_no_address_the_buyer_stays_on_the_home_with_its_message()
    {
        var api = new FakeApi();
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;
        api.Fail = new ApiException(404, "There is no OneHome link saved, so the page cannot be opened.");

        var r = await client.GetAsync("/onehome/5");

        Assert.StartsWith("/home/5?err=", r.Headers.Location!.OriginalString);
        Assert.Contains("no OneHome link saved", Uri.UnescapeDataString(r.Headers.Location.OriginalString));
    }
}
