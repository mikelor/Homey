using System.Net;
using System.Text;
using System.Text.Json;
using Homey.Connectors.OneHome;

namespace Homey.Connectors.Tests;

/// <summary>Records requests and replays canned responses in order. No network.</summary>
sealed class FakeHandler : HttpMessageHandler
{
    public sealed record Seen(HttpMethod Method, Uri Uri, string Body, HttpRequestMessage Request);

    private readonly Queue<Func<HttpResponseMessage>> _responses = new();
    public List<Seen> Requests { get; } = [];

    public FakeHandler Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    public FakeHandler Html(string body, HttpStatusCode status) =>
        Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/html") });

    public FakeHandler Enqueue(Func<HttpResponseMessage> f) { _responses.Enqueue(f); return this; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add(new Seen(request.Method, request.RequestUri!, body, request));
        if (_responses.Count == 0) throw new InvalidOperationException("Unexpected extra request: " + request.RequestUri);
        return _responses.Dequeue()();
    }
}

public class OneHomeClientTests
{
    private const string Link = "https://portal.onehome.com/en-US/properties/map?token=FAKE-EMAIL-TOKEN";

    private static (OneHomeClient Client, FakeHandler Handler) Make(Action<OneHomeOptions>? tweak = null)
    {
        var handler = new FakeHandler();
        var options = new OneHomeOptions { MagicLink = Link, RequestDelay = TimeSpan.Zero };
        tweak?.Invoke(options);
        return (new OneHomeClient(new HttpClient(handler), options), handler);
    }

    private static string TokenResponse(string session = "SESSION-1") =>
        Fixtures.Read("checktoken-response.json").Replace("<redacted>", session);

    private static string PageJson(int pageNumber, int totalPages, params string[] mlsNumbers)
    {
        var cards = string.Join(",", mlsNumbers.Select(m =>
            $"{{\"id\":\"id-{m}\",\"property\":{{\"ListingId\":\"{m}\",\"StandardStatus\":\"Active\",\"ListPrice\":500000.0,\"MajorChangeType\":\"NewListing\",\"MajorChangeTimestamp\":\"2026-12-01T00:00:00.000-00:00\"}}}}"));
        return "{\"data\":{\"listingSentimentsSorted\":{\"pageInfo\":{\"totalElements\":" + (mlsNumbers.Length * totalPages) +
               ",\"totalPages\":" + totalPages + ",\"pageNumber\":" + pageNumber + ",\"pageSize\":10},\"listings\":[" + cards + "]}}}";
    }

    [Fact]
    public async Task Exchanges_the_link_then_reads_favorites_with_a_bearer_token()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(Fixtures.Read("favorites-page.json"));

        var homes = await client.GetFavoritesAsync();

