using Microsoft.AspNetCore.Builder;
using System.Net;
using System.Text.RegularExpressions;
using Homey.Contracts;
using Homey.Web.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Homey.Web.Tests;

sealed class FakeApi : IHomeyApi
{
    public List<MemberDto> Members { get; set; } = [new(1, "Mike")];
    public Dictionary<string, MemberDto> ByEmail { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> EmailLookups { get; } = [];
    public HomeListDto List { get; set; } = new([], 0, true, Ok(), "active");
    public HomeDetailDto? Detail { get; set; }
    public ChangeFeedDto Feed { get; set; } = new([], Ok());
    public CostAssumptionsDto Assumptions { get; set; } = new(null, 30, null, null, null, 0m);
    public SyncRunDto Sync { get; set; } = new("Succeeded", 10, 2, 0, 3, null, null);
    public ApiException? Fail { get; set; }
    public bool Healthy { get; set; } = true;

    public List<(string Op, object? Arg, int? Id)> Calls { get; } = [];
    public static SyncStatusDto Ok() => new("succeeded", new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero), null, 0, false);

    private void Check() { if (Fail is not null) throw Fail; }

    public Task<bool> IsHealthyAsync(CancellationToken ct = default) => Task.FromResult(Healthy);
    public Task<IReadOnlyList<MemberDto>> MembersAsync(CancellationToken ct = default) { Check(); return Task.FromResult<IReadOnlyList<MemberDto>>(Members); }
    public Task<MemberDto?> MemberByEmailAsync(string email, CancellationToken ct = default)
    {
        Check();
        EmailLookups.Add(email);
        return Task.FromResult(ByEmail.TryGetValue(email, out var m) ? m : null);
    }
    public List<(string? Sort, string? Dir)> SortCalls { get; } = [];
    public List<string?> SizeCalls { get; } = [];
    public Task<HomeListDto> HomesAsync(string view, string? sort = null, string? dir = null, string? size = null, CancellationToken ct = default) { Check(); Calls.Add(("homes", view, null)); SortCalls.Add((sort, dir)); SizeCalls.Add(size); return Task.FromResult(List with { View = view, Sort = sort ?? "", Dir = dir ?? "", Size = size ?? "" }); }
    public Task<HomeDetailDto?> HomeAsync(int id, CancellationToken ct = default) { Check(); return Task.FromResult(Detail); }
    public Task<ChangeFeedDto> ChangesAsync(int days, CancellationToken ct = default) { Check(); Calls.Add(("changes", days, null)); return Task.FromResult(Feed); }
    public Task<CostAssumptionsDto> AssumptionsAsync(CancellationToken ct = default) { Check(); return Task.FromResult(Assumptions); }
    public Task SaveAssumptionsAsync(CostAssumptionsDto dto, CancellationToken ct = default) { Check(); Calls.Add(("assumptions", dto, null)); return Task.CompletedTask; }
    public Task SaveAssessmentAsync(int id, AssessmentUpdateDto dto, CancellationToken ct = default) { Check(); Calls.Add(("assessment", dto, id)); return Task.CompletedTask; }
    public Task SaveNicknameAsync(int id, NicknameUpdateDto dto, CancellationToken ct = default) { Check(); Calls.Add(("nickname", dto, id)); return Task.CompletedTask; }
    public RelistResultDto? RelistResult { get; set; }
    public Task<RelistResultDto> MergeRelistAsync(int id, int otherId, CancellationToken ct = default) { Check(); Calls.Add(("relist-merge", otherId, id)); return Task.FromResult(RelistResult ?? new RelistResultDto(id, "Merged.")); }
    public Task DismissRelistAsync(int id, int otherId, CancellationToken ct = default) { Check(); Calls.Add(("relist-no", otherId, id)); return Task.CompletedTask; }
    public Task ChangeStageAsync(int id, StageChangeDto dto, CancellationToken ct = default) { Check(); Calls.Add(("stage", dto, id)); return Task.CompletedTask; }
    public Task SaveRankingAsync(RankingDto dto, CancellationToken ct = default) { Check(); Calls.Add(("ranking", dto, null)); return Task.CompletedTask; }
    public TourListDto Tours { get; set; } = new([], [], []);
    public Task<TourListDto> ToursAsync(CancellationToken ct = default) { Check(); Calls.Add(("tours", null, null)); return Task.FromResult(Tours); }
    public Task RequestTourAsync(int homeId, TourRequestDto dto, CancellationToken ct = default) { Check(); Calls.Add(("tour-request", dto, homeId)); return Task.CompletedTask; }
    public Task SetTourDateAsync(int tourId, TourDateDto dto, CancellationToken ct = default) { Check(); Calls.Add(("tour-date", dto, tourId)); return Task.CompletedTask; }
    public Task CancelTourAsync(int tourId, CancellationToken ct = default) { Check(); Calls.Add(("tour-cancel", null, tourId)); return Task.CompletedTask; }
    public Task CompleteTourAsync(int tourId, TourCompleteDto dto, CancellationToken ct = default) { Check(); Calls.Add(("tour-complete", dto, tourId)); return Task.CompletedTask; }
    public AddHomeResultDto AddResult { get; set; } = new(5, "Added.", false);
    public BulkStageResultDto BulkResult { get; set; } = new(2, 0, "Sent 2 homes to review.");
    public Task<BulkStageResultDto> BulkStageAsync(BulkStageDto dto, CancellationToken ct = default) { Check(); Calls.Add(("bulk", dto, null)); return Task.FromResult(BulkResult); }
    public Task<AddHomeResultDto> AddHomeAsync(string? input, CancellationToken ct = default) { Check(); Calls.Add(("add", input, null)); return Task.FromResult(AddResult); }
    public Task<SyncRunDto> SyncAsync(CancellationToken ct = default) { Check(); Calls.Add(("sync", null, null)); return Task.FromResult(Sync); }
    /// <summary>What the sheet endpoint returns; by default the confirmed tours and the finished ones on the Tours page, as a household with only recent tours would have.</summary>
    public IReadOnlyList<TourDto>? SheetTours { get; set; }
    public Task<TourSheetDto> TourSheetAsync(CancellationToken ct = default)
    {
        Check();
        return Task.FromResult(new TourSheetDto(SheetTours ?? Tours.Upcoming.Concat(Tours.Recent.Where(t => t.Status == "done")).ToList()));
    }
    public Task SaveTourOrderAsync(IReadOnlyList<int> tourIds, CancellationToken ct = default) { Check(); Calls.Add(("tourorder", tourIds, null)); return Task.CompletedTask; }
    public string OneHomeUrl { get; set; } = "https://portal.onehome.com/en-US/property/aotf~1~GLVAR?token=example";
    public Task<string> OneHomeLinkAsync(int homeId, CancellationToken ct = default) { Check(); Calls.Add(("onehome", null, homeId)); return Task.FromResult(OneHomeUrl); }
    public Task<(byte[] Bytes, string FileName)> SavedPageAsync(int homeId, bool photosOnly = false, CancellationToken ct = default) { Check(); Calls.Add(("savedpage", photosOnly, homeId)); return Task.FromResult(("<html>saved</html>"u8.ToArray(), "3454-ceremony-dr.html")); }
    public Dictionary<int, (byte[] Bytes, string ContentType)> Photos { get; } = [];
    public Task<(byte[] Bytes, string ContentType)?> PhotoAsync(int homeId, CancellationToken ct = default)
    {
        Check();
        return Task.FromResult(Photos.TryGetValue(homeId, out var p) ? ((byte[] Bytes, string ContentType)?)p : null);
    }
    public Task<byte[]> ExportCsvAsync(CancellationToken ct = default) { Check(); return Task.FromResult("Rank,Nickname\r\n1,Nick\r\n"u8.ToArray()); }
}

