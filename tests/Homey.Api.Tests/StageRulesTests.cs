using Homey.Api;
using Homey.Data;

namespace Homey.Api.Tests;

public class StageRulesTests
{
    private static readonly string[] None = [];

    [Fact]
    public void A_new_candidate_can_be_sent_to_review_passed_or_marked_lost()
    {
        var to = StageRules.From(Stage.NewCandidate).Select(t => t.To).ToArray();
        Assert.Equal([Stage.NeedsReview, Stage.Passed, Stage.Lost], to);
    }

    [Fact]
    public void A_new_candidate_can_never_be_toured_directly()
    {
        Assert.Contains("cannot be moved", StageRules.Validate(Stage.NewCandidate, Stage.WantToTour, None, 1));
    }

    [Fact]
    public void Passing_a_new_candidate_needs_a_reason_and_may_say_it_is_no_longer_available()
    {
        Assert.NotNull(StageRules.Validate(Stage.NewCandidate, Stage.Passed, None, 1));
        Assert.Null(StageRules.Validate(Stage.NewCandidate, Stage.Passed, ["price"], 1));
        Assert.Null(StageRules.Validate(Stage.NewCandidate, Stage.Passed, [PassReasons.NoLongerAvailable], 1));
        Assert.NotNull(StageRules.Validate(Stage.NewCandidate, Stage.Passed, ["not_a_reason"], 1));
    }

    [Fact]
    public void A_home_in_review_can_be_toured_passed_sent_back_to_the_inbox_or_marked_lost()
    {
        var to = StageRules.From(Stage.NeedsReview).Select(t => t.To).ToArray();
        Assert.Equal([Stage.NewCandidate, Stage.WantToTour, Stage.Passed, Stage.Lost], to);
    }

    [Fact]
    public void A_home_to_tour_can_go_back_to_review_with_no_reason()
    {
        Assert.Contains(Stage.NeedsReview, StageRules.From(Stage.WantToTour).Select(t => t.To));
        Assert.Null(StageRules.Validate(Stage.WantToTour, Stage.NeedsReview, None, 2));              // either buyer, even with a partner
        Assert.NotNull(StageRules.Validate(Stage.WantToTour, Stage.NeedsReview, ["price"], 1));     // it is not a pass, so no reasons
    }

    [Fact]
    public void A_toured_home_cannot_go_back_to_review_that_way()
    {
        Assert.NotNull(StageRules.Validate(Stage.TouredCandidate, Stage.NeedsReview, None, 1));
        Assert.NotNull(StageRules.Validate(Stage.TouredDiscarded, Stage.NeedsReview, None, 1));
    }

    [Fact]
    public void Sending_a_home_to_review_and_back_to_the_inbox_takes_no_reason()
    {
        Assert.Null(StageRules.Validate(Stage.NewCandidate, Stage.NeedsReview, None, 2));
        Assert.NotNull(StageRules.Validate(Stage.NewCandidate, Stage.NeedsReview, ["price"], 2));
        Assert.Null(StageRules.Validate(Stage.NeedsReview, Stage.NewCandidate, None, 2));
        Assert.NotNull(StageRules.Validate(Stage.NeedsReview, Stage.NewCandidate, ["price"], 2));
    }

    [Fact]
    public void Passing_needs_at_least_one_reason()
    {
        Assert.NotNull(StageRules.Validate(Stage.NeedsReview, Stage.Passed, None, 1));
        Assert.Null(StageRules.Validate(Stage.NeedsReview, Stage.Passed, ["price", "location"], 1));
    }

    [Fact]
    public void A_reason_outside_the_chips_is_refused()
    {
        Assert.Contains("not an allowed reason", StageRules.Validate(Stage.WantToTour, Stage.Passed, ["vibes"], 1));
    }

    [Fact]
    public void No_longer_available_is_a_pass_reason_only_for_a_home_waiting_in_review()
    {
        Assert.Null(StageRules.Validate(Stage.NeedsReview, Stage.Passed, ["no_longer_available"], 1));
        Assert.NotNull(StageRules.Validate(Stage.WantToTour, Stage.Passed, ["no_longer_available"], 1));
    }

    [Fact]
    public void The_import_only_reason_is_never_offered()
    {
        foreach (var stage in Enum.GetValues<Stage>())
            Assert.All(StageRules.From(stage), t => Assert.DoesNotContain("imported_unspecified", t.ReasonChoices));
    }

    [Fact]
    public void Reconsidering_a_pass_goes_back_to_the_inbox_and_needs_a_reconsider_reason()
    {
        Assert.Equal([Stage.NewCandidate], StageRules.From(Stage.Passed).Select(t => t.To));
        Assert.NotNull(StageRules.Validate(Stage.Passed, Stage.NewCandidate, None, 1));
        Assert.NotNull(StageRules.Validate(Stage.Passed, Stage.NewCandidate, ["price"], 1));          // a pass reason is not a reconsider reason
        Assert.Null(StageRules.Validate(Stage.Passed, Stage.NewCandidate, ["price_dropped"], 1));
    }

    [Theory]
    [InlineData(Stage.WantToTour)]
    [InlineData(Stage.NeedsReview)]
    public void A_passed_home_cannot_skip_the_inbox(Stage target)
    {
        Assert.NotNull(StageRules.Validate(Stage.Passed, target, ["price_dropped"], 1));
    }

