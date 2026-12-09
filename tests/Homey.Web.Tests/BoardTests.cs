using System.Net;
using Homey.Contracts;
using Homey.Web;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class RankingMovesTests
{
    private static readonly int[] Three = [10, 20, 30];

    [Fact]
    public void A_full_board_does_not_grow_past_the_limit_when_a_new_home_is_sent_to_the_top()
    {
        var full = Enumerable.Range(1, RankingMoves.MaxHomes).ToList();
        Assert.Equal(full, RankingMoves.Apply(full, "top:9999"));
        Assert.Equal(RankingMoves.MaxHomes, RankingMoves.Apply(full, "top:5")!.Count);   // an already-ranked home still moves
        Assert.Equal(5, RankingMoves.Apply(full, "top:5")![0]);
    }

    [Theory]
    [InlineData("up:20", new[] { 20, 10, 30 })]
    [InlineData("up:30", new[] { 10, 30, 20 })]
    [InlineData("down:10", new[] { 20, 10, 30 })]
    [InlineData("down:20", new[] { 10, 30, 20 })]
    [InlineData("top:30", new[] { 30, 10, 20 })]
    [InlineData("top:10", new[] { 10, 20, 30 })]
    [InlineData("remove:20", new[] { 10, 30 })]
    [InlineData("add:40", new[] { 10, 20, 30, 40 })]
    [InlineData("reorder", new[] { 10, 20, 30 })]
    public void Each_button_gives_the_new_order(string op, int[] expected) => Assert.Equal(expected, RankingMoves.Apply(Three, op));

    [Theory]
    [InlineData("up:10")]       // already first
    [InlineData("down:30")]     // already last
    [InlineData("up:99")]       // a home that is no longer in the list (a stale page)
    [InlineData("down:99")]
    [InlineData("remove:99")]
    [InlineData("add:20")]      // already ranked
    public void A_move_that_makes_no_sense_on_a_stale_page_changes_nothing(string op) => Assert.Equal(Three, RankingMoves.Apply(Three, op));

    [Fact]
    public void Making_an_unranked_home_number_one_puts_it_first_and_it_may_start_an_empty_list()
    {
        Assert.Equal([5], RankingMoves.Apply([], "top:5"));
        Assert.Equal([5], RankingMoves.Apply([], "add:5"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sideways:10")]
    [InlineData("up")]
    [InlineData("up:abc")]
    [InlineData("up:0")]
    [InlineData("up:-4")]
    [InlineData("drop table:1")]
    public void A_button_that_is_not_understood_is_refused(string? op) => Assert.Null(RankingMoves.Apply(Three, op));

    [Fact]
    public void Repeated_ids_in_the_posted_order_are_ignored_and_the_list_is_capped()
    {
        Assert.Equal([10, 20], RankingMoves.Apply([10, 20, 10, 20], "reorder"));
        var huge = Enumerable.Range(1, 800).ToList();
        Assert.Equal(RankingMoves.MaxHomes, RankingMoves.Apply(huge, "reorder")!.Count);
        Assert.Equal(RankingMoves.MaxHomes, RankingMoves.Apply(Enumerable.Range(1, RankingMoves.MaxHomes).ToList(), "add:9999")!.Count);
    }
}

public class BoardPageTests
{
    private static HomeCardDto Card(int id, string name, int? rank, string stage = "want_to_tour", decimal? score = 80m) =>
        new(id, name, name, name + " St", "MLS" + id, stage, "active", 500000m, null, null, null, rank, score, 4, 4, true, false, null, null);

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(params HomeCardDto[] homes)
    {
        var api = new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), "active") };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static string Where(HttpResponseMessage r) => r.Headers.Location!.OriginalString;

    [Fact]
    public async Task The_board_asks_for_every_live_home_so_homes_being_toured_stay_on_it()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "Touring", 1, stage: "want_to_tour"));
        using var _f = factory;

        var html = await (await client.GetAsync("/board")).Content.ReadAsStringAsync();

        Assert.Contains("Touring", html);
        Assert.Contains(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "current");
        Assert.DoesNotContain(api.Calls, c => c.Op == "homes" && (string?)c.Arg == "active");
    }

    [Fact]
    public async Task The_board_lists_ranked_homes_in_order_and_the_rest_apart_with_the_drag_script()
    {
        var (factory, client, _) = await SignedInAsync(Card(1, "Zeta", 2), Card(2, "Alpha", 1), Card(3, "Unranked One", null), Card(4, "Beta", 3));
        using var _f = factory;

        var html = await (await client.GetAsync("/board")).Content.ReadAsStringAsync();

        Assert.True(html.IndexOf("Alpha", StringComparison.Ordinal) < html.IndexOf("Zeta", StringComparison.Ordinal));
        Assert.True(html.IndexOf("Zeta", StringComparison.Ordinal) < html.IndexOf("Beta", StringComparison.Ordinal));
        Assert.Contains("Not ranked yet", html);
        Assert.Contains("Unranked One", html);
        Assert.Matches("<script src=\"/board\\.js\\?v=[0-9a-f]{10}\"", html);          // versioned, so a browser never keeps an old copy
        Assert.Contains("id=\"ranking\"", html);
        Assert.Contains("#1", html);
        Assert.Contains("name=\"order\" value=\"2\"", html);      // Alpha is first, so its id leads the posted order
        Assert.Contains("value=\"up:1\"", html);
        Assert.Contains("value=\"down:2\"", html);
        Assert.Contains("value=\"remove:4\"", html);
        Assert.Contains("value=\"add:3\"", html);
        Assert.Contains("value=\"top:3\"", html);
    }

    [Fact]
    public async Task The_first_cannot_move_up_and_the_last_cannot_move_down()
    {
        var (factory, client, _) = await SignedInAsync(Card(1, "Alpha", 1), Card(2, "Beta", 2));
        using var _f = factory;

        var html = await (await client.GetAsync("/board")).Content.ReadAsStringAsync();

        Assert.Matches(@"<button[^>]*value=""up:1""[^>]*disabled", html);
        Assert.DoesNotMatch(@"<button[^>]*value=""up:2""[^>]*disabled", html);
        Assert.Matches(@"<button[^>]*value=""down:2""[^>]*disabled", html);
    }

    [Fact]
    public async Task The_top_five_are_marked_because_the_digest_watches_them()
    {
        var homes = Enumerable.Range(1, 7).Select(i => Card(i, "Home" + i, i)).ToArray();
        var (factory, client, _) = await SignedInAsync(homes);
        using var _f = factory;

        var html = await (await client.GetAsync("/board")).Content.ReadAsStringAsync();

        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(html, "<li data-id=\"\\d+\" class=\"ranked-top\"").Count);
        Assert.Contains("The top 5", html);
    }

    [Fact]
    public async Task With_nothing_ranked_the_page_says_so_and_still_offers_every_home()
    {
        var (factory, client, _) = await SignedInAsync(Card(1, "Alpha", null));
        using var _f = factory;

        var html = await (await client.GetAsync("/board")).Content.ReadAsStringAsync();

        Assert.Contains("Nothing ranked yet", html);
        Assert.Contains("value=\"add:1\"", html);
    }

    [Fact]
    public async Task Pressing_move_up_sends_the_whole_new_order_and_comes_back_to_the_board()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "A", 1), Card(2, "B", 2), Card(3, "C", 3));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/board", "/actions/board", ("order", "1"), ("order", "2"), ("order", "3"), ("op", "up:3"));

        Assert.Equal([1, 3, 2], ((RankingDto)api.Calls.Single(c => c.Op == "ranking").Arg!).PropertyIds);
        Assert.StartsWith("/board?msg=", Where(r));
    }

    [Fact]
    public async Task A_drag_sends_the_order_it_ended_in()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "A", 1));
        using var _f = factory;

        await Site.PostFormAsync(client, "/board", "/actions/board", ("order", "3"), ("order", "1"), ("order", "2"), ("op", "reorder"));

        Assert.Equal([3, 1, 2], ((RankingDto)api.Calls.Single(c => c.Op == "ranking").Arg!).PropertyIds);
    }

    [Fact]
    public async Task Adding_an_unranked_home_appends_it_and_unreadable_ids_are_dropped()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "A", 1));
        using var _f = factory;

        await Site.PostFormAsync(client, "/board", "/actions/board", ("order", "1"), ("order", "abc"), ("order", "-2"), ("order", "0"), ("op", "add:7"));

        Assert.Equal([1, 7], ((RankingDto)api.Calls.Single(c => c.Op == "ranking").Arg!).PropertyIds);
    }

    [Fact]
    public async Task A_button_that_is_not_understood_saves_nothing_and_says_so()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "A", 1));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/board", "/actions/board", ("order", "1"), ("op", "explode:1"));

        Assert.StartsWith("/board?err=", Where(r));
        Assert.DoesNotContain(api.Calls, c => c.Op == "ranking");
    }

    [Fact]
    public async Task An_api_refusal_comes_back_as_the_message_on_the_board()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "A", 1));
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/board");
        api.Fail = new ApiException(400, "One of those homes is not on your active list. Reload the page and try again.");

        var r = await Site.PostWithTokenAsync(client, token, "/actions/board", ("order", "1"), ("op", "reorder"));

        Assert.StartsWith("/board?err=One%20of%20those%20homes", Where(r));
    }

    [Fact]
    public async Task A_board_post_without_the_antiforgery_token_is_refused_and_saves_nothing()
    {
        var (factory, client, api) = await SignedInAsync(Card(1, "A", 1));
        using var _f = factory;

        var r = await client.PostAsync("/actions/board", new FormUrlEncodedContent([new("order", "1"), new("op", "remove:1")]));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.DoesNotContain(api.Calls, c => c.Op == "ranking");
    }

    [Fact]
    public async Task The_drag_script_is_served_from_our_own_site_so_the_strict_script_policy_allows_it()
    {
        var (factory, client, _) = await SignedInAsync();
        using var _f = factory;

        var response = await client.GetAsync("/board.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("pointerdown", await response.Content.ReadAsStringAsync());
        var csp = (await client.GetAsync("/board")).Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", csp);
    }

    [Fact]
    public async Task The_top_rows_do_not_reuse_the_page_headers_class_so_they_do_not_turn_sticky_and_white()
    {
        var (factory, client, _) = await SignedInAsync(Card(1, "One", 1), Card(2, "Two", 2));
        using var _f = factory;

        var html = await (await client.GetAsync("/board")).Content.ReadAsStringAsync();
        var css = await (await client.GetAsync("/app.css")).Content.ReadAsStringAsync();
        var js = await (await client.GetAsync("/board.js")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("<li data-id=\"1\" class=\"top\"", html);
        Assert.Contains("class=\"ranked-top\"", html);
        Assert.DoesNotContain(".ranking li.top", css);                     // the header's own rule is `.top`; the board must not share it
        Assert.Contains(".ranking li.ranked-top", css);
        Assert.DoesNotContain("toggle('top'", js);
        Assert.Contains("toggle('ranked-top'", js);
    }
}
