using Homey.Data;

namespace Homey.Api;

public sealed record StageTransition(Stage To, string Label, string Kind, IReadOnlyList<string> ReasonChoices)
{
    public bool NeedsReasons => ReasonChoices.Count > 0;
}

/// <summary>
/// The R1 subset of docs/listing-lifecycle.md. Every change is made by a person, needs the right reasons, and is recorded.
/// Not yet offered: Want to offer, Offered, Under contract, Closed (they need the negotiation plan and offer log, R2), and a
/// discard from Toured: candidate when two buyers share the search (it needs the partner's confirmation, R2).
/// </summary>
public static class StageRules
{
    public static readonly IReadOnlyList<string> PassChoices =
        [PassReasons.Price, PassReasons.Location, PassReasons.Condition, PassReasons.Layout, PassReasons.HoaFees, PassReasons.OutsideLot, PassReasons.Neighborhood, PassReasons.Other];

    public static readonly IReadOnlyList<string> ReconsiderChoices =
        ["price_dropped", "new_information", "criteria_changed", "passed_by_mistake", "partner_or_agent_suggestion", "other"];

    private static readonly IReadOnlyList<string> PassChoicesFromNew = [.. PassChoices, PassReasons.NoLongerAvailable];

    public static IReadOnlyList<StageTransition> From(Stage stage) => stage switch
    {
        Stage.NewCandidate =>
        [
            new(Stage.WantToTour, "Want to tour", "normal", []),
            new(Stage.Passed, "Pass", "pass", PassChoicesFromNew),
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        Stage.WantToTour =>
        [
            new(Stage.TouredCandidate, "Toured: still in the running", "normal", []),
            new(Stage.TouredDiscarded, "Toured: not for us", "pass", PassChoices),
            new(Stage.Passed, "Pass", "pass", PassChoices),
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        Stage.TouredCandidate =>
        [
            new(Stage.TouredDiscarded, "Discard", "pass", PassChoices),
            new(Stage.Lost, "Went pending or sold", "normal", []),
        ],
        Stage.Passed => [new(Stage.WantToTour, "Reconsider: want to tour", "reconsider", ReconsiderChoices)],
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
