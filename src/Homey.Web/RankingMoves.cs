namespace Homey.Web;

/// <summary>
/// The ranking board's moves, as plain list operations: the page posts the current order (the ids in the list, top first) and one
/// button, and this returns the new order. Pure, so every move is tested without a browser.
/// </summary>
public static class RankingMoves
{
    public const int MaxHomes = 500;

    /// <summary>
    /// The new order after pressing a button. <c>op</c> is "reorder" (the posted order is already the new one, after a drag), or
    /// "up:ID", "down:ID", "top:ID", "add:ID" (to the bottom) or "remove:ID". Returns null when the button is not understood.
    /// A move that makes no sense on a stale page (a home that is no longer in the list, or already at the edge) changes nothing.
    /// </summary>
    public static IReadOnlyList<int>? Apply(IReadOnlyList<int> posted, string? op)
    {
        var order = posted.Distinct().Take(MaxHomes).ToList();
        if (string.IsNullOrWhiteSpace(op)) return null;
        if (op == "reorder") return order;

        var parts = op.Split(':', 2);
        if (parts.Length != 2 || !int.TryParse(parts[1], out var id) || id <= 0) return null;
        var at = order.IndexOf(id);

        switch (parts[0])
        {
            case "up" when at > 0:
                (order[at - 1], order[at]) = (order[at], order[at - 1]);
                break;
            case "down" when at >= 0 && at < order.Count - 1:
                (order[at + 1], order[at]) = (order[at], order[at + 1]);
                break;
            case "top" when at >= 0 || order.Count < MaxHomes:
                if (at >= 0) order.RemoveAt(at);
                order.Insert(0, id);
                break;
            case "add" when at < 0 && order.Count < MaxHomes:
                order.Add(id);
                break;
            case "remove" when at >= 0:
                order.RemoveAt(at);
                break;
            case "up" or "down" or "top" or "add" or "remove":
                break;                                   // nothing to do, but a real button
            default:
                return null;
        }
        return order;
    }
}
