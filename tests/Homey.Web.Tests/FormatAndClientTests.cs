using System.Net;
using System.Text;
using System.Text.Json;
using Homey.Contracts;
using Homey.Web;
using Homey.Web.Api;
using Microsoft.AspNetCore.Http;

namespace Homey.Web.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(4.0, 3.0, 2262, null, "4 bd · 3 ba · 2,262 sq ft")]
    [InlineData(3.0, 2.5, 1800, 1998, "3 bd · 2.5 ba · 1,800 sq ft · built 1998")]
    [InlineData(null, null, 1200, null, "1,200 sq ft")]
    [InlineData(2.0, null, null, null, "2 bd")]
    [InlineData(null, null, null, null, "")]
    public void Facts_lists_what_is_known_in_a_fixed_order(double? beds, double? baths, int? sqft, int? year, string expected) =>
        Assert.Equal(expected, Format.Facts((decimal?)beds, (decimal?)baths, sqft, year));

    [Fact]
    public void Money_has_dollars_and_thousands_separators_and_a_dash_for_unknown()
    {
        Assert.Equal("$485,000", Format.Money(485000m));
        Assert.Equal("$2,748", Format.Money(2748.20m));
        Assert.Equal("-", Format.Money(null));
        Assert.Equal("$2,748/mo", Format.MoneyPerMonth(2748.20m));
    }

    [Theory]
    [InlineData("new_candidate", "New candidate")]
    [InlineData("needs_review", "Needs review")]
    [InlineData("toured_candidate", "Toured, in the running")]
    [InlineData("toured_discarded", "Toured, discarded")]
    [InlineData("under_contract", "Under contract")]
    public void Stage_names_are_plain_words(string snake, string expected) => Assert.Equal(expected, Format.Stage(snake));

    [Theory]
    [InlineData("pending", true)]
    [InlineData("active_under_contract", true)]
    [InlineData("closed", true)]
    [InlineData("active", false)]
    [InlineData("coming_soon", false)]
    [InlineData(null, false)]
    public void Availability_warnings_flag_homes_that_may_be_gone(string? availability, bool warning) =>
        Assert.Equal(warning, Format.IsWarning(availability));

    [Theory]
    [InlineData("hoa_fees", "HOA or fees")]
    [InlineData("outside_lot", "Outside or lot")]
    [InlineData("price_dropped", "Price dropped")]
    [InlineData("partner_or_agent_suggestion", "Partner or agent suggestion")]
    public void Reasons_read_as_words(string snake, string expected) => Assert.Equal(expected, Format.Reason(snake));

    [Fact]
    public void Time_ago_reads_naturally()
    {
        var now = new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal("just now", Format.Ago(now.AddSeconds(-30), now));
        Assert.Equal("45 minutes ago", Format.Ago(now.AddMinutes(-45), now));
        Assert.Equal("5 hours ago", Format.Ago(now.AddHours(-5), now));
        Assert.Equal("yesterday", Format.Ago(now.AddHours(-30), now));
        Assert.Equal("4 days ago", Format.Ago(now.AddDays(-4), now));
        Assert.Equal("Nov 20", Format.Ago(now.AddDays(-19), now));
    }

    [Fact]
    public void Day_headings_use_the_local_day_not_the_utc_day()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var now = new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);          // 07:00 on the 9th, local
        Assert.Equal("Yesterday", Format.DayHeading(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero), now, zone));
        Assert.Equal("Today", Format.DayHeading(now.AddHours(1), now, zone));
        Assert.Equal("Friday, Dec 4", Format.DayHeading(new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero), now, zone));
    }

    [Theory]
    [InlineData("6.5", "0.065")]
    [InlineData(" 6.5% ", "0.065")]
    [InlineData("20", "0.2")]
    [InlineData("0", "0")]
    public void Percent_typed_in_a_form_becomes_the_fraction_the_api_stores(string text, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Format.PercentToFraction(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData(null)]
    public void Blank_or_unreadable_percent_is_null_never_zero(string? text) => Assert.Null(Format.PercentToFraction(text));

    [Fact]
    public void Fractions_show_back_as_percent_without_trailing_noise()
    {
        Assert.Equal("6.5", Format.FractionToPercent(0.065m));
        Assert.Equal("20", Format.FractionToPercent(0.20m));
        Assert.Equal("", Format.FractionToPercent(null));
    }

    [Theory]
    [InlineData("$1,200", 1200)]
    [InlineData("1200.50", 1200.50)]
    public void Dollar_amounts_accept_symbols_and_commas(string text, double expected) =>
        Assert.Equal((decimal)expected, Format.ParseDecimal(text));

    [Fact]
    public void Ints_parse_or_are_null()
    {
        Assert.Equal(7, Format.ParseInt(" 7 "));
        Assert.Null(Format.ParseInt("x"));
        Assert.Null(Format.ParseInt(""));
    }

    [Fact]
    public void Sparkline_scales_into_the_box_and_needs_two_points()
    {
        Assert.Equal("", Format.SparklinePoints([500000m], 300, 80));
        var points = Format.SparklinePoints([500000m, 485000m], 300, 80).Split(' ');
        Assert.Equal(["4,4", "296,76"], points);                          // the higher price is at the top, the lower at the bottom
    }

    [Fact]
    public void A_flat_price_draws_a_flat_line()
    {
        var ys = Format.SparklinePoints([500000m, 500000m, 500000m], 300, 80).Split(' ').Select(p => p.Split(',')[1]).Distinct().ToArray();
        Assert.Equal(["40"], ys);
    }
}

