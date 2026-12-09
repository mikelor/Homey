using System.Net;
using Homey.Contracts;
using Homey.Web;
using Homey.Web.Api;

namespace Homey.Web.Tests;

public class TourFormatTests
{
    private static readonly TimeZoneInfo La = TourFormat.ZoneFrom("America/Los_Angeles");

    [Fact]
    public void A_date_typed_in_the_buyers_zone_is_kept_at_local_noon_in_utc_winter_and_summer()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero), TourFormat.ParseLocal("2026-12-12", La)!.Value.ToUniversalTime());   // PST, UTC-8
        Assert.Equal(new DateTimeOffset(2027, 7, 10, 19, 0, 0, TimeSpan.Zero), TourFormat.ParseLocal("2027-07-10", La)!.Value.ToUniversalTime());    // PDT, UTC-7
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 19, 0, 0, TimeSpan.Zero), TourFormat.ParseLocal("2027-03-14", La)!.Value.ToUniversalTime());    // the clock-change day is fine too
    }

    [Fact]
    public void An_old_date_and_time_value_is_still_read_but_only_its_day_is_kept()
    {
        Assert.Equal(TourFormat.ParseLocal("2026-12-12", La), TourFormat.ParseLocal("2026-12-12T10:30", La));
        Assert.Equal(TourFormat.ParseLocal("2026-12-12", La), TourFormat.ParseLocal("2026-12-12T23:59", La));
    }

    [Fact]
    public void The_box_value_and_the_shown_date_round_trip_through_utc_with_no_time()
    {
        var stored = TourFormat.ParseLocal("2026-12-12", La)!.Value.ToUniversalTime();
        Assert.Equal("2026-12-12", TourFormat.InputValue(stored, La));
        Assert.Equal("Sat, Dec 12", TourFormat.When(stored, La));
        Assert.Equal("", TourFormat.InputValue(null, La));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tomorrow")]
    [InlineData("2026-13-45")]
    public void Blank_and_unreadable_dates_are_refused(string? text) => Assert.Null(TourFormat.ParseLocal(text, La));

    [Fact]
    public void An_unknown_zone_falls_back_to_utc_instead_of_failing_to_start()
    {
        Assert.Equal(TimeZoneInfo.Utc, TourFormat.ZoneFrom("Mars/Olympus_Mons"));
        Assert.Equal(TimeZoneInfo.Utc, TourFormat.ZoneFrom(null));
    }

    [Theory]
    [InlineData("requested", "Waiting for a date")]
    [InlineData("confirmed", "Date set")]
    [InlineData("done", "Toured")]
    [InlineData("cancelled", "Cancelled")]
    public void Statuses_are_in_plain_words(string status, string words) => Assert.Equal(words, TourFormat.Status(status));
}

public class TourPageTests
{
    private static readonly DateTimeOffset Saturday = new(2026, 12, 12, 18, 30, 0, TimeSpan.Zero);   // 10:30 AM in Las Vegas