sealed class WebFactory(FakeApi api, string environment = "Development", Dictionary<string, string?>? settings = null, IExternalIdentity? external = null, string? remoteIp = null, ITileSource? tiles = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        foreach (var (key, value) in settings ?? []) builder.UseSetting(key, value);
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<IHomeyApi>();
            s.AddSingleton<IHomeyApi>(api);
            if (tiles is not null)
            {
                s.RemoveAll<ITileSource>();
                s.AddSingleton(tiles);
            }
            if (remoteIp is not null) s.AddSingleton<IStartupFilter>(new RemoteIpFilter(System.Net.IPAddress.Parse(remoteIp)));
            if (external is not null)
            {
                s.RemoveAll<IExternalIdentity>();
                s.AddSingleton(external);
            }
        });
    }
}

/// <summary>Makes the test server look like it was reached from a given address (it has none by default).</summary>
sealed class RemoteIpFilter(System.Net.IPAddress address) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) => { context.Connection.RemoteIpAddress = address; return nextMiddleware(); });
        next(app);
    };
}

static class Site
{
    /// <summary>For production-mode tests: the session cookie is Secure there, so only an https client sends it back.</summary>
    public static HttpClient HttpsClient(WebFactory f) =>
        f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost") });

    public static HttpClient Client(WebFactory f) => f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static readonly Regex Token = new("name=\"__RequestVerificationToken\"[^>]*?value=\"([^\"]+)\"|value=\"([^\"]+)\"[^>]*?name=\"__RequestVerificationToken\"", RegexOptions.Compiled);

