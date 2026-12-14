using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using Availability = Homey.Data.Availability;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class ListingPageTests(PostgresFixture pg)
{
    private sealed class FakeOneHome : IOneHomeClient
    {
        public List<ListingPhotoRef> Photos { get; set; } = [];
        public string? Description { get; set; }
        public HashSet<string> Broken { get; } = [];
        public Exception? Throw { get; set; }
        public List<string> Asked { get; } = [];
        public List<int> Limits { get; } = [];
        public Task<IReadOnlyList<Connectors.OneHome.ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Connectors.OneHome.ListingSnapshot>>([]);
        public Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default) => throw new InvalidOperationException("not used");
        public Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default) => throw new InvalidOperationException("not used");
        public Task<ListingPhotoSet> GetListingPhotosAsync(string listingId, CancellationToken ct = default)
        {
            Asked.Add(listingId);
            if (Throw is not null) throw Throw;
            return Task.FromResult(new ListingPhotoSet(Description, Photos));
        }
        public Task<PhotoData?> DownloadPhotoAsync(string url, int maxBytes, CancellationToken ct = default)
        {
            Limits.Add(maxBytes);
            return Task.FromResult<PhotoData?>(Broken.Contains(url) ? null : new PhotoData([0xFF, 0xD8, 0xFF, 0xE0, (byte)url.Length], "image/jpeg"));
        }
    }

    private async Task<(ApiFactory Factory, HttpClient Client, FakeOneHome Fake, int Id)> StartAsync(Availability availability = Availability.Active, bool withListing = true)
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var fake = new FakeOneHome();
        var factory = new ApiFactory(cs, oneHome: fake);
        await using var db = seed.Db();
        var profile = await db.SearchProfiles.FirstAsync();
        var home = new Property { MlsNumber = "2811534", StreetNumber = "5361", StreetName = "Candlespice Way", City = "Las Vegas", Beds = 4, Baths = 2.5m, SquareFeet = 2000, YearBuilt = 2004, CreatedAt = DateTimeOffset.UtcNow };
        db.Properties.Add(home);
        await db.SaveChangesAsync();
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow, Nickname = "Secret Nickname" });
        if (withListing)
            db.SourceListings.Add(new SourceListing { PropertyId = home.Id, Source = ListingSource.OneHome, SourceKey = "aotf~28115340~GLVAR", IsFavorite = true, FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow, Availability = availability, ListPrice = 500000m });
        await db.SaveChangesAsync();
        return (factory, factory.CreateClient(), fake, home.Id);
    }

    private static List<ListingPhotoRef> Photos(int n) => Enumerable.Range(1, n).Select(i => new ListingPhotoRef("k" + i, "https://img.cotality.com/" + i, i == 2 ? "Kitchen <b>" : null)).ToList();

    [Fact]
    public async Task The_page_has_every_photo_embedded_with_facts_the_description_and_a_lightbox()
    {
        var (factory, client, fake, id) = await StartAsync();
        using var _ = factory;
        fake.Photos = Photos(5);
        fake.Description = "Bright & open.\nNew roof.";

        var r = await client.GetAsync($"/api/homes/{id}/page");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/html", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal("5361-candlespice-way-las-vegas-2811534.html", r.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var html = await r.Content.ReadAsStringAsync();
        Assert.Equal(5, Regex.Matches(html, "src=\"data:image/jpeg;base64,").Count);
        Assert.Contains("Photos (5)", html);
        Assert.Contains("Kitchen &lt;b&gt;", html);                       // captions are escaped
        Assert.DoesNotContain("<b>", html.Replace("</b>", ""));
        Assert.Contains("Bright &amp; open.", html);
        Assert.Contains("5361 Candlespice Way", html);
        Assert.Contains("$500,000", html);
        Assert.Contains("lb-prev", html);
        Assert.Contains("ArrowLeft", html);
        Assert.Equal(["aotf~28115340~GLVAR"], fake.Asked);
        Assert.All(fake.Limits, l => Assert.True(l > 1_000_000));          // photos are kept at the size OneHome gives: no 1 MB thumbnail limit
    }

    [Fact]
    public async Task The_page_is_one_self_contained_file_with_nothing_private_in_it()
    {
        var (factory, client, fake, id) = await StartAsync();
        using var _ = factory;
        fake.Photos = Photos(2);

        var html = await client.GetStringAsync($"/api/homes/{id}/page");

        Assert.DoesNotContain("Secret Nickname", html);
        Assert.DoesNotContain("token", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onehome.com", html);
        Assert.DoesNotContain("cotality.com", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);                            // no link and no remote resource of any kind
        Assert.DoesNotMatch(new Regex("<script[^>]+src", RegexOptions.IgnoreCase), html);
    }

    [Fact]
    public async Task Pictures_only_has_the_photos_and_nothing_about_the_home()
    {
        var (factory, client, fake, id) = await StartAsync();
        using var _ = factory;
        fake.Photos = Photos(3);
        fake.Description = "Bright & open.";

        var r = await client.GetAsync($"/api/homes/{id}/page?photosOnly=true");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal($"photos-{id}.html", r.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var html = await r.Content.ReadAsStringAsync();
        Assert.Equal(3, Regex.Matches(html, "src=\"data:image/jpeg;base64,").Count);
        Assert.Contains("lb-prev", html);                                   // still a lightbox
        foreach (var secret in new[] { "Candlespice", "5361", "Las Vegas", "2811534", "500,000", "Bright", "2,000", "Secret Nickname", "Saved from Homey", "About this home", "Price", "MLS" })
            Assert.DoesNotContain(secret, html);
        Assert.Contains("<title>Photos</title>", html);
    }

    [Fact]
    public async Task A_photo_that_cannot_be_downloaded_is_skipped_and_the_page_says_so()
    {
        var (factory, client, fake, id) = await StartAsync();
        using var _ = factory;
        fake.Photos = Photos(3);
        fake.Broken.Add("https://img.cotality.com/2");

        var html = await client.GetStringAsync($"/api/homes/{id}/page");

        Assert.Equal(2, Regex.Matches(html, "src=\"data:image/jpeg;base64,").Count);
        Assert.Contains("1 photo could not be downloaded and is not included.", html);
    }

    [Fact]
    public async Task No_photos_at_all_is_a_plain_message_not_an_empty_page()
    {
        var (factory, client, fake, id) = await StartAsync();
        using var _ = factory;

        var r = await client.GetAsync($"/api/homes/{id}/page");

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("no photos", await r.ErrorAsync());

        fake.Photos = Photos(2);
        fake.Broken.Add("https://img.cotality.com/1"); fake.Broken.Add("https://img.cotality.com/2");
        Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync($"/api/homes/{id}/page")).StatusCode);
    }

    [Theory]
    [InlineData(Availability.Withdrawn)]
    [InlineData(Availability.Closed)]
    [InlineData(Availability.Expired)]
    [InlineData(Availability.Canceled)]
    public async Task An_ended_listing_cannot_be_saved_and_the_home_page_says_why(Availability ended)
    {
        var (factory, client, fake, id) = await StartAsync(ended);
        using var _ = factory;
        fake.Photos = Photos(2);

        var detail = (await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{id}", Http.Json))!;
        var r = await client.GetAsync($"/api/homes/{id}/page");

        Assert.Contains("ended", detail.SavePageUnavailable);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Empty(fake.Asked);                                           // OneHome is not even asked
    }

    [Fact]
    public async Task A_live_listing_is_offered_and_a_home_with_no_onehome_listing_is_not()
    {
        var (factory, client, _, id) = await StartAsync();
        using var _f = factory;
        Assert.Null((await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{id}", Http.Json))!.SavePageUnavailable);

        var (factory2, client2, _, id2) = await StartAsync(withListing: false);
        using var _f2 = factory2;
        var detail = (await client2.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{id2}", Http.Json))!;
        Assert.Contains("no OneHome listing", detail.SavePageUnavailable);
        Assert.Equal(HttpStatusCode.Conflict, (await client2.GetAsync($"/api/homes/{id2}/page")).StatusCode);
    }

    [Fact]
    public async Task OneHome_trouble_is_reported_in_plain_words()
    {
        var (factory, client, fake, id) = await StartAsync();
        using var _ = factory;
        fake.Throw = new OneHomeBlockedException("blocked");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/api/homes/{id}/page")).StatusCode);
        fake.Throw = new OneHomeAuthException("expired");
        var r = await client.GetAsync($"/api/homes/{id}/page");
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Contains("new link", await r.ErrorAsync());
    }

    [Fact]
    public async Task A_home_that_does_not_exist_is_not_found()
    {
        var (factory, client, _, _) = await StartAsync();
        using var _f = factory;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/homes/999999/page")).StatusCode);
    }

    [Fact]
    public void The_file_name_is_plain_and_safe()
    {
        Assert.Equal("3454-ceremony-dr-2811534.html", ListingPage.FileName("3454 Ceremony Dr.", "2811534"));
        Assert.Equal("home.html", ListingPage.FileName(null, ""));
        Assert.DoesNotContain("..", ListingPage.FileName("../../etc/passwd \"x\"", "1"));
    }
}