    private static TourDto Tour(int id = 5, int home = 9, string status = "requested", string name = "Clean Pink Spa", DateTimeOffset? at = null,
        string? agentNote = null, string? times = null, string? note = null, string? outcome = null, string? declined = null, string stage = "want_to_tour") =>
        new(id, home, name, "9537 Wooden Pier Way, Las Vegas", status, times, note, at, agentNote, declined, outcome,
            new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), status == "done" ? Saturday : null, stage);

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api)> SignedInAsync(FakeApi api)
    {
        var factory = new WebFactory(api);
        var client = Site.Client(factory);
        await Site.SignInAsync(client);
        return (factory, client, api);
    }

    private static string Where(HttpResponseMessage r) => r.Headers.Location!.OriginalString;

    // ---------- the tours page ----------

    [Fact]
    public async Task With_no_tours_the_page_says_how_one_starts()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi());
        using var _f = factory;
        var html = await (await client.GetAsync("/tours")).Content.ReadAsStringAsync();
        Assert.Contains("No tours yet", html);
        Assert.Contains("Want to tour", html);
    }

    [Fact]
    public async Task Upcoming_tours_show_the_local_time_the_home_and_the_showing_note()
    {
        var api = new FakeApi { Tours = new([Tour(status: "confirmed", at: Saturday, agentNote: "Lockbox 1234, call first")], [], []) };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await (await client.GetAsync("/tours")).Content.ReadAsStringAsync();

        Assert.Contains("Coming up", html);
        Assert.Contains("Sat, Dec 12", html);          // stored as 18:30 UTC, shown as Las Vegas time
        Assert.Contains("href=\"/home/9\"", html);
        Assert.Contains("Lockbox 1234, call first", html);
        Assert.Contains("action=\"/actions/tours/5/date\"", html);
        Assert.Contains("action=\"/actions/tours/5/cancel\"", html);
        Assert.Contains("name=\"when\"", html);
        Assert.Contains("value=\"2026-12-12\"", html);       // the date box starts at the current date
    }

    [Fact]
    public async Task Tours_waiting_for_a_date_show_the_wishes_and_a_decline_reason()
    {
        var api = new FakeApi { Tours = new([], [Tour(times: "weekday evenings"), Tour(id: 6, home: 10, status: "declined", name: "Lrg Dark Patio", declined: "Out of town that week")], []) };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await (await client.GetAsync("/tours")).Content.ReadAsStringAsync();

        Assert.Contains("Waiting for a date", html);
        Assert.Contains("You prefer: weekday evenings", html);
        Assert.Contains("Agent could not", html);
        Assert.Contains("Agent: Out of town that week", html);
        Assert.Contains("Enter the date the agent gave", html);
    }

    [Fact]
    public async Task Finished_tours_say_how_they_ended()
    {
        var api = new FakeApi { Tours = new([], [], [Tour(status: "done", outcome: "candidate"), Tour(id: 6, home: 10, status: "cancelled", name: "Lrg Dark Patio")]) };
        var (factory, client, _) = await SignedInAsync(api);
        using var _f = factory;

        var html = await (await client.GetAsync("/tours")).Content.ReadAsStringAsync();

        Assert.Contains("Recently finished", html);
        Assert.Contains("still in the running", html);
        Assert.Contains("cancelled", html);
    }

    [Fact]
    public async Task The_navigation_has_a_tours_link()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") });
        using var _f = factory;
        Assert.Contains("href=\"/tours\"", await (await client.GetAsync("/")).Content.ReadAsStringAsync());
    }

    // ---------- a home's tour section ----------

    [Fact]
    public async Task A_home_that_is_not_wanted_for_a_tour_has_no_tour_section()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(stage: "new_candidate") });
        using var _f = factory;
        var html = await (await client.GetAsync("/home/1")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("id=\"tour\"", html);
    }

    [Fact]
    public async Task A_wanted_home_with_no_tour_offers_to_ask_for_one()
    {
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(stage: "want_to_tour") });
        using var _f = factory;
        var html = await (await client.GetAsync("/home/1")).Content.ReadAsStringAsync();
        Assert.Contains("id=\"tour\"", html);
        Assert.Contains("action=\"/actions/homes/1/tour\"", html);
        Assert.Contains("Ask for a tour", html);
    }

    [Fact]
    public async Task An_open_tour_shows_what_the_agent_sees_and_every_way_to_move_it_on()
    {
        var tour = Tour(id: 5, home: 1, status: "confirmed", at: Saturday, agentNote: "Lockbox 1234", times: "Saturday", note: "ask about the roof");
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(stage: "want_to_tour") with { Tour = tour } });
        using var _f = factory;

        var html = await (await client.GetAsync("/home/1")).Content.ReadAsStringAsync();

        Assert.Contains("Date set", html);
        Assert.Contains("Sat, Dec 12", html);
        Assert.Contains("Showing note: Lockbox 1234", html);
        Assert.Contains("Preferred times: Saturday", html);
        Assert.Contains("Note to the agent: ask about the roof", html);
        Assert.Contains("action=\"/actions/homes/1/tour\"", html);          // change the times or note
        Assert.Contains("action=\"/actions/tours/5/date\"", html);
        Assert.Contains("action=\"/actions/tours/5/cancel\"", html);
        Assert.Contains("action=\"/actions/tours/5/complete\"", html);
        Assert.Contains("name=\"outcome\" value=\"candidate\"", html);
        Assert.Contains("name=\"outcome\" value=\"discarded\"", html);
        Assert.Contains("name=\"outcome\" value=\"undecided\"", html);
        Assert.Contains("name=\"rating_10\"", html);                          // ratings can be filled in on the spot
        Assert.Contains("name=\"reason\" value=\"hoa_fees\"", html);          // the discard reasons come from the stage rules
        Assert.Contains("name=\"from\" value=\"home\"", html);
    }

    [Fact]
    public async Task A_tour_whose_time_has_come_has_the_record_form_open_and_a_future_one_does_not()
    {
        var past = Tour(id: 5, home: 1, status: "confirmed", at: DateTimeOffset.UtcNow.AddHours(-3));
        var future = Tour(id: 5, home: 1, status: "confirmed", at: DateTimeOffset.UtcNow.AddDays(3));

        var (f1, c1, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(stage: "want_to_tour") with { Tour = past } });
        using var _1 = f1;
        var (f2, c2, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(stage: "want_to_tour") with { Tour = future } });
        using var _2 = f2;

        var pastHtml = await (await c1.GetAsync("/home/1")).Content.ReadAsStringAsync();
        var futureHtml = await (await c2.GetAsync("/home/1")).Content.ReadAsStringAsync();

        Assert.Matches(@"<details class=""decision"" open[^>]*>\s*<summary>Record how it went", pastHtml);
        Assert.DoesNotMatch(@"<details class=""decision"" open[^>]*>\s*<summary>Record how it went", futureHtml);
    }

    [Fact]
    public async Task A_finished_tour_is_a_line_of_history_and_a_wanted_home_can_ask_again()
    {
        var done = Tour(id: 5, home: 1, status: "done", outcome: "undecided");
        var (factory, client, _) = await SignedInAsync(new FakeApi { Detail = Site.Detail(stage: "want_to_tour") with { Tour = done } });
        using var _f = factory;

        var html = await (await client.GetAsync("/home/1")).Content.ReadAsStringAsync();

        Assert.Contains("Last tour: toured", html);
        Assert.Contains("undecided", html);
        Assert.Contains("Ask for a tour", html);
        Assert.DoesNotContain("action=\"/actions/tours/5/complete\"", html);
    }

    // ---------- the forms ----------

    [Fact]
    public async Task Asking_for_a_tour_sends_the_times_and_the_note()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/homes/9/tour", ("times", "weekday evenings"), ("note", "ask about the roof"));

        var dto = (TourRequestDto)api.Calls.Single(c => c.Op == "tour-request").Arg!;
        Assert.Equal(("weekday evenings", "ask about the roof"), (dto.PreferredTimes, dto.NoteToAgent));
        Assert.StartsWith("/home/9?msg=", Where(r));
    }

    [Fact]
    public async Task The_date_typed_in_las_vegas_time_reaches_the_api_in_utc_and_returns_to_the_page_it_came_from()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var fromHome = await Site.PostFormAsync(client, "/", "/actions/tours/5/date", ("when", "2026-12-12"), ("agentnote", "call first"), ("home", "9"), ("from", "home"));
        var fromList = await Site.PostFormAsync(client, "/", "/actions/tours/5/date", ("when", "2026-12-12"), ("home", "9"), ("from", "tours"));

        var dto = (TourDateDto)api.Calls.First(c => c.Op == "tour-date").Arg!;
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero), dto.ScheduledAt.ToUniversalTime());
        Assert.Equal("call first", dto.AgentNote);
        Assert.StartsWith("/home/9?msg=", Where(fromHome));
        Assert.StartsWith("/tours?msg=", Where(fromList));
    }

    [Theory]
    [InlineData("")]
    [InlineData("soon")]
    public async Task A_missing_or_unreadable_date_goes_back_with_a_message_and_calls_nothing(string when)
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/tours/5/date", ("when", when), ("home", "9"), ("from", "home"));

        Assert.Contains("err=Pick%20a%20date", Where(r));
        Assert.DoesNotContain(api.Calls, c => c.Op == "tour-date");
    }

    [Theory]
    [InlineData("https://evil.example/", "from", "https://evil.example/")]
    [InlineData("abc", "home", "-1")]
    [InlineData("9", "elsewhere", "9")]
    [InlineData("../../x", "home", "x")]
    public async Task Where_a_tour_form_returns_to_can_only_be_the_tours_page_or_a_home_by_number(string home, string from, string _)
    {
        var (factory, client, _api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/tours/5/cancel", ("home", home), ("from", from));

        Assert.StartsWith("/tours?", Where(r));
    }

    [Fact]
    public async Task Cancelling_goes_to_the_api_with_the_tour_id()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/tours/5/cancel", ("home", "9"), ("from", "home"));

        Assert.Equal(5, api.Calls.Single(c => c.Op == "tour-cancel").Id);
        Assert.StartsWith("/home/9?msg=", Where(r));
    }

    [Fact]
    public async Task Recording_a_tour_sends_the_outcome_reasons_note_and_only_the_ratings_on_the_form()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await Site.PostFormAsync(client, "/", "/actions/tours/5/complete",
            ("outcome", "discarded"), ("reason", "condition"), ("reason", "layout"), ("note", "smelled of smoke"),
            ("rating_10", "low"), ("rating_11", ""), ("home", "9"), ("from", "home"));

        var dto = (TourCompleteDto)api.Calls.Single(c => c.Op == "tour-complete").Arg!;
        Assert.Equal("discarded", dto.Outcome);
        Assert.Equal(["condition", "layout"], dto.Reasons);
        Assert.Equal("smelled of smoke", dto.Note);
        Assert.Equal("low", dto.Ratings![10]);
        Assert.StartsWith("/home/9?msg=", Where(r));
    }

    [Fact]
    public async Task An_api_refusal_comes_back_as_the_message_on_the_home_page()
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;
        var token = await Site.TokenFromAsync(client, "/");
        api.Fail = new ApiException(400, "Pick at least one reason.");

        var r = await Site.PostWithTokenAsync(client, token, "/actions/tours/5/complete", ("outcome", "discarded"), ("home", "9"), ("from", "home"));

        Assert.StartsWith("/home/9?err=Pick%20at%20least%20one%20reason.", Where(r));
    }

    [Theory]
    [InlineData("/actions/homes/9/tour")]
    [InlineData("/actions/tours/5/date")]
    [InlineData("/actions/tours/5/cancel")]
    [InlineData("/actions/tours/5/complete")]
    public async Task A_tour_post_without_the_antiforgery_token_is_refused_and_does_nothing(string path)
    {
        var (factory, client, api) = await SignedInAsync(new FakeApi());
        using var _f = factory;

        var r = await client.PostAsync(path, new FormUrlEncodedContent([new("when", "2026-12-12"), new("outcome", "candidate")]));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.DoesNotContain(api.Calls, c => c.Op.StartsWith("tour"));
    }
}