        Assert.Equal(5, homes.Count);
        Assert.Equal(2, handler.Requests.Count);
        var exchange = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, exchange.Method);
        Assert.EndsWith("/api/authentication/checkToken", exchange.Uri.AbsolutePath);
        Assert.Equal("FAKE-EMAIL-TOKEN", JsonDocument.Parse(exchange.Body).RootElement.GetProperty("emailToken").GetString());
        var graphql = handler.Requests[1];
        Assert.EndsWith("/graphql", graphql.Uri.AbsolutePath);
        Assert.Equal("Bearer", graphql.Request.Headers.Authorization?.Scheme);
        Assert.Equal("SESSION-1", graphql.Request.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task Sends_an_honest_user_agent_and_no_portal_origin_headers_by_default()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(Fixtures.Read("favorites-page.json"));
        await client.GetFavoritesAsync();

        foreach (var seen in handler.Requests)
        {
            Assert.Contains("Homey", seen.Request.Headers.UserAgent.ToString());
            Assert.DoesNotContain("Chrome", seen.Request.Headers.UserAgent.ToString());
            Assert.False(seen.Request.Headers.Contains("Origin"));
            Assert.False(seen.Request.Headers.Contains("Referer"));
        }
    }

    [Fact]
    public async Task Favorites_query_carries_the_group_id_from_the_exchange_and_asks_for_favorites_only()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(Fixtures.Read("favorites-page.json"));
        await client.GetFavoritesAsync();

        var vars = JsonDocument.Parse(handler.Requests[1].Body).RootElement.GetProperty("variables");
        Assert.Equal("FIXTURE-GROUP", vars.GetProperty("groupId").GetString());
        Assert.True(vars.GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task Pages_until_total_pages_even_when_a_page_returns_fewer_than_requested()
    {
        var (client, handler) = Make(o => o.PageSize = 10);
        handler.Json(TokenResponse())
            .Json(PageJson(0, 3, "A1", "A2", "A3"))
            .Json(PageJson(1, 3, "B1", "B2"))
            .Json(PageJson(2, 3, "C1"));

        var homes = await client.GetFavoritesAsync();

        Assert.Equal(["A1", "A2", "A3", "B1", "B2", "C1"], homes.Select(h => h.MlsNumber));
        var pageNumbers = handler.Requests.Skip(1)
            .Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("variables").GetProperty("browseParameter").GetProperty("pageInput").GetProperty("pageNum").GetInt32());
        Assert.Equal([0, 1, 2], pageNumbers);
    }

    [Fact]
    public async Task Duplicate_cards_across_pages_are_returned_once()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(PageJson(0, 2, "A1", "A2")).Json(PageJson(1, 2, "A2", "B1"));
        var homes = await client.GetFavoritesAsync();
        Assert.Equal(["A1", "A2", "B1"], homes.Select(h => h.MlsNumber));
    }

    [Fact]
    public async Task Stops_after_a_page_cap_so_a_bad_total_pages_cannot_loop_forever()
    {
        var (client, handler) = Make(o => o.MaxPages = 3);
        handler.Json(TokenResponse());
        for (var i = 0; i < 3; i++) handler.Json(PageJson(i, 9999, "P" + i));
        var homes = await client.GetFavoritesAsync();
        Assert.Equal(3, homes.Count);
    }

    [Fact]
    public async Task Reuses_the_session_for_a_second_call()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(Fixtures.Read("favorites-page.json")).Json(Fixtures.Read("listing-detail-multi-hoa.json"));

        await client.GetFavoritesAsync();
        var detail = await client.GetListingDetailAsync("id-1");

        Assert.Equal(3, detail.HoaFees.Count);
        Assert.Equal(3, handler.Requests.Count);
        Assert.EndsWith("/graphql", handler.Requests[2].Uri.AbsolutePath);
        var vars = JsonDocument.Parse(handler.Requests[2].Body).RootElement.GetProperty("variables");
        Assert.Equal("id-1", vars.GetProperty("listingId").GetString());
        Assert.Equal("FIXTURE-GROUP", vars.GetProperty("groupId").GetString());
        Assert.Equal("FIXTURE-SEARCH", vars.GetProperty("savedSearchId").GetString());
    }

    [Fact]
    public async Task A_401_re_exchanges_the_link_once_and_retries()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse("OLD"))
            .Json("{}", HttpStatusCode.Unauthorized)
            .Json(TokenResponse("NEW"))
            .Json(Fixtures.Read("favorites-page.json"));

        var homes = await client.GetFavoritesAsync();

        Assert.Equal(5, homes.Count);
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("NEW", handler.Requests[3].Request.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task A_second_401_means_the_link_needs_replacing()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json("{}", HttpStatusCode.Unauthorized)
            .Json(TokenResponse()).Json("{}", HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<OneHomeAuthException>(() => client.GetFavoritesAsync());
        Assert.Contains("new link", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Failed_link_exchange_means_the_link_needs_replacing()
    {
        var (client, handler) = Make();
        handler.Json("{\"message\":\"nope\"}", HttpStatusCode.BadRequest);
        await Assert.ThrowsAsync<OneHomeAuthException>(() => client.GetFavoritesAsync());
    }

    [Fact]
    public async Task Exchange_without_a_session_token_is_an_auth_error()
    {
        var (client, handler) = Make();
        handler.Json("{\"groupID\":\"g\",\"savedSearchID\":\"s\"}");
        await Assert.ThrowsAsync<OneHomeAuthException>(() => client.GetFavoritesAsync());
    }

    [Fact]
    public async Task An_html_block_page_is_reported_as_a_block_not_as_a_bad_token()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Html("<html>Access denied</html>", HttpStatusCode.Forbidden);
        await Assert.ThrowsAsync<OneHomeBlockedException>(() => client.GetFavoritesAsync());
    }

    [Fact]
    public async Task Too_many_requests_is_reported_as_a_block()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json("{}", (HttpStatusCode)429);
        await Assert.ThrowsAsync<OneHomeBlockedException>(() => client.GetFavoritesAsync());
    }

    [Fact]
    public async Task Schema_drift_surfaces_as_a_schema_exception()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(Fixtures.Read("error-schema-drift.json"));
        var ex = await Assert.ThrowsAsync<OneHomeSchemaException>(() => client.GetFavoritesAsync());
        Assert.Contains("UnparsedAddress", ex.Message);
    }

    [Fact]
    public async Task Error_messages_never_contain_the_link_or_the_tokens()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse("SECRET-SESSION")).Json("{}", HttpStatusCode.Unauthorized)
            .Json(TokenResponse("SECRET-SESSION")).Json("{}", HttpStatusCode.Unauthorized);
        var ex = await Assert.ThrowsAsync<OneHomeAuthException>(() => client.GetFavoritesAsync());
        Assert.DoesNotContain("FAKE-EMAIL-TOKEN", ex.ToString());
        Assert.DoesNotContain("SECRET-SESSION", ex.ToString());
    }

    [Fact]
    public async Task Address_search_sends_the_address_and_group_and_returns_candidates()
    {
        var (client, handler) = Make();
        handler.Json(TokenResponse()).Json(Fixtures.Read("listing-suggestions.json"));

        var hits = await client.SearchByAddressAsync("  200 Fixture St  ");

        Assert.Equal(3, hits.Count);
        var body = JsonDocument.Parse(handler.Requests[1].Body).RootElement;
        Assert.Equal("ListingSuggestionsSearch", body.GetProperty("operationName").GetString());
        var vars = body.GetProperty("variables");
        Assert.Equal("200 Fixture St", vars.GetProperty("browseParameter").GetString());
        Assert.Equal("FIXTURE-GROUP", vars.GetProperty("groupId").GetString());
        Assert.StartsWith("query", body.GetProperty("query").GetString()!.TrimStart());
    }

    [Fact]
    public async Task Address_search_rejects_a_blank_address_without_calling_out()
    {
        var (client, handler) = Make();
        await Assert.ThrowsAsync<ArgumentException>(() => client.SearchByAddressAsync("  "));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("https://portal.onehome.com/en-US/properties/map?token=ABC123&x=1", "ABC123")]
    [InlineData("https://portal.onehome.com/x?foo=1&token=A%2BB", "A+B")]
    [InlineData("RAW-TOKEN-ONLY", "RAW-TOKEN-ONLY")]
    public void Extracts_the_email_token_from_a_link_or_a_raw_token(string input, string expected) =>
        Assert.Equal(expected, OneHomeClient.ExtractEmailToken(input));

    [Theory]
    [InlineData("")]
    [InlineData("https://portal.onehome.com/x?foo=1")]
    public void A_link_without_a_token_is_rejected(string input) =>
        Assert.Throws<ArgumentException>(() => OneHomeClient.ExtractEmailToken(input));

    [Fact]
    public async Task Waits_between_requests_when_a_delay_is_configured()
    {
        var delays = new List<TimeSpan>();
        var (client, handler) = Make(o => { o.RequestDelay = TimeSpan.FromMilliseconds(250); o.Delay = (t, _) => { delays.Add(t); return Task.CompletedTask; }; });
        handler.Json(TokenResponse()).Json(PageJson(0, 2, "A1")).Json(PageJson(1, 2, "B1"));
        await client.GetFavoritesAsync();
        Assert.Equal(2, delays.Count); // no pause before the first request; one before each later one
        Assert.All(delays, d => Assert.Equal(TimeSpan.FromMilliseconds(250), d));
    }

    private static HttpResponseMessage Redirect(string to, HttpStatusCode status = HttpStatusCode.Found) =>
        new(status) { Headers = { Location = new Uri(to) } };

    private static HttpResponseMessage Jpeg() =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2]) };

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task A_photo_link_may_hand_off_to_the_providers_image_host_and_that_is_followed(HttpStatusCode status)
    {
        var (client, handler) = Make();
        handler.Enqueue(() => Redirect("https://media-cdn-v2.corelogic.com/img/1.jpg", status)).Enqueue(Jpeg);

        var photo = await client.DownloadPhotoAsync("https://api.cotality.com/p/one");

        Assert.Equal("image/jpeg", photo!.ContentType);
        Assert.Equal(["https://api.cotality.com/p/one", "https://media-cdn-v2.corelogic.com/img/1.jpg"], handler.Requests.Select(r => r.Uri.AbsoluteUri));
    }

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://evil.example.com/p.jpg")]
    [InlineData("http://media-cdn-v2.corelogic.com/img/1.jpg")]      // downgrade to http
    [InlineData("https://cotality.com.evil.example/p.jpg")]
    public async Task A_redirect_off_the_allowed_hosts_is_refused_and_never_requested(string target)
    {
        var (client, handler) = Make();
        handler.Enqueue(() => Redirect(target));

        Assert.Null(await client.DownloadPhotoAsync("https://api.cotality.com/p/one"));
        Assert.Equal(["https://api.cotality.com/p/one"], handler.Requests.Select(r => r.Uri.AbsoluteUri));
    }

    [Fact]
    public async Task A_chain_of_redirects_is_cut_off()
    {
        var (client, handler) = Make();
        for (var i = 0; i <= OneHomeClient.MaxPhotoRedirects; i++) handler.Enqueue(() => Redirect("https://media-cdn-v2.corelogic.com/again"));
        handler.Enqueue(Jpeg);

        Assert.Null(await client.DownloadPhotoAsync("https://api.cotality.com/p/one"));
        Assert.Equal(OneHomeClient.MaxPhotoRedirects + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task A_redirect_with_no_destination_is_refused()
    {
        var (client, handler) = Make();
        handler.Enqueue(() => new HttpResponseMessage(HttpStatusCode.Found));

        Assert.Null(await client.DownloadPhotoAsync("https://api.cotality.com/p/one"));
    }

    [Fact]
    public async Task A_photo_whose_final_address_left_the_allowed_hosts_is_refused()
    {
        var (client, handler) = Make();
        handler.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1]),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.example.com/p"),   // what a followed redirect would leave behind
        });

        Assert.Null(await client.DownloadPhotoAsync("https://api.cotality.com/p/one"));
    }

    [Fact]
    public async Task A_good_photo_on_an_allowed_host_is_returned_with_its_type()
    {
        var (client, handler) = Make();
        handler.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2]) });

        var photo = await client.DownloadPhotoAsync("https://api.cotality.com/p/one");

        Assert.Equal("image/jpeg", photo!.ContentType);
        Assert.Equal(6, photo.Bytes.Length);
    }
}
