using System.Net;
using System.Text.RegularExpressions;
using Homey.Contracts;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class QuickActionWebTests
{
    private static StageOptionDto Move(string to, string label, string kind = "normal", params string[] reasons) => new(to, label, kind, reasons.Length > 0, reasons);

    private static HomeCardDto InReview(int id, string name) =>
        Site.Card(id, name, stage: "needs_review") with
        {
            QuickActions = [Move("want_to_tour", "Want to tour"), Move("passed", "Pass", "pass", "price", "location"), Move("new_candidate", "Back to the inbox")],
        };

    private static HomeCardDto Inbox(int id, string name) =>
        Site.Card(id, name, stage: "new_candidate") with { QuickActions = [Move("needs_review", "Send to review")] };

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(string view, params HomeCardDto[] homes)
    {
        var api = new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), view) };
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static async Task<string> HtmlAsync(HttpClient c, string path) => await (await c.GetAsync(path)).Content.ReadAsStringAsync();

    // ---------- the list shows the buttons

    [Fact]
    public async Task A_card_shows_its_quick_buttons_that_post_to_the_home_and_come_back_to_the_same_list()
    {
        var (factory, client, _) = await SignedInAsync("review", InReview(7, "Pink Spa"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=review");

        Assert.Contains("action=\"/actions/homes/7/stage\"", html);
        Assert.Contains("value=\"want_to_tour\"", html);
        Assert.Contains(">Want to tour<", html);
        Assert.Contains(">Back to the inbox<", html);
        Assert.Contains("name=\"from\" value=\"list\"", html);
        Assert.Contains("name=\"view\" value=\"review\"", html);
    }

    [Fact]
    public async Task Pass_opens_a_small_reason_picker_with_the_chips_and_one_button()
    {
        var (factory, client, _) = await SignedInAsync("review", InReview(7, "Pink Spa"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=review");

        Assert.Matches("<details class=\"quick-pass\">\\s*<summary[^>]*>Pass</summary>", html);
        Assert.Contains("name=\"reason\" value=\"price\"", html);
        Assert.Contains("name=\"reason\" value=\"location\"", html);
    }

    [Fact]
    public async Task The_buttons_are_never_inside_the_cards_link()
    {
        var (factory, client, _) = await SignedInAsync("review", InReview(7, "Pink Spa"), Inbox(8, "Blue Door"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=review");

        // A form or button inside an <a> is invalid HTML and breaks tapping on a phone.
        foreach (Match link in Regex.Matches(html, "<a class=\"card-main\".*?</a>", RegexOptions.Singleline))
        {
            Assert.DoesNotContain("<form", link.Value);
            Assert.DoesNotContain("<button", link.Value);
            Assert.DoesNotContain("<input", link.Value);
        }
        Assert.Equal(2, Regex.Matches(html, "<a class=\"card-main\"").Count);
    }

    [Fact]
    public async Task A_home_with_no_quick_moves_shows_no_buttons_and_the_card_still_links_to_the_home()
    {
        var (factory, client, _) = await SignedInAsync("toured", Site.Card(3, "Toured One", stage: "toured_candidate"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=toured");

        Assert.Contains("href=\"/home/3\"", html);
        Assert.DoesNotContain("action=\"/actions/homes/3/stage\"", html);
        Assert.DoesNotContain("class=\"quick\"", html);
    }

    // ---------- select several

    [Fact]
    public async Task Each_card_has_a_checkbox_that_belongs_to_the_bulk_form_and_the_bar_offers_each_move_once()
    {
        var (factory, client, _) = await SignedInAsync("review", InReview(1, "One"), InReview(2, "Two"), InReview(3, "Three"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=review");

        Assert.Equal(3, Regex.Matches(html, "type=\"checkbox\" name=\"id\" value=\"\\d+\" form=\"bulk\"").Count);
        Assert.Contains("id=\"bulk\"", html);
        Assert.Contains("action=\"/actions/homes/stage\"", html);
        Assert.Equal(1, Regex.Matches(html, "name=\"to\" value=\"want_to_tour\" class=\"quick-btn").Count);   // one button for all the homes, not one per home
        Assert.Contains("Pass selected", html);
        Assert.Contains("homes.js", html);
    }

    [Fact]
    public async Task A_list_with_nothing_to_move_has_no_checkboxes_or_bar()
    {
        var (factory, client, _) = await SignedInAsync("passed", Site.Card(4, "Gone", stage: "passed"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/?view=passed");

        Assert.DoesNotContain("id=\"bulk\"", html);
        Assert.DoesNotContain("name=\"id\"", html);
    }

    [Fact]
    public async Task A_mixed_list_offers_the_moves_of_every_stage_on_it()
    {
        var (factory, client, _) = await SignedInAsync("active", Inbox(1, "Inbox One"), InReview(2, "Review One"));
        using var _f = factory;

        var html = await HtmlAsync(client, "/");

        Assert.Contains("name=\"to\" value=\"needs_review\" class=\"quick-btn", html);
        Assert.Contains("name=\"to\" value=\"want_to_tour\" class=\"quick-btn", html);
        Assert.Contains("name=\"to\" value=\"new_candidate\" class=\"quick-btn", html);
    }

    // ---------- the posts

    [Fact]
    public async Task A_quick_button_changes_the_stage_and_returns_to_the_chip_it_came_from()
    {
        var (factory, client, api) = await SignedInAsync("review", InReview(7, "Pink Spa"));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/7/stage", ("to", "want_to_tour"), ("from", "list"), ("view", "review"));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/?view=review&msg=Updated.", r.Headers.Location!.OriginalString);
        var call = Assert.Single(api.Calls, c => c.Op == "stage");
        Assert.Equal(7, call.Id);
        Assert.Equal("want_to_tour", ((StageChangeDto)call.Arg!).To);
    }

    [Theory]
    [InlineData("active", "/?msg=Updated.")]
    [InlineData("passed", "/?view=passed&msg=Updated.")]
    [InlineData("https://evil.example", "/?msg=Updated.")]        // only the known chips are accepted
    [InlineData("", "/?msg=Updated.")]
    public async Task The_chip_to_return_to_is_checked_against_the_known_chips(string view, string expected)
    {
        var (factory, client, _) = await SignedInAsync("review", InReview(7, "Pink Spa"));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/7/stage", ("to", "want_to_tour"), ("from", "list"), ("view", view));

        Assert.Equal(expected, r.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_home_pages_own_buttons_still_return_to_the_home_page()
    {
        var (factory, client, _) = await SignedInAsync("review", InReview(7, "Pink Spa"));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/7/stage", ("to", "want_to_tour"), ("view", "review"));

        Assert.Equal("/home/7?msg=Updated.", r.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Select_several_sends_the_ticked_homes_and_the_shared_reasons_to_the_api()
    {
        var (factory, client, api) = await SignedInAsync("review", InReview(1, "One"), InReview(2, "Two"), InReview(3, "Three"));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/stage", ("id", "1"), ("id", "3"), ("id", "3"), ("to", "passed"), ("reason", "price"), ("reason", "location"), ("view", "review"));

        Assert.Equal("/?view=review&msg=Sent%202%20homes%20to%20review.", r.Headers.Location!.OriginalString);   // the message the api returned
        var dto = (BulkStageDto)Assert.Single(api.Calls, c => c.Op == "bulk").Arg!;
        Assert.Equal([1, 3], dto.Ids);
        Assert.Equal("passed", dto.To);
        Assert.Equal(["price", "location"], dto.Reasons);
    }

    [Fact]
    public async Task Select_several_with_nothing_ticked_says_so_and_asks_the_api_nothing()
    {
        var (factory, client, api) = await SignedInAsync("review", InReview(1, "One"));
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/stage", ("to", "want_to_tour"), ("view", "review"));

        Assert.StartsWith("/?view=review&err=", r.Headers.Location!.OriginalString);
        Assert.Contains("Tick", Uri.UnescapeDataString(r.Headers.Location.OriginalString));
        Assert.DoesNotContain(api.Calls, c => c.Op == "bulk");
    }

    [Fact]
    public async Task Select_several_shows_the_apis_refusal_as_an_error_on_the_same_chip()
    {
        var api = new FakeApi { List = new([InReview(1, "One")], 0, true, FakeApi.Ok(), "review"), Fail = null };
        var factory = new WebFactory(api);
        using var _f = factory;
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        var token = await Site.TokenFromAsync(client, "/");      // fetch the form token first: the list page itself must load
        api.Fail = new ApiException(400, "Pick at least one reason.");

        var r = await Site.PostWithTokenAsync(client, token, "/actions/homes/stage", ("id", "1"), ("to", "passed"), ("view", "review"));

        Assert.StartsWith("/?view=review&err=", r.Headers.Location!.OriginalString);
        Assert.Contains("Pick at least one reason", Uri.UnescapeDataString(r.Headers.Location.OriginalString));
    }

    [Fact]
    public async Task A_passed_home_that_is_still_a_favorite_on_onehome_says_so_on_its_card_and_other_homes_do_not()
    {
        var (factory, client, _) = await SignedInAsync("passed",
            Site.Card(1, "Still Fav", stage: "passed") with { IsFavorite = true },
            Site.Card(2, "Dropped", stage: "passed") with { IsFavorite = false },
            Site.Card(3, "Live", stage: "needs_review") with { IsFavorite = true });
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=passed")).Content.ReadAsStringAsync();

        Assert.Equal(1, Regex.Matches(html, "Still a favorite on OneHome</span>").Count);
        Assert.Matches("Still Fav.*?Still a favorite on OneHome</span>", Regex.Replace(html, @"\s+", " "));
    }
}