    /// <summary>The antiforgery token from a page that has a form, as a real browser would send it back.</summary>
    public static async Task<string> TokenFromAsync(HttpClient c, string path)
    {
        var html = await (await c.GetAsync(path)).Content.ReadAsStringAsync();
        var m = Token.Match(html);
        Assert.True(m.Success, "no antiforgery token found on " + path);
        return WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
    }

    public static async Task SignInAsync(HttpClient c, int memberId = 1)
    {
        var token = await TokenFromAsync(c, "/signin");
        var r = await c.PostAsync("/actions/signin", new FormUrlEncodedContent([new("memberId", memberId.ToString()), new("__RequestVerificationToken", token)]));
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"sign-in returned {(int)r.StatusCode}: {(await r.Content.ReadAsStringAsync())[..Math.Min(1500, (await r.Content.ReadAsStringAsync()).Length)]}");
    }

    public static async Task<HttpResponseMessage> PostFormAsync(HttpClient c, string tokenPage, string url, params (string Key, string Value)[] fields)
    {
        var token = await TokenFromAsync(c, tokenPage);
        var all = fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).Append(new("__RequestVerificationToken", token));
        return await c.PostAsync(url, new FormUrlEncodedContent(all));
    }

    public static Task<HttpResponseMessage> PostWithTokenAsync(HttpClient c, string token, string url, params (string Key, string Value)[] fields) =>
        c.PostAsync(url, new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).Append(new("__RequestVerificationToken", token))));

    public static HomeCardDto Card(int id = 1, string name = "Clean Pink Spa", int? rank = 1, string stage = "want_to_tour", bool isNew = false, string? availability = "active",
        decimal? price = 485000m, decimal? cost = 2748m, string? change = null, decimal? score = 80m) =>
        new(id, name, name, "9537 Wooden Pier Way, Las Vegas", "2801495", stage, availability, price, 500000m, 115m, cost, rank, score, 4, 4, true, isNew, change, null);

    public static HomeDetailDto Detail(int id = 1, string name = "Clean Pink Spa", string stage = "new_candidate", IReadOnlyList<StageOptionDto>? options = null, string? notes = "keep") =>
        new(id, name, name, "9537 Wooden Pier Way, Las Vegas", "2801495", 4, 3, 2100, 2013, stage, null, [], null, false, "active", 485000m, 500000m, 3000m,
            [new HoaFeeDto("Master", 76m, "monthly", "one_home", 76m), new HoaFeeDto("Sub", 118m, "quarterly", "one_home", 39.33m)], 115.33m, 0m, false,
            new MonthlyCostDto(2398m, 250m, 100m, 115m, 0m, 2863m, "listing", []), true,
            [new PricePointDto(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), 500000m, "active"), new PricePointDto(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), 485000m, "active")],
            [new ChangeDto(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), id, name, "Price dropped from $500,000 to $485,000 (-$15,000, -3.0%)", "price_change")],
            new AssessmentDto(2, notes, [new RatingDto(10, "Kitchen", "high"), new RatingDto(11, "Location", null)], 100m, 7u),
            [new RatingCategoryDto(10, "Kitchen", 1m), new RatingCategoryDto(11, "Location", 2m)],
            options ?? [new StageOptionDto("want_to_tour", "Want to tour", "normal", false, []), new StageOptionDto("passed", "Pass", "pass", true, ["price", "hoa_fees", "other"])],
            ["2026-12-01: added to new candidate"]);
}

