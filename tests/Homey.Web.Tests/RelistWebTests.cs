using System.Net;
using System.Text.RegularExpressions;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class RelistFormatTests
{
    [Theory]
    [InlineData(100, new[] { 99, 1 }, "100 days on market (99 + 1)")]
    [InlineData(13, null, "13 days on market")]
    [InlineData(2, new[] { 1, 1 }, "2 days on market (1 + 1)")]
    [InlineData(1, null, "1 day on market")]
    [InlineData(0, null, "listed today")]
    [InlineData(null, null, "")]
    public void Days_on_market_shows_the_sum_and_what_it_is_the_sum_of_for_a_relisted_home(int? days, int[]? parts, string expected) =>
        Assert.Equal(expected, Format.DaysOnMarket(days, parts));
}

public class RelistWebTests
{
    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi api)
    {
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> PageAsync(HttpClient c, string url) => System.Net.WebUtility.HtmlDecode(await (await c.GetAsync(url)).Content.ReadAsStringAsync());

    private static readonly RelistQuestionDto Question = new(8, "5361 Candlespice, Las Vegas", "2839324", "5361 Candlespice, Las Vegas", "active", false);

    [Fact]
    public async Task A_recent_relist_shows_a_notice_at_the_top_of_the_home_page_and_nothing_when_there_is_none()
    {
        var notice = new RelistNoticeDto(1, "Clean Pink Spa", "Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days", new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail() with { Relisted = notice } });
        using var _f = factory;

        var html = await PageAsync(client, "/home/1");

        Assert.Contains("<p class=\"note relisted\">Relisted Dec 10: Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days.</p>", html);
        Assert.DoesNotContain("relist-question", html);
        var (factory2, client2, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail() });
        using var _f2 = factory2;
        Assert.DoesNotContain("note relisted", await PageAsync(client2, "/home/1"));
    }

    [Fact]
    public async Task A_doubtful_match_is_put_as_a_question_with_a_yes_and_a_no_that_carry_the_other_home()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail() with { RelistQuestion = Question } });
        using var _f = factory;

        var html = await PageAsync(client, "/home/1");

        Assert.Contains("<h2>Is this the same home?</h2>", html);
        Assert.Contains("<a href=\"/home/8\">5361 Candlespice, Las Vegas</a> (MLS 2839324, active)", Regex.Replace(html, @"\s+", " "));
        Assert.Matches("<form method=\"post\" action=\"/actions/homes/1/relist/merge\">\\s*<input type=\"hidden\" name=\"__RequestVerificationToken\"[^>]*>\\s*<input type=\"hidden\" name=\"other\" value=\"8\" />", html);
        Assert.Contains("action=\"/actions/homes/1/relist/not-same\"", html);
        Assert.Contains("Yes, merge them", html);
        Assert.Contains("No, different homes", html);
    }

    [Fact]
    public async Task The_list_says_which_homes_were_relisted_lately()
    {
        var list = new HomeListDto([Site.Card(1, "Candlespice")], 0, true, FakeApi.Ok(), "active", Relisted:
            [new RelistNoticeDto(1, "Candlespice", "Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days", DateTimeOffset.UtcNow)]);
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = list });
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Contains("<a href=\"/home/1\">Candlespice</a> was relisted: Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days.", html);
    }

    [Fact]
    public async Task The_card_shows_the_days_as_a_sum_for_a_relisted_home()
    {
        var card = Site.Card(1, "Candlespice") with { DaysOnMarket = 100, DaysOnMarketParts = [99, 1] };
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([card], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;

        Assert.Contains("100 days on market (99 + 1)", await PageAsync(client, "/"));
    }

    [Fact]
    public async Task Yes_sends_the_answer_to_the_api_and_lands_on_the_home_that_remains()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi { Detail = Site.Detail(), RelistResult = new RelistResultDto(5, "Merged: this home is now MLS 2839324, and the old listing (MLS 2811534) is in its history.") });
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/home/1", "/actions/homes/1/relist/merge", ("other", "8"));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("/home/5?msg=Merged", r.Headers.Location!.OriginalString);
        var call = Assert.Single(api.Calls, c => c.Op == "relist-merge");
        Assert.Equal((1, 8), (call.Id, (int)call.Arg!));
    }

    [Fact]
    public async Task No_is_sent_to_the_api_and_returns_to_the_same_home()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi { Detail = Site.Detail() });
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/home/1", "/actions/homes/1/relist/not-same", ("other", "8"));

        Assert.Equal("/home/1?msg=Noted: not the same home.", Uri.UnescapeDataString(r.Headers.Location!.OriginalString));
        Assert.Single(api.Calls, c => c.Op == "relist-no");
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("not-same")]
    public async Task A_missing_or_junk_other_home_is_an_error_message_and_never_reaches_the_api(string action)
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi { Detail = Site.Detail() });
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/home/1", $"/actions/homes/1/relist/{action}", ("other", "abc"));

        Assert.StartsWith("/home/1?err=", r.Headers.Location!.OriginalString);
        Assert.DoesNotContain(api.Calls, c => c.Op.StartsWith("relist"));
    }

    // ---------- the refresh message

    [Fact]
    public async Task A_refresh_that_merged_a_relist_says_so_and_links_to_the_merged_home()
    {
        var sync = new SyncRunDto("Succeeded", 59, 0, 0, 0, null, null, [84]);
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active"), Sync = sync });
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/sync");
        var where = r.Headers.Location!.OriginalString;

        Assert.Contains("open=84", where);
        var html = await PageAsync(client, where);
        Assert.Contains("Refreshed: 59 homes checked, 0 changed. 1 home was relisted under a new MLS number and merged into the home you already had.", html);
        Assert.Matches("Open: <a href=\"/home/84\">the merged home</a>", html);
    }

    [Fact]
    public async Task Several_merges_get_numbered_links_and_a_plain_refresh_has_none()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active"), Sync = new SyncRunDto("Succeeded", 59, 3, 0, 4, null, null, [84, 91]) });
        using var _f = factory;
        var many = await PageAsync(client, (await Site.PostFormAsync(client, "/", "/actions/sync")).Headers.Location!.OriginalString);
        Assert.Contains("2 homes were relisted under new MLS numbers and merged into the homes you already had.", many);
        Assert.Contains("<a href=\"/home/84\">merged home 1</a>, <a href=\"/home/91\">merged home 2</a>", many);

        var (factory2, client2, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active"), Sync = new SyncRunDto("Succeeded", 59, 0, 0, 0, null, null) });
        using var _f2 = factory2;
        var plain = await PageAsync(client2, (await Site.PostFormAsync(client2, "/", "/actions/sync")).Headers.Location!.OriginalString);
        Assert.Contains("Refreshed: 59 homes checked, 0 changed.", plain);
        Assert.DoesNotContain("relisted", plain);
        Assert.DoesNotContain("flash-links", plain);
    }

    [Theory]
    [InlineData("abc,-4,0,1e3,<script>")]
    [InlineData(",,,")]
    public async Task Junk_in_the_open_list_never_makes_a_link(string open)
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;

        var html = await PageAsync(client, "/?msg=Refreshed.&open=" + Uri.EscapeDataString(open));

        Assert.Contains("Refreshed.", html);
        Assert.DoesNotContain("flash-links", html);
        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public async Task An_error_message_never_carries_links()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;

        Assert.DoesNotContain("flash-links", await PageAsync(client, "/?err=Nope&open=5"));
    }

    // ---------- a possible duplicate

    [Fact]
    public async Task The_list_says_a_new_favorite_may_be_a_home_already_passed_on_and_the_card_is_flagged()
    {
        var list = new HomeListDto([Site.Card(8, "10228 Donde, Las Vegas") with { PossibleDuplicateOf = "10228 Donde Ave" }], 1, true, FakeApi.Ok(), "active",
            Duplicates: [new DuplicateNoticeDto(8, "10228 Donde, Las Vegas", 3, "10228 Donde Ave", "2799986", "passed")]);
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = list });
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.Contains("<a href=\"/home/8\">10228 Donde, Las Vegas</a> may be the same home as <a href=\"/home/3\">10228 Donde Ave</a> (MLS 2799986, passed). Open it to say whether they are the same home.", html);
        Assert.Contains(">Possible duplicate</span>", html);
        Assert.Contains("Same address as 10228 Donde Ave.", html);
    }

    [Fact]
    public async Task A_list_with_no_doubtful_pairs_has_no_duplicate_notice_or_chip()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([Site.Card(1, "Plain")], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;

        var html = await PageAsync(client, "/");

        Assert.DoesNotContain("note duplicate", html);
        Assert.DoesNotContain("Possible duplicate", html);
    }

    [Fact]
    public async Task A_refresh_that_found_a_possible_duplicate_says_so_with_a_link_to_the_new_favorite_and_a_merge_too_without_cutting_the_message()
    {
        var sync = new SyncRunDto("Succeeded", 59, 1, 0, 1, null, null, [84], [150]);
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active"), Sync = sync });
        using var _f = factory;

        var where = (await Site.PostFormAsync(client, "/", "/actions/sync")).Headers.Location!.OriginalString;
        var html = await PageAsync(client, where);

        Assert.Contains("1 new favorite looks like a home you already have: check whether it is the same home.", html);
        Assert.Contains("1 home was relisted under a new MLS number and merged into the home you already had.", html);   // the long message is whole
        Assert.Matches("Check: <a href=\"/home/150\">the new favorite</a>", html);
        Assert.Matches("Open: <a href=\"/home/84\">the merged home</a>", html);
    }

    [Theory]
    [InlineData("abc,-1,0")]
    [InlineData(",,")]
    public async Task Junk_in_the_check_list_never_makes_a_link(string dup)
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;

        Assert.DoesNotContain("flash-links", await PageAsync(client, "/?msg=Refreshed.&dup=" + Uri.EscapeDataString(dup)));
    }
}
