using System.Globalization;

namespace Homey.Web;

/// <summary>
/// "Open in maps" links for a home. Built from the home's coordinates when it has them, otherwise from its address. They carry only a
/// place that is already public (a listing's location), never a name, a stage or anything else about the buyers.
/// </summary>
public static class MapLinks
{
    public sealed record Link(string Label, string Url);

    public static IReadOnlyList<Link> For(double? latitude, double? longitude, string? address)
    {
        if (latitude is { } la && longitude is { } lo && double.IsFinite(la) && double.IsFinite(lo))
        {
            var lat = la.ToString("0.######", CultureInfo.InvariantCulture);
            var lon = lo.ToString("0.######", CultureInfo.InvariantCulture);
            return
            [
                new("Google Maps", $"https://www.google.com/maps/search/?api=1&query={lat}%2C{lon}"),
                new("Apple Maps", $"https://maps.apple.com/?ll={lat}%2C{lon}&q=Home"),
                new("OpenStreetMap", $"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=17/{lat}/{lon}"),
            ];
        }
        if (string.IsNullOrWhiteSpace(address)) return [];
        var q = Uri.EscapeDataString(address.Trim());
        return
        [
            new("Google Maps", $"https://www.google.com/maps/search/?api=1&query={q}"),
            new("Apple Maps", $"https://maps.apple.com/?q={q}"),
            new("OpenStreetMap", $"https://www.openstreetmap.org/search?query={q}"),
        ];
    }
}
