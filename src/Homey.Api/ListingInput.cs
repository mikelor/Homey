using System.Text.RegularExpressions;
using Homey.Contracts;

namespace Homey.Api;

/// <summary>What the "add a home" box was given, reduced to something OneHome can look up: an MLS number or a street address.</summary>
public sealed record ListingInput(string? MlsNumber, string? StreetNumber, string? StreetName, string? SourceSite = null, string? SourceUrl = null)
{
    public bool IsMls => MlsNumber is not null;

    /// <summary>The text to search OneHome with.</summary>
    public string SearchText => IsMls ? MlsNumber! : $"{StreetNumber} {StreetName}".Trim();
}

/// <summary>
/// Reads a pasted listing link, address or MLS number. It only ever reads the text: a pasted link is never opened, so nobody can
/// make the server fetch an address of their choosing, and what comes out is only digits and street words.
/// </summary>
public static partial class ListingInputParser
{
    public const string Help = "Paste a Zillow, Redfin or Realtor.com link, a street address (like 3320 Atterberry Ln), or an MLS number.";

    private static readonly HashSet<string> StreetSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "st", "street", "ave", "avenue", "av", "dr", "drive", "ln", "lane", "ct", "court", "way", "blvd", "boulevard", "rd", "road", "pl", "place",
        "cir", "circle", "ter", "terrace", "pkwy", "parkway", "trl", "trail", "hwy", "highway", "loop", "cv", "cove", "pt", "point", "sq", "square", "aly", "alley",
    };

    public static bool TryParse(string? raw, out ListingInput? input, out string error)
    {
        input = null;
        error = Help;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Length > 500) { error = "That is too long. " + Help; return false; }

        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
            // The host is checked strictly first (one of the three sites, not a look-alike such as evilzillow.com), and only then is an
            // address read out of the link. The tidied link is kept so it can be shown on the home; it is only text, never opened here.
            const string unknownSite = "I can read Zillow, Redfin and Realtor.com links. For anything else, paste the address or the MLS number.";
            if (ListingSites.Recognise(text) is not { } kept) { error = unknownSite; return false; }
            var address = AddressFromLink(uri, kept.Site);
            if (address is null) { error = unknownSite; return false; }
            if (TryAddress(address, out input, out error)) { input = input! with { SourceSite = kept.Site, SourceUrl = kept.Url }; return true; }
            return false;
        }

        if (MlsOnly().IsMatch(text)) { input = new ListingInput(text, null, null); return true; }
        return TryAddress(text, out input, out error);
    }

    /// <summary>The address hidden in a listing site's link, from the part of the web address that spells it out.</summary>
    private static string? AddressFromLink(Uri uri, string site)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();

        if (site == "Zillow")
        {
            var i = Array.FindIndex(segments, s => s.Equals("homedetails", StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < segments.Length ? segments[i + 1].Replace('-', ' ') : null;           // /homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/123_zpid/
        }
        if (site == "Redfin")
        {
            var i = Array.FindIndex(segments, s => s.Equals("home", StringComparison.OrdinalIgnoreCase));
            return i >= 1 ? segments[i - 1].Replace('-', ' ') : null;                                        // /NV/Las-Vegas/3320-Atterberry-Ln-89141/home/123
        }
        if (site == "Realtor.com")
        {
            var detail = segments.FirstOrDefault(s => s.Contains('_'));
            return detail?.Split('_')[0].Replace('-', ' ');                                                  // /realestateandhomes-detail/3320-Atterberry-Ln_Las-Vegas_NV_89141_M123
        }
        return null;
    }

    private static bool TryAddress(string text, out ListingInput? input, out string error)
    {
        input = null;
        error = Help;
        var firstPart = text.Split(',')[0].Trim();                                  // "3320 Atterberry Ln, Las Vegas, NV" -> the street part
        var match = StreetStart().Match(firstPart);
        if (!match.Success) return false;

        var number = match.Groups[1].Value;
        var words = match.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('.', ';')).Where(w => w.Length > 0).ToList();
        if (words.Count == 0) return false;

        // With no commas ("3320 Atterberry Ln Las Vegas NV 89141") stop at the street type word; the rest is the city, state and zip.
        // The first word is never the street type ("Court Street"), so the search starts at the second word.
        var end = text.Contains(',') ? words.Count : (words.Count > 1 ? words.FindIndex(1, w => StreetSuffixes.Contains(w)) : -1) + 1;
        if (end <= 0) end = words.Count;
        var name = string.Join(' ', words.Take(end));
        if (!StreetNameChars().IsMatch(name)) return false;

        input = new ListingInput(null, number, name);
        return true;
    }

    /// <summary>A comparable form of a street name: lower-case, punctuation gone, and without the street type, so Ln and Lane agree.</summary>
    public static string StreetKey(string? street)
    {
        var words = (street ?? "").ToLowerInvariant().Replace(".", "").Replace(",", "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && StreetSuffixes.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    [GeneratedRegex(@"^\d{6,8}$")] private static partial Regex MlsOnly();
    [GeneratedRegex(@"^(\d{1,6})\s+(.+)$")] private static partial Regex StreetStart();
    [GeneratedRegex(@"^[A-Za-z0-9 '#.\-]{2,80}$")] private static partial Regex StreetNameChars();
}
