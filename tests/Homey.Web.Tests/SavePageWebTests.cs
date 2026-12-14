using System.Net;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class SavePageWebTests
{
    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi api)
    {
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    [Fact]
    public async Task A_home_with_live_photos_has_a_save_button_that_goes_through_homey_and_the_script_that_shows_progress()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(5) with { HasOneHomeLink = true } });
        using var _f = factory;

        var html = await client.GetStringAsync("/home/5");

        Assert.Contains("action=\"/home/5/page.html\"", html);
        Assert.Contains("Save as HTML", html);
        Assert.Matches("<input type=\"checkbox\" name=\"photos\" value=\"only\"[^>]*/?>\\s*Pictures only", html);
        Assert.DoesNotContain("checked", html);                            // the whole page is the default
        Assert.Matches("<script src=\"/save\\.js[^\"]*\"", html);
        Assert.DoesNotContain("token=", html);
    }

    [Fact]
    public async Task When_it_cannot_be_saved_the_button_is_disabled_with_the_reason()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(5) with { HasOneHomeLink = true, SavePageUnavailable = "This listing has ended, so OneHome no longer shows its photos." } });
        using var _f = factory;

        var html = await client.GetStringAsync("/home/5");

        Assert.Matches("<button[^>]*disabled[^>]*>Save as HTML</button>", html);
        Assert.Contains("This listing has ended", html);
        Assert.DoesNotContain("page.html", html);
    }

    [Fact]
    public async Task A_home_with_no_onehome_listing_shows_no_save_section()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(5) with { HasOneHomeLink = false } });
        using var _f = factory;

        Assert.DoesNotContain("Save as HTML", await client.GetStringAsync("/home/5"));
    }

    [Fact]
    public async Task The_file_comes_back_as_a_download_that_is_not_kept()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await client.GetAsync("/home/5/page.html");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/html", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal("3454-ceremony-dr.html", r.Content.Headers.ContentDisposition!.FileName);
        Assert.Contains("no-store", r.Headers.CacheControl!.ToString());
        Assert.Contains(api.Calls, c => c.Op == "savedpage" && c.Id == 5);
    }

    [Fact]
    public async Task Pictures_only_is_passed_on_to_the_api_and_the_default_is_the_whole_page()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        await client.GetAsync("/home/5/page.html?photos=only");
        await client.GetAsync("/home/5/page.html");
        await client.GetAsync("/home/5/page.html?photos=other");

        Assert.Equal([true, false, false], api.Calls.Where(c => c.Op == "savedpage").Select(c => (bool)c.Arg!).ToList());
    }

    [Fact]
    public async Task A_refusal_sends_the_buyer_back_to_the_home_with_the_reason()
    {
        var api = new FakeApi();
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;
        api.Fail = new ApiException(409, "OneHome has no photos for this listing, so there is nothing to save.");

        var r = await client.GetAsync("/home/5/page.html");

        Assert.StartsWith("/home/5?err=", r.Headers.Location!.OriginalString);
        Assert.Contains("no photos", Uri.UnescapeDataString(r.Headers.Location.OriginalString));
    }

    [Fact]
    public async Task Signed_out_visitors_cannot_fetch_it()
    {
        using var factory = new WebFactory(new FakeApi());
        var r = await Site.Client(factory).GetAsync("/home/5/page.html");

        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
    }
}
