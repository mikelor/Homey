using System.Text.RegularExpressions;

namespace Homey.Import;

public sealed record ParsedAddress(string? StreetNumber, string? StreetName, string? Unit, string? City, string? State, string? PostalCode);

public static partial class AddressParser
{
    [GeneratedRegex(@"^(?<num>\d+[A-Za-z]?)\s+(?<rest>.+)$")]
    private static partial Regex StreetRegex();

    [GeneratedRegex(@"\s+(?:unit|apt|ste|suite|#)\.?\s*(?<unit>[\w-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex UnitRegex();

    [GeneratedRegex(@"^(?<state>[A-Za-z]{2})\s+(?<zip>\d{5})(?:-\d{4})?$")]
    private static partial Regex StateZipRegex();

    /// <summary>Best-effort split of "123 Main St Unit 4, Las Vegas, NV 89101". Unknown parts stay null.</summary>
    public static ParsedAddress Parse(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return new ParsedAddress(null, null, null, null, null, null);
        var parts = address.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

        string? state = null, zip = null;
        if (parts.Count > 1 && StateZipRegex().Match(parts[^1]) is { Success: true } sz)
        {
            state = sz.Groups["state"].Value.ToUpperInvariant();
            zip = sz.Groups["zip"].Value;
            parts.RemoveAt(parts.Count - 1);
        }

        string? number = null, street = parts[0], unit = null;
        if (StreetRegex().Match(parts[0]) is { Success: true } sm)
        {
            number = sm.Groups["num"].Value;
            street = sm.Groups["rest"].Value;
        }
        if (UnitRegex().Match(street) is { Success: true } um)
        {
            unit = um.Groups["unit"].Value;
            street = street[..um.Index];
        }
        var city = parts.Count > 1 ? parts[1] : null;
        return new ParsedAddress(number, street, unit, city, state, zip);
    }
}
