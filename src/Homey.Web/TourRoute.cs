namespace Homey.Web;

/// <summary>
/// The order of one day's stops on the tour-day sheet. Stops the buyers have already arranged (with the arrows) keep their places; any
/// others are placed where the shortest drive says: each next stop is the one nearest the stop before it. Pure, so it is tested without
/// a browser. The distances are straight lines, which is plenty for ordering a handful of stops, but it is not driving directions.
/// </summary>
public static class TourRoute
{
    public sealed record Stop(int TourId, string Name, double? Latitude, double? Longitude, int? StopOrder)
    {
        public bool HasPlace => Latitude is not null && Longitude is not null;
    }

    public static List<Stop> Arrange(IEnumerable<Stop> stops)
    {
        var all = stops.ToList();
        var arranged = all.Where(s => s.StopOrder is not null).OrderBy(s => s.StopOrder).ThenBy(s => s.TourId).ToList();
        var rest = all.Where(s => s.StopOrder is null).ToList();

        // With nothing arranged yet, start at the northernmost stop (a fixed rule, so the same stops always give the same route).
        var result = new List<Stop>(arranged);
        var located = rest.Where(s => s.HasPlace).ToList();
        var unplaced = rest.Where(s => !s.HasPlace).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.TourId).ToList();

        var current = result.LastOrDefault(s => s.HasPlace);
        while (located.Count > 0)
        {
            var next = current is null
                ? located.OrderByDescending(s => s.Latitude).ThenBy(s => s.TourId).First()
                : located.OrderBy(s => Kilometres(current, s)).ThenBy(s => s.TourId).First();
            located.Remove(next);
            result.Add(next);
            current = next;
        }

        result.AddRange(unplaced);   // stops with no location yet go last, by name
        return result;
    }

    /// <summary>Straight-line distance between two stops in kilometres (haversine).</summary>
    public static double Kilometres(Stop a, Stop b) => Kilometres(a.Latitude!.Value, a.Longitude!.Value, b.Latitude!.Value, b.Longitude!.Value);

    public static double Kilometres(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthKm = 6371.0088;
        static double Rad(double d) => d * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * earthKm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
