using System.Net;
using Homey.Contracts;

namespace Homey.Web.Tests;

public class PhotoWebTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi api)
    {
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    [Fact]
    public async Task A_saved_photo_is_served_to_a_signed_in_buyer_with_a_private_cache()
    {
        var api = new FakeApi();
        api.Photos[7] = (Jpeg, "image/jpeg");
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var r = await client.GetAsync("/photo/7");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/jpeg", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Jpeg, await r.Content.ReadAsByteArrayAsync());
        Assert.Contains("private", r.Headers.CacheControl!.ToString());
        Assert.DoesNotContain("public", r.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task A_home_with_no_photo_is_a_plain_not_found()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/photo/7")).StatusCode);
    }

    [Fact]
    public async Task The_home_list_shows_a_thumbnail_only_for_homes_that_have_a_photo()
    {
        var api = new FakeApi { List = new([Site.Card(1, "With Photo") with { HasPhoto = true }, Site.Card(2, "Without Photo")], 0, true, FakeApi.Ok(), "active") };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await (await client.GetAsync("/")).Content.ReadAsStringAsync();

        Assert.Contains("src=\"/photo/1\"", html);
        Assert.DoesNotContain("/photo/2", html);
    }

    [Fact]
    public async Task A_home_page_shows_its_photo_at_the_top_only_when_it_has_one()
    {
        var api = new FakeApi { Detail = Site.Detail(3) with { HasPhoto = true } };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;
        Assert.Contains("src=\"/photo/3\"", await (await client.GetAsync("/home/3")).Content.ReadAsStringAsync());

        api.Detail = Site.Detail(3);
        Assert.DoesNotContain("/photo/", await (await client.GetAsync("/home/3")).Content.ReadAsStringAsync());
    }
}
