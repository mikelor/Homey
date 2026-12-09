namespace Homey.Web;

/// <summary>
/// The small map on a home's card: one map tile (from Homey's own tile proxy) with a pin on the home. Worked out here, as plain numbers,
/// so the page only has to draw an SVG picture (a style attribute would be blocked by the page's security policy, an SVG attribute is not).
/// One tile per home keeps the page light: homes near each other share a tile, and a tile is fetched and cached only once.
/// </summary>
public sealed record MapThumb(int Zoom, int TileX, int TileY, double ViewLeft, double ViewTop, double PinX, double PinY)
{
    /// <summary>Zoom 12: the 224-pixel window is about 2 miles across (a little less than 1.7 miles tall) at Las Vegas's latitude.</summary>
    public const int ZoomLevel = 12;
    public const int TileSize = 256;
    /// <summary>The window shown, in tile pixels (4:3). Big enough to stay sharp when a wide screen shows it large.</summary>
    public const int ViewWidth = 224;
    public const int ViewHeight = 168;

    /// <summary>The thumbnail for a place, or null when there is no usable position (the map cannot show the poles).</summary>
    public static MapThumb? For(double? latitude, double? longitude)
    {
        if (latitude is not { } lat || longitude is not { } lon) return null;
        if (!double.IsFinite(lat) || !double.IsFinite(lon) || Math.Abs(lat) > 85.0511 || Math.Abs(lon) > 180) return null;

        var n = 1 << ZoomLevel;
        var x = (lon + 180.0) / 360.0 * n;
        var y = (1.0 - Math.Asinh(Math.Tan(lat * Math.PI / 180.0)) / Math.PI) / 2.0 * n;
        var tileX = Math.Clamp((int)Math.Floor(x), 0, n - 1);
        var tileY = Math.Clamp((int)Math.Floor(y), 0, n - 1);
        var offsetX = (x - tileX) * TileSize;
        var offsetY = (y - tileY) * TileSize;

        // Centre the window on the home, but keep it inside this one tile, so the pin moves off-centre near a tile's edge instead of
        // the picture running out of map.
        var left = Math.Clamp(offsetX - ViewWidth / 2.0, 0, TileSize - ViewWidth);
        var top = Math.Clamp(offsetY - ViewHeight / 2.0, 0, TileSize - ViewHeight);
        return new MapThumb(ZoomLevel, tileX, tileY, left, top, offsetX - left, offsetY - top);
    }

    public string TileUrl => $"/tiles/{Zoom}/{TileX}/{TileY}.png";
}
