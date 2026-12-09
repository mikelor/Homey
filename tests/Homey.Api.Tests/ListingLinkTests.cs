using System.Net;
using System.Net.Http.Json;
using Homey.Api;
using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

public class ListingSitesTests
{
    [Theory]
    [InlineData("https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/12345678_zpid/?utm_source=x#photos", "Zillow", "https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/12345678_zpid/")]
    [InlineData("http://zillow.com/homedetails/x/1_zpid/", "Zillow", "https://zillow.com/homedetails/x/1_zpid/")]
    [InlineData("https://www.redfin.com/NV/Las-Vegas/3320-Atterberry-Ln-89141/home/12345?sort=1", "Redfin", "https://www.redfin.com/NV/Las-Vegas/3320-Atterberry-Ln-89141/home/12345")]
    [InlineData("https://m.realtor.com/realestateandhomes-detail/3320-Atterberry-Ln_Las-Vegas_NV_89141_M12345-67890", "Realtor.com", "https://m.realtor.com/realestateandhomes-detail/3320-Atterberry-Ln_Las-Vegas_NV_89141_M12345-67890")]
    [InlineData("  https://WWW.ZILLOW.COM/homedetails/x/1_zpid/  ", "Zillow", "https://www.zillow.com/homedetails/x/1_zpid/")]
    public void A_link_to_one_of_the_three_sites_is_kept_tidied_to_https_with_no_query_or_fragment(string pasted, string site, string kept) =>
        Assert.Equal((site, kept), ListingSites.Recognise(pasted));

    [Theory]
    [InlineData("https://evilzillow.com/homedetails/x/1_zpid/")]
    [InlineData("https://zillow.com.evil.example/homedetails/x/1_zpid/")]
    [InlineData("https://notredfin.com/x")]
    [InlineData("https://user:pw@www.zillow.com/homedetails/x/1_zpid/")]
    [InlineData("ftp://www.zillow.com/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///c:/windows/win.ini")]
    [InlineData("www.zillow.com/homedetails/x/1_zpid/")]
    [InlineData("https://169.254.169.254/latest")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_is_not_kept(string? pasted) => Assert.Null(ListingSites.Recognise(pasted));

    [Fact]
    public void A_very_long_link_is_not_kept()
    {
        Assert.Null(ListingSites.Recognise("https://www.zillow.com/" + new string('a', 600)));
    }

    [Theory]
    [InlineData("https://www.zillow.com/homedetails/x/1_zpid/", true)]
    [InlineData("https://www.zillow.com/homedetails/x/1_zpid/?utm=1", false)]      // a stored link is already tidy; anything else is not shown
    [InlineData("https://evilzillow.com/x", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public void A_stored_link_is_checked_again_before_it_is_shown(string? stored, bool shown) => Assert.Equal(shown, ListingSites.IsAllowed(stored));

    [Theory]
    [InlineData("https://evilzillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/")]
    [InlineData("https://zillow.com.evil.example/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/")]
    [InlineData("https://notredfin.com/NV/Las-Vegas/3320-Atterberry-Ln-89141/home/12345")]
    [InlineData("https://fakerealtor.com/realestateandhomes-detail/3320-Atterberry-Ln_Las-Vegas_NV_89141_M12345-67890")]
    [InlineData("https://user:pw@www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/")]
    public void A_look_alike_site_is_refused_before_any_address_is_read_from_its_link(string link)
    {
        Assert.False(ListingInputParser.TryParse(link, out var input, out var error));
        Assert.Null(input);
        Assert.Contains("Zillow, Redfin and Realtor.com", error);
    }

    [Theory]
    [InlineData("https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/", "Zillow")]
    [InlineData("https://www.redfin.com/NV/Las-Vegas/3320-Atterberry-Ln-89141/home/12345", "Redfin")]
    [InlineData("https://www.realtor.com/realestateandhomes-detail/3320-Atterberry-Ln_Las-Vegas_NV_89141_M12345-67890", "Realtor.com")]
    [InlineData("https://m.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/", "Zillow")]
    public void The_real_sites_still_give_their_address_and_their_kept_link(string link, string site)
    {
        Assert.True(ListingInputParser.TryParse(link, out var input, out _));
        Assert.Equal("3320", input!.StreetNumber);
        Assert.Equal(site, input.SourceSite);
        Assert.StartsWith("https://", input.SourceUrl);
    }

    [Fact]
    public void The_parser_keeps_a_pasted_link_and_nothing_for_an_address_or_mls_number()
    {
        Assert.True(ListingInputParser.TryParse("https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/?x=1", out var fromLink, out _));
        Assert.Equal(("Zillow", "https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/"), (fromLink!.SourceSite, fromLink.SourceUrl));
        Assert.Equal("3320", fromLink.StreetNumber);

        Assert.True(ListingInputParser.TryParse("3320 Atterberry Ln", out var address, out _));
        Assert.Null(address!.SourceUrl);
        Assert.True(ListingInputParser.TryParse("2821775", out var mls, out _));
        Assert.Null(mls!.SourceUrl);
    }
}

[Collection("postgres")]
public class ListingLinkEndpointTests(PostgresFixture pg)
{
    private const string Token = "TEST-AGENT-KEY";
    private const string Magic = "https://portal.onehome.com/en-US/properties/map?token=" + Token;

    private sealed class FakeOneHome(params ListingSuggestion[] hits) : IOneHomeClient
    {
        public Task<IReadOnlyList<Connectors.OneHome.ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Connectors.OneHome.ListingSnapshot>>([]);
        public Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default) => throw new InvalidOperationException("not used");
        public Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ListingSuggestion>>(hits);
    }

    private static ListingSuggestion Hit(string mls, string number, string street) => new($"aotf~{mls}0~GLVAR", mls, number, street, "Las Vegas", 550000m);

    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client)> StartAsync(string? magicLink = Magic, params ListingSuggestion[] hits)
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var settings = magicLink is null ? null : new Dictionary<string, string?> { ["OneHome:MagicLink"] = magicLink };
        var factory = new ApiFactory(cs, oneHome: new FakeOneHome(hits), settings: settings);
        return (seed, factory, factory.CreateClient());
    }

