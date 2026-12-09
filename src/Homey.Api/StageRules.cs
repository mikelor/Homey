using Homey.Data;

namespace Homey.Api;

public sealed record StageTransition(Stage To, string Label, string Kind, IReadOnlyList<string> ReasonChoices)
{
    public bool NeedsReasons => ReasonChoices.Count > 0;

    /// <summary>Where this move sits in a list of buttons. See <see cref="StageRules.OrderOf"/>.</summary>
    public int Order => StageRules.OrderOf(To);
}

/// <summary>
/// The R1 subset of docs/listing-lifecycle.md, plus the Needs review stage (a New candidate must go through it before a tour or a pass). Every change is made by a person, needs the right reasons, and is recorded.
/// Not yet offered: Want to offer, Offered, Under contract, Closed (they need the negotiation plan and offer log, R2), and a
/// discard from Toured: candidate when two buyers share the search (it needs the partner's confirmation, R2).
/// </summary>
public static class StageRules
{
    public static readonly IReadOnlyList<string> PassChoices =
        [PassReasons.Price, PassReasons.Location, PassReasons.Condition, PassReasons.Layout, PassReasons.HoaFees, PassReasons.OutsideLot, PassReasons.Neighborhood, PassReasons.Other];

    public static readonly IReadOnlyList<string> ReconsiderChoices =
        ["price_dropped", "new_information", "criteria_changed", "passed_by_mistake", "partner_or_agent_suggestion", "other"];

    /// <summary>Passing a home that is waiting (in the inbox or in review) may also say it is no longer available.</summary>
    private static readonly IReadOnlyList<string> PassChoicesFromReview = [.. PassChoices, PassReasons.NoLongerAvailable];

    /// <summary>
    /// The moves a home in this stage can make, in the order every screen shows them: by the state each button leads to, earliest first,
    /// with the ways out (Pass, Toured: not for us, Went pending or sold) after the others. On a tie the positive step comes first.
    /// A Review card reads: Back to inbox, Want to tour, Pass, Went pending or sold.
    /// </summary>
    public static IReadOnlyList<StageTransition> From(Stage stage) =>
        Unordered(stage).OrderBy(t => t.Order).ThenBy(t => t.Kind == "pass" ? 1 : 0).ThenBy(t => t.Label, StringComparer.Ordinal).ToList();

    /// <summary>
    /// A move's place in the list: the stage it leads to, from earliest (New candidate) to latest (Closed). The ways out come after all
    /// of those, in the order Passed, Toured: discarded, Lost, so Pass is always last of the choices and Lost last of all.
    /// </summary>
    public static int OrderOf(Stage to) => to switch
    {
        Stage.NewCandidate => 0,
        Stage.NeedsReview => 1,
        Stage.WantToTour => 2,
        Stage.TouredCandidate => 3,
        Stage.WantToOffer => 4,
        Stage.Offered => 5,
        Stage.UnderContract => 6,
        Stage.Closed => 7,
        Stage.Passed => 100,
        Stage.TouredDiscarded => 101,
        Stage.Lost => 102,
        _ => 50,
    };

    private static IReadOnlyList<StageTransition> Unordered(Stage stage) => stage switch
    {
        // The inbox. A home can go to review, or be passed straight away (a clear no needs no review). A tour still waits for review.
        Stage.NewCandidate =>
        [
            new(Stage.NeedsReview, "Send to review", "normal", []),
            new(Stage.Passed, "Pass", "pass", PassChoicesFromReview),
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        // Deciding happens here. Going back to the inbox needs no reason.
        Stage.NeedsReview =>
        [
            new(Stage.WantToTour, "Want to tour", "normal", []),
            new(Stage.Passed, "Pass", "pass", PassChoicesFromReview),
            new(Stage.NewCandidate, "Back to inbox", "normal", []),
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        Stage.WantToTour =>
        [
            new(Stage.TouredCandidate, "Toured: still in the running", "normal", []),
            new(Stage.TouredDiscarded, "Toured: not for us", "pass", PassChoices),
            new(Stage.Passed, "Pass", "pass", PassChoices),
            new(Stage.NeedsReview, "Back to review", "normal", []),   // changed our mind about touring, but not a no; needs no reason
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        Stage.TouredCandidate =>
        [
            new(Stage.TouredDiscarded, "Discard", "pass", PassChoices),
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        Stage.Passed => [new(Stage.NewCandidate, "Reconsider: back to the inbox", "reconsider", ReconsiderChoices)],
        Stage.TouredDiscarded => [new(Stage.TouredCandidate, "Reconsider: back in the running", "reconsider", ReconsiderChoices)],
        Stage.Lost => [new(Stage.TouredCandidate, "Back on the market and we want it", "normal", [])],
        _ => [],
    };

    /// <summary>Null when the change is allowed; otherwise a plain message saying why not.</summary>
    public static string? Validate(Stage from, Stage to, IReadOnlyList<string> reasons, int buyerCount)
    {
        var transition = From(from).FirstOrDefault(t => t.To == to);
        if (transition is null) return $"A home that is {Label(from)} cannot be moved to {Label(to)} here.";

        if (from == Stage.TouredCandidate && to == Stage.TouredDiscarded && buyerCount > 1)
            return "Discarding a home you have toured needs your partner to confirm. That arrives with partner sign-in.";

        if (transition.NeedsReasons)
        {
            if (reasons.Count == 0) return transition.Kind == "reconsider" ? "Pick at least one reason for reconsidering." : "Pick at least one reason.";
            var bad = reasons.FirstOrDefault(r => !transition.ReasonChoices.Contains(r));
            if (bad is not null) return $"'{bad}' is not an allowed reason for this change.";
        }
        else if (reasons.Count > 0)
        {
            return "This change takes no reasons.";
        }
        return null;
    }

    public static string Label(Stage s) => s switch
    {
        Stage.NewCandidate => "a new candidate",
        Stage.NeedsReview => "waiting for review",
        Stage.WantToTour => "want to tour",
        Stage.Passed => "passed",
        Stage.TouredCandidate => "toured and in the running",
        Stage.TouredDiscarded => "toured and discarded",
        Stage.WantToOffer => "want to offer",
        Stage.Offered => "offered",
        Stage.UnderContract => "under contract",
        Stage.Closed => "closed",
        Stage.Lost => "lost",
        _ => s.ToString(),
    };
}
