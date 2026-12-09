using System.Text.RegularExpressions;
using Homey.Contracts;

namespace Homey.Web.Tests;

public class ButtonOrderTests
{
    private static StageOptionDto Move(string to, string label, int order, string kind = "normal", params string[] reasons) => new(to, label, kind, reasons.Length > 0, reasons, order);

    // A Review card as the Api sends it, in the Api's order.
    private static readonly StageOptionDto[] ReviewMoves =
    [
        Move("new_candidate", "Back to inbox", 0),
        Move("want_to_tour", "Want to tour", 2),
        Move("passed", "Pass", 100, "pass", "price", "location"),
    ];

    private static async Task<(WebFactory Factory, HttpClient Client)> SignedInAsync(string view, params HomeCardDto[] homes)
    {
        var factory = new WebFactory(new FakeApi { List = new(homes, 0, true, FakeApi.Ok(), view) });
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client);
    }

    private static int At(string html, string text) => html.IndexOf(text, StringComparison.Ordinal);

    [Fact]
    public async Task A_card_shows_its_buttons_in_the_order_the_api_gave()
    {
        var (factory, client) = await SignedInAsync("review", Site.Card(1, "One", stage: "needs_review") with { QuickActions = ReviewMoves });
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync();
        var card = Regex.Match(html, "<div class=\"quick\">.*?</div>\\s*</div>", RegexOptions.Singleline).Value;

        Assert.True(At(card, ">Back to inbox<") < At(card, ">Want to tour<"));
        Assert.True(At(card, ">Want to tour<") < At(card, ">Pass<"));
    }

    [Fact]
    public async Task The_select_several_bar_uses_the_same_order_as_the_cards_not_alphabetical()
    {
        // Alphabetically the targets are new_candidate, passed, want_to_tour (Pass in the middle); by place Pass must be last.
        var (factory, client) = await SignedInAsync("review", Site.Card(1, "One", stage: "needs_review") with { QuickActions = ReviewMoves });
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync();
        var bar = html[At(html, "class=\"bulk-actions\"")..];

        Assert.True(At(bar, ">Back to inbox<") < At(bar, ">Want to tour<"));
        Assert.True(At(bar, ">Want to tour<") < At(bar, "Pass</summary>"));
    }

    [Fact]
    public async Task The_bar_orders_a_mixed_list_by_place_has_one_button_per_target_and_does_not_depend_on_which_card_comes_first()
    {
        var inbox = Site.Card(1, "Inbox", stage: "new_candidate") with { QuickActions = [Move("needs_review", "Send to review", 1)] };
        var tour = Site.Card(2, "Tour", stage: "want_to_tour") with { QuickActions = [Move("passed", "Pass", 100, "pass", "price"), Move("needs_review", "Back to review", 1)] };

        string Bar(string html) => html[At(html, "class=\"bulk-actions\"")..];
        string[] Labels(string bar) => Regex.Matches(bar, "class=\"quick-btn[^\"]*\"[^>]*>([^<]+)<").Select(m => m.Groups[1].Value).ToArray();

        var (factoryA, clientA) = await SignedInAsync("active", tour, inbox);
        using var _a = factoryA;
        var (factoryB, clientB) = await SignedInAsync("active", inbox, tour);
        using var _b = factoryB;
        var one = Labels(Bar(await (await clientA.GetAsync("/")).Content.ReadAsStringAsync()));
        var two = Labels(Bar(await (await clientB.GetAsync("/")).Content.ReadAsStringAsync()));

        Assert.Equal(one, two);                                    // the same bar either way round
        Assert.Equal(["Back to review", "Pass"], one);             // one button for Needs review, then Pass last
    }

    [Fact]
    public async Task The_reason_picker_is_a_panel_inside_its_details_so_the_pass_button_stays_on_the_row()
    {
        var (factory, client) = await SignedInAsync("review", Site.Card(1, "One", stage: "needs_review") with { QuickActions = ReviewMoves });
        using var _f = factory;

        var html = await (await client.GetAsync("/?view=review")).Content.ReadAsStringAsync();

        Assert.Matches("<details class=\"quick-pass\">\\s*<summary[^>]*>Pass</summary>\\s*<form[^>]*class=\"reason-panel\"", html);
        Assert.Matches("<details class=\"quick-pass\">\\s*<summary[^>]*>Pass</summary>\\s*<div class=\"reason-panel\">", html);
    }

    [Fact]
    public async Task The_buttons_are_styled_to_stay_on_one_row_and_the_picker_to_float()
    {
        var (factory, client) = await SignedInAsync("review");
        using var _f = factory;

        var css = await (await client.GetAsync("/app.css")).Content.ReadAsStringAsync();
        var quick = Regex.Match(css, @"\.quick \{[^}]*\}").Value;
        var pass = Regex.Match(css, @"\.quick-pass \{[^}]*\}").Value;
        var bar = Regex.Match(css, @"\.bulk-actions \{[^}]*\}").Value;

        Assert.Contains("flex-wrap: nowrap", quick);
        Assert.Contains("flex-wrap: nowrap", bar);
        Assert.DoesNotContain("flex-basis: 100%", pass);                      // the old rule that sent Pass to its own line
        Assert.Contains("white-space: nowrap", Regex.Match(css, @"\.quick-btn \{[^}]*\}", RegexOptions.Singleline).Value);
        Assert.Matches(@"\.quick \.reason-panel[^{]*\{[^}]*position: absolute", css);
    }
}