public class HomeyApiClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json") };

    private static HomeyApiClient Client(Handler h) => new(new HttpClient(h) { BaseAddress = new Uri("http://api.test/") });

    [Fact]
    public async Task Asks_for_the_right_view_and_reads_the_list()
    {
        var h = new Handler(_ => Json(new HomeListDto([], 3, true, new SyncStatusDto("succeeded", null, null, 0, false), "passed")));
        var list = await Client(h).HomesAsync("passed");
        Assert.Equal("/api/homes", h.Seen[0].RequestUri!.AbsolutePath);
        Assert.Equal("?view=passed", h.Seen[0].RequestUri!.Query);
        Assert.Equal(3, list.NewFavoritesWaiting);
    }

    [Fact]
    public async Task A_404_for_a_home_is_null_not_an_error()
    {
        var h = new Handler(_ => Json(new ApiErrorDto("That home does not exist."), HttpStatusCode.NotFound));
        Assert.Null(await Client(h).HomeAsync(5));
    }

    [Fact]
    public async Task The_apis_own_message_is_carried_into_the_exception()
    {
        var h = new Handler(_ => Json(new ApiErrorDto("Pick at least one reason."), HttpStatusCode.BadRequest));
        var ex = await Assert.ThrowsAsync<ApiException>(() => Client(h).ChangeStageAsync(1, new StageChangeDto("passed", [], null)));
        Assert.Equal((400, "Pick at least one reason."), (ex.Status, ex.Message));
    }

    [Fact]
    public async Task A_failure_with_no_message_still_gets_a_plain_one()
    {
        var h = new Handler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var ex = await Assert.ThrowsAsync<ApiException>(() => Client(h).HomesAsync("active"));
        Assert.Contains("not ready", ex.Message);
    }

    [Fact]
    public async Task Saves_send_the_json_the_api_expects()
    {
        var h = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        await Client(h).SaveAssessmentAsync(7, new AssessmentUpdateDto(2, "n", new() { [3] = "high" }, 12));
        Assert.Equal(HttpMethod.Put, h.Seen[0].Method);
        Assert.Equal("/api/homes/7/assessment", h.Seen[0].RequestUri!.AbsolutePath);
        using var doc = JsonDocument.Parse(h.Bodies[0]);
        Assert.Equal(2, doc.RootElement.GetProperty("rank").GetInt32());
        Assert.Equal("high", doc.RootElement.GetProperty("ratings").GetProperty("3").GetString());
        Assert.Equal(12, doc.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task The_headers_handler_adds_the_service_key_and_the_signed_in_member_and_nothing_secret_goes_in_the_url()
    {
        var context = new DefaultHttpContext();
        context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim(Auth.MemberIdClaim, "42")], "test"));
        var inner = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var handler = new ApiHeadersHandler(new HttpContextAccessor { HttpContext = context }, new ApiClientOptions { ServiceKey = "s3cret" }) { InnerHandler = inner };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") };

        await client.GetAsync("api/homes");

        Assert.Equal("s3cret", inner.Seen[0].Headers.GetValues("X-Homey-Key").Single());
        Assert.Equal("42", inner.Seen[0].Headers.GetValues("X-Homey-Member").Single());
        Assert.DoesNotContain("s3cret", inner.Seen[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task With_no_key_configured_no_key_header_is_sent()
    {
        var inner = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var handler = new ApiHeadersHandler(new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, new ApiClientOptions()) { InnerHandler = inner };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") };
        await client.GetAsync("api/homes");
        Assert.False(inner.Seen[0].Headers.Contains("X-Homey-Key"));
        Assert.False(inner.Seen[0].Headers.Contains("X-Homey-Member"));
    }
}