    [Fact]
    public void Reconsidering_a_tour_discard_goes_back_to_toured_candidate()
    {
        Assert.Null(StageRules.Validate(Stage.TouredDiscarded, Stage.TouredCandidate, ["new_information"], 2)); // either buyer, even with a partner
    }

    [Fact]
    public void A_passed_home_cannot_jump_to_toured_candidate()
    {
        Assert.NotNull(StageRules.Validate(Stage.Passed, Stage.TouredCandidate, ["other"], 1));
    }

    [Fact]
    public void Discarding_a_toured_home_needs_the_partner_when_two_buyers_share_the_search()
    {
        Assert.Null(StageRules.Validate(Stage.TouredCandidate, Stage.TouredDiscarded, ["condition"], 1));
        Assert.Contains("partner", StageRules.Validate(Stage.TouredCandidate, Stage.TouredDiscarded, ["condition"], 2));
    }

    [Fact]
    public void Passing_early_needs_no_partner_even_with_two_buyers()
    {
        Assert.Null(StageRules.Validate(Stage.NeedsReview, Stage.Passed, ["price"], 2));
        Assert.Null(StageRules.Validate(Stage.WantToTour, Stage.Passed, ["price"], 2));
    }

    [Fact]
    public void Changes_that_take_no_reasons_refuse_them()
    {
        Assert.NotNull(StageRules.Validate(Stage.NeedsReview, Stage.WantToTour, ["price"], 1));
        Assert.Null(StageRules.Validate(Stage.NeedsReview, Stage.WantToTour, None, 1));
    }

    [Theory]
    [InlineData(Stage.WantToOffer)]
    [InlineData(Stage.Offered)]
    [InlineData(Stage.UnderContract)]
    [InlineData(Stage.Closed)]
    public void Offer_stages_are_not_available_yet_in_either_direction(Stage later)
    {
        Assert.NotNull(StageRules.Validate(Stage.TouredCandidate, later, None, 1));
        Assert.Empty(StageRules.From(later));
    }

    [Fact]
    public void A_lost_home_can_come_back_if_it_returns_to_the_market()
    {
        Assert.Null(StageRules.Validate(Stage.Lost, Stage.TouredCandidate, None, 1));
    }

    [Fact]
    public void A_toured_home_can_be_marked_in_the_running_or_not_for_us_straight_from_want_to_tour()
    {
        Assert.Null(StageRules.Validate(Stage.WantToTour, Stage.TouredCandidate, None, 2));
        Assert.Null(StageRules.Validate(Stage.WantToTour, Stage.TouredDiscarded, ["layout"], 2));
    }

    // ---------- the order of the buttons: earliest state first, the ways out last, the positive step first on a tie

    public static TheoryData<Stage, Stage[]> ExpectedOrders => new()
    {
        { Stage.NewCandidate, [Stage.NeedsReview, Stage.Passed, Stage.Lost] },
        { Stage.NeedsReview, [Stage.NewCandidate, Stage.WantToTour, Stage.Passed, Stage.Lost] },
        { Stage.WantToTour, [Stage.NeedsReview, Stage.TouredCandidate, Stage.Passed, Stage.TouredDiscarded, Stage.Lost] },
        { Stage.TouredCandidate, [Stage.TouredDiscarded, Stage.Lost] },
    };

    [Theory]
    [MemberData(nameof(ExpectedOrders))]
    public void Every_list_of_moves_runs_from_the_earliest_state_to_the_latest_with_the_ways_out_last(Stage from, Stage[] expected) =>
        Assert.Equal(expected, StageRules.From(from).Select(t => t.To));

    [Fact]
    public void Pass_is_always_after_the_other_choices_and_went_pending_or_sold_is_always_last()
    {
        foreach (var stage in Enum.GetValues<Stage>())
        {
            var moves = StageRules.From(stage);
            if (moves.Count == 0) continue;
            var pass = moves.ToList().FindIndex(t => t.To == Stage.Passed);
            if (pass >= 0) Assert.All(moves.Where(t => t.To is not (Stage.Passed or Stage.TouredDiscarded or Stage.Lost)), t => Assert.True(moves.ToList().IndexOf(t) < pass));
            var lost = moves.ToList().FindIndex(t => t.To == Stage.Lost);
            if (lost >= 0) Assert.Equal(moves.Count - 1, lost);
        }
    }

    [Fact]
    public void A_later_state_always_has_a_later_place_and_every_way_out_comes_after_every_state()
    {
        Stage[] progress = [Stage.NewCandidate, Stage.NeedsReview, Stage.WantToTour, Stage.TouredCandidate, Stage.WantToOffer, Stage.Offered, Stage.UnderContract, Stage.Closed];
        Assert.Equal(progress, progress.OrderBy(StageRules.OrderOf));
        Assert.All(progress, s => Assert.True(StageRules.OrderOf(s) < StageRules.OrderOf(Stage.Passed)));
        Assert.True(StageRules.OrderOf(Stage.Passed) < StageRules.OrderOf(Stage.TouredDiscarded));
        Assert.True(StageRules.OrderOf(Stage.TouredDiscarded) < StageRules.OrderOf(Stage.Lost));
    }

    [Fact]
    public void A_move_carries_its_place_so_every_screen_can_sort_the_same_way()
    {
        var review = StageRules.From(Stage.NeedsReview);
        Assert.Equal(review.Select(t => t.Order).Order(), review.Select(t => t.Order));
    }
}
