namespace Homey.Contracts;

/// <summary>
/// The listing sites whose links Homey keeps and shows (Zillow, Redfin, Realtor.com). A link is only ever kept as plain text and only
/// ever opened by the buyer clicking it; Homey itself never fetches it. Strict about the host: "evilzillow.com" is not Zillow.
/// </summary>
public static class ListingSites
{
    private static readonly (string Name, string Domain)[] Sites = [("Zillow", "zillow.com"), ("Redfin", "redfin.com"), ("Realtor.com", "realtor.com")];

    public const int MaxLength = 500;

    /// <summary>The site and a tidy copy of the link (https, no query, no fragment, no user info or port), or null if it is not one of the three.</summary>
    public static (string Site, string Url)? Recognise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2000) return null;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;

        var host = uri.IdnHost.ToLowerInvariant();
        foreach (var (name, domain) in Sites)
        {
            if (host != domain && !host.EndsWith("." + domain, StringComparison.Ordinal)) continue;
            var clean = $"https://{host}{uri.AbsolutePath}";
            return clean.Length <= MaxLength ? (name, clean) : null;
        }
        return null;
    }

    /// <summary>True when a stored link is still one we would keep, checked again before it is shown as a link.</summary>
    public static bool IsAllowed(string? url) => Recognise(url) is { } r && r.Url == url;
}
