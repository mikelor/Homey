using Homey.Data;
using Homey.Digest;

namespace Homey.Digest.Tests;

public class RendererTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static DigestReport Sample(string nickname = "Clean Pink Spa", params string[] problems)
    {
        var home = new HomeContext(1, "2801495", nickname, "9537 Wooden Pier Way", Stage.WantToTour, 2, 485000m);
        var urgent = new DigestEntry(home, DigestTier.Urgent, ["Price dropped from $500,000 to $485,000 (-$15,000, -3.0%)", "Now pending"], [1, 2]);
        return new DigestReport(Now, problems, [urgent], [], [], 41, 11, [1, 2], "Homey: 1 urgent");
    }

    [Fact]
    public void Text_has_the_sections_the_nickname_the_address_and_the_changes()
    {
        var text = DigestRenderer.Text(Sample());
        Assert.Contains("URGENT", text);
        Assert.Contains("#2 Clean Pink Spa", text);
        Assert.Contains("9537 Wooden Pier Way", text);
        Assert.Contains("MLS 2801495", text);
        Assert.Contains("- Price dropped from $500,000 to $485,000", text);
        Assert.Contains("- Now pending", text);
        Assert.Contains("11 new favorites waiting", text);
        Assert.Contains("41", text);
    }

    [Fact]
    public void Text_puts_problems_before_everything_else()
    {
        var text = DigestRenderer.Text(Sample(problems: "OneHome rejected the link. Ask your agent for a new link."));
        Assert.True(text.IndexOf("NEEDS ATTENTION", StringComparison.Ordinal) < text.IndexOf("URGENT", StringComparison.Ordinal));
        Assert.Contains("Ask your agent for a new link", text);
    }

    [Fact]
    public void Empty_sections_are_left_out()
    {
        var text = DigestRenderer.Text(Sample());
        Assert.DoesNotContain("TODAY", text);
        Assert.DoesNotContain("WEEKLY", text);
    }

    [Fact]
    public void Html_escapes_everything_that_came_from_a_person_or_a_listing()
    {
        var html = DigestRenderer.Html(Sample(nickname: "<script>alert(1)</script> & co"));
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("&amp; co", html);
    }

    [Fact]
    public void Html_is_a_small_self_contained_page_with_no_remote_content()
    {
        var html = DigestRenderer.Html(Sample());
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("viewport", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("Clean Pink Spa", html);
    }

    [Fact]
    public void A_home_without_a_rank_shows_no_rank_marker()
    {
        var home = new HomeContext(1, "9", "Nick", null, null, null, null);
        var d = new DigestReport(Now, [], [], [new DigestEntry(home, DigestTier.Daily, ["New favorite on OneHome"], [1])], [], 1, 1, [1], "s");
        var text = DigestRenderer.Text(d);
        Assert.DoesNotContain("#", text.Split('\n').First(l => l.Contains("Nick")));
    }
}