    private static async Task<HomeDetailDto> DetailAsync(HttpClient c, int id) => (await c.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{id}", Http.Json))!;

    // ---------- keeping the pasted link

    [Fact]
    public async Task A_pasted_zillow_link_is_kept_tidied_and_shown_on_the_home()
    {
        var (seed, factory, client) = await StartAsync(Magic, Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto("https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/?utm_source=share"));
        var result = (await response.Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;

        var detail = await DetailAsync(client, result.HomeId);
        var link = Assert.Single(detail.Links!);
        Assert.Equal(("Zillow", "https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/"), (link.Site, link.Url));
        await using var db = seed.Db();
        Assert.Equal(1, await db.PropertyLinks.CountAsync());
    }

    [Fact]
    public async Task Adding_the_same_link_again_does_not_duplicate_it_and_a_second_site_is_added_beside_it()
    {
        var (seed, factory, client) = await StartAsync(Magic, Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        const string zillow = "https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/";

        var first = (await (await client.PostAsync("/api/homes/add", new AddHomeDto(zillow))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;
        await client.PostAsync("/api/homes/add", new AddHomeDto(zillow + "?again=1"));
        await client.PostAsync("/api/homes/add", new AddHomeDto("https://www.redfin.com/NV/Las-Vegas/3320-Atterberry-Ln-89141/home/999"));

        var links = (await DetailAsync(client, first.HomeId)).Links!;
        Assert.Equal(["Zillow", "Redfin"], links.Select(l => l.Site));
    }

    [Fact]
    public async Task Adding_by_address_or_mls_number_keeps_no_link()
    {
        var (seed, factory, client) = await StartAsync(Magic, Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;

        var result = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;

        Assert.Empty((await DetailAsync(client, result.HomeId)).Links!);
    }

    // ---------- the OneHome button

    [Fact]
    public async Task A_home_with_a_onehome_listing_says_so_without_carrying_the_key()
    {
        var (seed, factory, client) = await StartAsync(Magic, Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        var id = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!.HomeId;

        var json = await client.GetStringAsync($"/api/homes/{id}");

        Assert.True((await DetailAsync(client, id)).HasOneHomeLink);
        Assert.DoesNotContain(Token, json);                  // the home page data never contains the agent's key
        Assert.DoesNotContain("token=", json);
        var list = await client.GetStringAsync("/api/homes?view=all");
        Assert.DoesNotContain(Token, list);
    }

    [Fact]
    public async Task The_onehome_address_is_built_from_the_listing_id_and_the_saved_key_and_is_marked_not_to_be_kept()
    {
        var (seed, factory, client) = await StartAsync(Magic, Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        var id = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!.HomeId;

        var response = await client.GetAsync($"/api/homes/{id}/onehome-link");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var link = (await response.Content.ReadFromJsonAsync<OneHomeLinkDto>(Http.Json))!;
        Assert.Equal($"https://portal.onehome.com/en-US/property/aotf~28217750~GLVAR?token={Token}", link.Url);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_key_is_taken_from_a_bare_token_setting_too_and_is_url_encoded()
    {
        var (seed, factory, client) = await StartAsync("a b+c/d", Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        var id = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!.HomeId;

        var link = (await client.GetFromJsonAsync<OneHomeLinkDto>($"/api/homes/{id}/onehome-link", Http.Json))!;

        Assert.EndsWith("?token=a%20b%2Bc%2Fd", link.Url);
    }

    [Fact]
    public async Task With_no_saved_key_there_is_no_onehome_address_and_a_plain_message()
    {
        var (seed, factory, client) = await StartAsync(null, Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        var id = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!.HomeId;

        var response = await client.GetAsync($"/api/homes/{id}/onehome-link");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("no OneHome link saved", await response.ErrorAsync());
    }

    [Fact]
    public async Task A_home_with_no_onehome_listing_has_no_button_and_no_address()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        int imported;
        await using (var db = seed.Db())
        {
            // Imported from the spreadsheet and not yet found in OneHome: on the household's list, but no OneHome listing.
            var profile = await db.SearchProfiles.FirstAsync();
            var home = new Property { MlsNumber = "G1", StreetNumber = "1", StreetName = "Imported St", CreatedAt = DateTimeOffset.UtcNow };
            db.Properties.Add(home);
            await db.SaveChangesAsync();
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            imported = home.Id;
        }

        Assert.False((await DetailAsync(client, imported)).HasOneHomeLink);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/homes/{imported}/onehome-link")).StatusCode);
    }

    [Fact]
    public async Task A_home_outside_this_household_has_no_onehome_address()
    {
        var (seed, factory, client) = await StartAsync();
        using var _ = factory;
        int stranger;
        await using (var db = seed.Db())
        {
            var home = new Property { MlsNumber = "7777", StreetNumber = "7", StreetName = "Elsewhere St", CreatedAt = DateTimeOffset.UtcNow };
            db.Properties.Add(home);
            await db.SaveChangesAsync();
            db.SourceListings.Add(new SourceListing { PropertyId = home.Id, Source = ListingSource.OneHome, SourceKey = "aotf~77~GLVAR", FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            stranger = home.Id;
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/homes/{stranger}/onehome-link")).StatusCode);
    }
}