public class SignInAndAccessTests
{
    [Fact]
    public async Task Every_page_sends_a_signed_out_visitor_to_sign_in()
    {
        using var factory = new WebFactory(new FakeApi());
        var client = Site.Client(factory);
        foreach (var path in new[] { "/", "/home/1", "/changes", "/tours", "/board", "/settings", "/export/homes.csv", "/photo/1", "/map", "/tiles/1/0/0.png", "/onehome/1", "/tour-sheet" })
        {
            var r = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.StartsWith("/signin", r.Headers.Location!.OriginalString.Replace("http://localhost", ""));
        }
    }

    [Fact]
    public async Task Every_form_post_refuses_a_signed_out_visitor()
    {
        using var factory = new WebFactory(new FakeApi());
        var client = Site.Client(factory);
        foreach (var path in new[] { "/actions/sync", "/actions/assumptions", "/actions/homes/1/stage", "/actions/homes/1/assessment", "/actions/homes/1/nickname", "/actions/homes/add", "/actions/homes/stage", "/actions/homes/1/tour", "/actions/tours/1/date", "/actions/tours/1/cancel", "/actions/tours/1/complete", "/actions/board", "/actions/tour-sheet/order", "/signout" })
        {
            var r = await client.PostAsync(path, new FormUrlEncodedContent([new("x", "y")]));
            Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.NotEqual(HttpStatusCode.NoContent, r.StatusCode);
        }
    }

    [Fact]
    public async Task The_sign_in_page_is_open_and_lists_the_buyers_in_development()
    {
        using var factory = new WebFactory(new FakeApi { Members = [new(1, "Mike"), new(2, "Partner")] });
        var html = await (await Site.Client(factory).GetAsync("/signin")).Content.ReadAsStringAsync();
        Assert.Contains("Continue as Mike", html);
        Assert.Contains("Continue as Partner", html);
    }

