using System.Text.RegularExpressions;

namespace Homey.Data.Relists;

/// <summary>
/// A home's address in a form two listings of the same house agree on: "5361 Candlespice Way" (a spreadsheet) and "5361 Candlespice" (OneHome)
/// are the same key. Lower case, punctuation gone, and the street-type word at the end (Way, Drive, Dr, Court, Ct...) dropped. The unit is part of the key.
/// </summary>
public static partial class AddressKey
{
    private static readonly HashSet<string> StreetTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "way", "drive", "dr", "street", "st", "avenue", "ave", "av", "court", "ct", "lane", "ln", "road", "rd", "circle", "cir", "boulevard", "blvd",
        "place", "pl", "terrace", "ter", "trail", "trl", "cove", "cv", "parkway", "pkwy", "loop", "highway", "hwy", "square", "sq", "alley", "aly", "run", "pass", "path",
    };

    /// <summary>Null when there is not enough address (no street number or no street name) to tell one home from another.</summary>
    public static string? Of(string? streetNumber, string? streetName, string? unit = null)
    {
        var number = Clean(streetNumber);
        var words = Clean(streetName).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (number.Length == 0 || words.Count == 0) return null;
        if (words.Count > 1 && StreetTypes.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        var unitText = Clean(unit);
        return $"{number}|{string.Join(' ', words)}|{unitText}";
    }

    private static string Clean(string? text) => Punctuation().Replace((text ?? "").ToLowerInvariant(), " ").Trim() is var t ? Spaces().Replace(t, " ") : "";

    [GeneratedRegex(@"[^a-z0-9 ]")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