    [Fact]
    public async Task Signing_in_opens_the_home_list_and_the_cookie_is_http_only()
    {
        var api = new FakeApi { List = new([Site.Card()], 0, true, FakeApi.Ok(), "active") };
        using var factory = new WebFactory(api);
        var client = Site.Client(factory);

        var token = await Site.TokenFromAsync(client, "/signin");
        var signin = await client.PostAsync("/actions/signin", new FormUrlEncodedContent([new("memberId", "1"), new("__RequestVerificationToken", token)]));
        Assert.Equal(HttpStatusCode.Redirect, signin.StatusCode);
        var cookie = signin.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("homey.auth"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);

        var home = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Contains("Clean Pink Spa", await home.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_sign_in_post_without_the_antiforgery_token_is_refused()
    {
        using var factory = new WebFactory(new FakeApi());
        var client = Site.Client(factory);
        var r = await client.PostAsync("/actions/signin", new FormUrlEncodedContent([new("memberId", "1")]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Signing_in_as_someone_who_does_not_exist_is_refused()
    {
        using var factory = new WebFactory(new FakeApi());
        var client = Site.Client(factory);
        var r = await Site.PostFormAsync(client, "/signin", "/actions/signin", ("memberId", "99"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("err=", r.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);   // still signed out
    }

    [Fact]
    public async Task Sign_out_ends_the_session()
    {
        using var factory = new WebFactory(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") });
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);

        var r = await Site.PostFormAsync(client, "/settings", "/signout");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Outside_development_there_is_no_way_in_at_all()
    {
        using var factory = new WebFactory(new FakeApi(), environment: "Production");
        var client = Site.Client(factory);

        var page = await (await client.GetAsync("/signin")).Content.ReadAsStringAsync();
        Assert.Contains("Sign-in is not set up yet", page);
        Assert.DoesNotContain("Continue as", page);

        var post = await client.PostAsync("/actions/signin", new FormUrlEncodedContent([new("memberId", "1")]));
        Assert.True(post.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Pages_carry_the_security_headers()
    {
        using var factory = new WebFactory(new FakeApi());
        var r = await Site.Client(factory).GetAsync("/signin");
        Assert.Contains("default-src 'self'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", r.Headers.GetValues("X-Frame-Options").Single());
    }
}

public class PageTests
{
    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi? api = null)
    {
        api ??= new FakeApi();
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> BodyAsync(HttpClient c, string path) => await (await c.GetAsync(path)).Content.ReadAsStringAsync();

    [Fact]
    public async Task The_list_shows_rank_name_price_cost_stage_and_score_and_links_to_the_home()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([Site.Card(change: "Now pending", availability: "pending")], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;
        var html = await BodyAsync(client, "/");
        Assert.Contains("#1", html);
        Assert.Contains("Clean Pink Spa", html);
        Assert.Contains("$485,000", html);
        Assert.Contains("$2,748/mo all-in", html);
        Assert.Contains("Want to tour", html);
        Assert.Contains("Pending", html);
        Assert.Contains("Now pending", html);
        Assert.Contains("Score 80", html);
        Assert.Contains("href=\"/home/1\"", html);
    }

    [Fact]
    public async Task The_list_says_when_new_favorites_are_waiting_and_when_mortgage_numbers_are_missing()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([Site.Card(isNew: true, cost: null)], 11, false, FakeApi.Ok(), "active") });
        using var _f = factory;
        var html = await BodyAsync(client, "/");
        Assert.Contains("11 new favorites are waiting", html);
        Assert.Contains("New favorite", html);
        Assert.Contains("Add your mortgage numbers", html);
    }

    [Fact]
    public async Task The_view_tab_is_passed_to_the_api()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        await client.GetAsync("/?view=passed");
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "passed");
    }

    [Fact]
    public async Task The_view_chips_are_active_review_tour_toured_passed_all_in_that_order_and_each_goes_to_the_api()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var html = await BodyAsync(client, "/?view=toured");

        var order = new[] { ">Active<", ">Review<", ">Tour<", ">Toured<", ">Passed<", ">All<" }.Select(t => html.IndexOf(t, StringComparison.Ordinal)).ToList();
        Assert.All(order, i => Assert.True(i >= 0));
        Assert.Equal(order.Order().ToList(), order);
        Assert.Contains("view=toured", html);
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "toured");
        Assert.Matches("class=\"on\"[^>]*>Toured<", html);   // the chip for the view being shown is highlighted

        await client.GetAsync("/?view=review");
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "review");
        Assert.Matches("class=\"on\"[^>]*>Review<", await BodyAsync(client, "/?view=review"));

        await client.GetAsync("/?view=tour");
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "tour");
        Assert.Matches("class=\"on\"[^>]*>Tour<", await BodyAsync(client, "/?view=tour"));
    }

    [Fact]
    public async Task A_rejected_link_is_a_loud_banner_with_the_instruction()
    {
        var status = new SyncStatusDto("needs_new_link", new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero), "x", 0, true);
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, status, "active") });
        using var _f = factory;
        var html = await BodyAsync(client, "/");
        Assert.Contains("OneHome rejected the saved link", html);
        Assert.Contains("Ask your agent for a new link", html);
        Assert.Contains("Refresh from OneHome", html);
    }

    [Fact]
    public async Task Nothing_synced_yet_says_so()
    {
        var status = new SyncStatusDto(null, null, null, 0, true);
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, status, "active") });
        using var _f = factory;
        Assert.Contains("No data yet", await BodyAsync(client, "/"));
    }

    [Fact]
    public async Task Whatever_a_person_or_a_listing_typed_is_escaped()
    {
        var evil = "<script>alert('x')</script> & \"quotes\"";
        var (factory, client, _) = await SignedInAsync(new FakeApi
        {
            List = new([Site.Card(name: evil, change: "<img src=x onerror=alert(1)>")], 0, true, FakeApi.Ok(), "active"),
            Detail = Site.Detail(name: evil, notes: "</textarea><script>alert(2)</script>"),
        });
        using var _f = factory;
        foreach (var path in new[] { "/", "/home/1" })
        {
            var html = await BodyAsync(client, path);
            Assert.DoesNotContain("<script>alert", html);
            Assert.DoesNotContain("<img src=x", html);
        }
        Assert.Contains("&lt;script&gt;", await BodyAsync(client, "/"));
    }

    [Fact]
    public async Task The_detail_page_shows_cost_hoa_history_rating_and_the_decisions()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail() });
        using var _f = factory;
        var html = await BodyAsync(client, "/home/1");

        Assert.Contains("Clean Pink Spa", html);
        Assert.Contains("MLS 2801495", html);
        Assert.Contains("4 bd", html);
        Assert.Contains("$2,863/mo", html);
        Assert.Contains("Mortgage (principal and interest)", html);
        Assert.Contains("Property tax (from the listing)", html);
        Assert.Contains("Master: $76 per month", html);
        Assert.Contains("Sub: $118 per quarter ($39/mo)", html);
        Assert.Contains("Total $115/mo", html);
        Assert.Contains("class=\"chart\"", html);   // the price chart (two different prices in the fixture history)
        Assert.Contains("class=\"line\"", html);
        Assert.Contains("Price dropped from $500,000", html);
        Assert.Contains("name=\"rank\"", html);
        Assert.Contains("name=\"rating_10\"", html);
        Assert.Contains("name=\"version\" value=\"7\"", html);
        Assert.Contains("Why? Pick at least one.", html);
        Assert.Contains("name=\"reason\" value=\"hoa_fees\"", html);
        Assert.Contains("HOA or fees", html);
        Assert.Equal(4, Regex.Matches(html, "__RequestVerificationToken").Count);        // nickname, assessment, and the two stage forms
    }

    [Fact]
    public async Task The_detail_page_for_an_unknown_home_is_a_friendly_message()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = null });
        using var _f = factory;
        Assert.Contains("That home does not exist", await BodyAsync(client, "/home/999"));
    }

    [Fact]
    public async Task Without_mortgage_numbers_the_detail_page_points_to_settings()
    {
        var detail = Site.Detail() with { MonthlyCost = null, CostAssumptionsComplete = false };
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = detail });
        using var _f = factory;
        var html = await BodyAsync(client, "/home/1");
        Assert.Contains("Add your mortgage numbers", html);
        Assert.DoesNotContain("all-in", html);
    }

    [Fact]
    public async Task An_unknown_hoa_reads_differently_from_no_hoa()
    {
        var unknown = Site.Detail() with { HoaFees = [], HoaMonthlyTotal = 0m, HoaNoneConfirmed = false };
        var none = unknown with { HoaNoneConfirmed = true };
        var (factory, client, api) = await SignedInAsync(new FakeApi { Detail = unknown });
        using var _f = factory;
        Assert.Contains("HOA unknown.", await BodyAsync(client, "/home/1"));
        api.Detail = none;
        Assert.Contains("No HOA.", await BodyAsync(client, "/home/1"));
    }

    [Fact]
    public async Task A_passed_home_shows_why_it_was_passed_and_only_offers_reconsider()
    {
        var detail = Site.Detail(stage: "passed", options: [new StageOptionDto("want_to_tour", "Reconsider: want to tour", "reconsider", true, ["price_dropped", "other"])]) with
        {
            PassReasons = ["price", "hoa_fees"], PassNote = "too much",
        };
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = detail });
        using var _f = factory;
        var html = await BodyAsync(client, "/home/1");
        Assert.Contains("Passed because: Price, HOA or fees. too much", html);
        Assert.Contains("Why are you reconsidering?", html);
        Assert.Contains("Price dropped", html);
    }

    [Fact]
    public async Task The_changes_page_groups_by_day_and_links_each_home()
    {
        var now = DateTimeOffset.UtcNow;
        var feed = new ChangeFeedDto(
            [new ChangeDto(now.AddMinutes(-30), 1, "Clean Pink Spa", "Back on the market", "back_on_market"), new ChangeDto(now.AddDays(-3), 2, "Sm Rambler", "Now pending", "availability_change")],
            FakeApi.Ok());
        var (factory, client, _) = await SignedInAsync(new FakeApi { Feed = feed });
        using var _f = factory;
        var html = await BodyAsync(client, "/changes");
        Assert.Contains("Back on the market", html);
        Assert.Contains("href=\"/home/2\"", html);
        Assert.Contains("<h2>", html);
    }

    [Fact]
    public async Task The_changes_page_says_so_when_nothing_changed_and_passes_the_window()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        Assert.Contains("Nothing has changed in the last 30 days", await BodyAsync(client, "/changes?days=30"));
        Assert.Contains(api.Calls, c => c.Op == "changes" && (int?)c.Arg == 30);
        await client.GetAsync("/changes?days=5");     // an odd value falls back to 14
        Assert.Contains(api.Calls, c => c.Op == "changes" && (int?)c.Arg == 14);
    }

    [Fact]
    public async Task Settings_shows_the_current_numbers_as_percent_and_a_csv_link()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Assumptions = new(0.065m, 30, 0.10m, 0.006m, 1500m, 0m) });
        using var _f = factory;
        var html = await BodyAsync(client, "/settings");
        Assert.Contains("name=\"rate\" inputmode=\"decimal\" value=\"6.5\"", html);
        Assert.Contains("name=\"down\" inputmode=\"decimal\" value=\"10\"", html);
        Assert.Contains("value=\"1500\"", html);
        Assert.Contains("/export/homes.csv", html);
    }

    [Fact]
    public async Task An_api_failure_is_shown_as_a_message_not_a_crash()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        api.Fail = new ApiException(503, "Homey is not ready yet.");
        var r = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Homey is not ready yet.", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_csv_download_is_a_file()
    {
        var (factory, client, _) = await SignedInAsync();
        using var _f = factory;
        var r = await client.GetAsync("/export/homes.csv");
        Assert.Equal("text/csv", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal("homey-homes.csv", r.Content.Headers.ContentDisposition!.FileName);
    }

    [Fact]
    public async Task Navigation_appears_only_when_signed_in()
    {
        using var factory = new WebFactory(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") });
        var client = Site.Client(factory);
        Assert.DoesNotContain("What changed", await BodyAsync(client, "/signin"));
        await Site.SignInAsync(client);
        Assert.Contains("What changed", await BodyAsync(client, "/"));
    }
}

public class ActionTests
{
    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi? api = null)
    {
        api ??= new FakeApi { Detail = Site.Detail(), List = new([Site.Card()], 0, true, FakeApi.Ok(), "active") };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static string Where(HttpResponseMessage r) => r.Headers.Location!.OriginalString;

    [Fact]
    public async Task Saving_the_rating_sends_rank_notes_ratings_and_the_version_then_redirects_back_with_a_message()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var r = await Site.PostFormAsync(client, "/home/1", "/actions/homes/1/assessment",
            ("rank", "3"), ("notes", "nice yard"), ("rating_10", "high"), ("rating_11", ""), ("version", "7"));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("/home/1?msg=", Where(r));
        var dto = (AssessmentUpdateDto)api.Calls.Single(c => c.Op == "assessment").Arg!;
        Assert.Equal((3, "nice yard", 7u), (dto.Rank, dto.Notes, dto.Version));
        Assert.Equal("high", dto.Ratings[10]);
        Assert.Equal("", dto.Ratings[11]);
    }

    [Fact]
    public async Task A_blank_rank_clears_it_and_text_that_is_not_a_number_is_refused_without_calling_the_api()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        await Site.PostFormAsync(client, "/home/1", "/actions/homes/1/assessment", ("rank", ""), ("notes", ""));
        Assert.Null(((AssessmentUpdateDto)api.Calls.Single(c => c.Op == "assessment").Arg!).Rank);

        api.Calls.Clear();
        var bad = await Site.PostFormAsync(client, "/home/1", "/actions/homes/1/assessment", ("rank", "first"));
        Assert.Contains("err=", Where(bad));
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task An_api_refusal_comes_back_as_a_message_on_the_same_page()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/home/1");
        api.Fail = new ApiException(409, "Someone changed this home since you opened it. Reload the page and try again.");
        var r = await Site.PostWithTokenAsync(client, token, "/actions/homes/1/assessment", ("rank", "1"));
        Assert.StartsWith("/home/1?err=", Where(r));

        api.Fail = null;
        // the message then shows on the page, escaped
        var page = await (await client.GetAsync(Where(r))).Content.ReadAsStringAsync();
        Assert.Contains("Someone changed this home", page);
    }

    [Fact]
    public async Task A_stage_change_sends_the_target_the_chosen_reasons_and_the_note()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/home/1");
        var r = await client.PostAsync("/actions/homes/1/stage", new FormUrlEncodedContent(
        [
            new("to", "passed"), new("reason", "price"), new("reason", "hoa_fees"), new("note", "too much"), new("__RequestVerificationToken", token),
        ]));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var dto = (StageChangeDto)api.Calls.Single(c => c.Op == "stage").Arg!;
        Assert.Equal("passed", dto.To);
        Assert.Equal(["price", "hoa_fees"], dto.Reasons);
        Assert.Equal("too much", dto.Note);
    }

    [Fact]
    public async Task A_pass_with_no_reason_is_refused_by_the_api_and_the_message_shows()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/home/1");
        api.Fail = new ApiException(400, "Pick at least one reason.");
        var r = await Site.PostWithTokenAsync(client, token, "/actions/homes/1/stage", ("to", "passed"));
        Assert.Contains("err=Pick%20at%20least%20one%20reason.", Where(r));
    }

    [Fact]
    public async Task Adding_a_home_sends_what_was_pasted_and_lands_on_the_new_home_with_the_message()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        api.AddResult = new AddHomeResultDto(42, "Added. The next refresh fills in the details.", false);

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/add", ("input", "3320 Atterberry Ln"));

        Assert.Equal("3320 Atterberry Ln", (string)api.Calls.Single(c => c.Op == "add").Arg!);
        Assert.StartsWith("/home/42?msg=", Where(r));
    }

    [Fact]
    public async Task A_home_that_could_not_be_added_comes_back_to_the_list_with_the_reason()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/");
        api.Fail = new ApiException(404, "OneHome has no listing at 1 Nowhere St.");

        var r = await Site.PostWithTokenAsync(client, token, "/actions/homes/add", ("input", "1 Nowhere St"));

        Assert.StartsWith("/?err=OneHome%20has%20no%20listing", Where(r));
    }

    [Fact]
    public async Task The_homes_page_offers_the_add_a_home_form()
    {
        var (factory, client, _) = await SignedInAsync();
        using var _f = factory;
        var html = await (await client.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Contains("Add a home", html);
        Assert.Contains("action=\"/actions/homes/add\"", html);
    }

    [Fact]
    public async Task The_nickname_is_sent_as_typed()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        await Site.PostFormAsync(client, "/home/1", "/actions/homes/1/nickname", ("nickname", "Clean Pink Spa"));
        Assert.Equal("Clean Pink Spa", ((NicknameUpdateDto)api.Calls.Single(c => c.Op == "nickname").Arg!).Nickname);
    }

    [Fact]
    public async Task Mortgage_numbers_typed_as_percent_reach_the_api_as_fractions_and_blanks_stay_blank()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        await Site.PostFormAsync(client, "/settings", "/actions/assumptions",
            ("rate", "6.5"), ("term", "30"), ("down", "20"), ("insurance", "$1,500"), ("taxrate", ""), ("pmi", "0.6"));

        var dto = (CostAssumptionsDto)api.Calls.Single(c => c.Op == "assumptions").Arg!;
        Assert.Equal((0.065m, 30, 0.20m, null, 1500m, 0.006m), (dto.InterestRate, dto.TermYears, dto.DownPaymentPct, dto.PropertyTaxRate, dto.InsuranceAnnual, dto.PmiAnnualRate));
    }

    [Fact]
    public async Task Leaving_the_rate_blank_sends_null_not_zero()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        await Site.PostFormAsync(client, "/settings", "/actions/assumptions", ("rate", ""), ("term", "30"), ("down", ""), ("insurance", ""));
        var dto = (CostAssumptionsDto)api.Calls.Single(c => c.Op == "assumptions").Arg!;
        Assert.Null(dto.InterestRate);
        Assert.Null(dto.DownPaymentPct);
        Assert.Null(dto.InsuranceAnnual);
    }

    [Theory]
    [InlineData("Succeeded", "msg=")]
    [InlineData("Throttled", "err=")]
    [InlineData("AlreadyRunning", "err=")]
    [InlineData("NeedsNewLink", "err=")]
    [InlineData("Blocked", "err=")]
    [InlineData("Failed", "err=")]
    public async Task The_refresh_button_turns_each_outcome_into_a_plain_message(string outcome, string expectedKey)
    {
        var api = new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active"), Sync = new SyncRunDto(outcome, 5, 1, 0, 2, "boom", 120) };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;
        var r = await Site.PostFormAsync(client, "/", "/actions/sync");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("/?" + expectedKey, Where(r));
    }

    [Fact]
    public async Task A_post_without_the_antiforgery_token_is_refused_and_does_nothing()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var r = await client.PostAsync("/actions/homes/1/stage", new FormUrlEncodedContent([new("to", "passed"), new("reason", "price")]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.DoesNotContain(api.Calls, c => c.Op == "stage");
    }

    [Fact]
    public async Task Long_messages_are_cut_so_a_redirect_cannot_be_abused_to_show_a_wall_of_text()
    {
        var (factory, client, api) = await SignedInAsync();
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/home/1");
        api.Fail = new ApiException(400, new string('x', 900));
        var r = await Site.PostWithTokenAsync(client, token, "/actions/homes/1/nickname", ("nickname", "n"));
        Assert.True(Where(r).Length < 300);
    }
}
