using System.Text.Json;

namespace Homey.Connectors.OneHome;

/// <summary>
/// Turns raw OneHome GraphQL responses into Homey's own types. Pure functions over JSON text, so it is
/// tested against recorded fixtures and never calls the network.
/// </summary>
public static class OneHomeParser
{
    public static FavoritesPage ParseFavoritesPage(string json)
    {
        ThrowIfSchemaDrift(json);
        using var doc = JsonDocument.Parse(json);
        var set = doc.RootElement.GetProperty("data").GetProperty("listingSentimentsSorted");
        var listings = set.GetProperty("listings").EnumerateArray().Select(ParseCard).ToList();
        var info = set.TryGetProperty("pageInfo", out var pi) && pi.ValueKind == JsonValueKind.Object ? pi : (JsonElement?)null;
        return new FavoritesPage(listings, Int(info, "totalElements") ?? listings.Count, Int(info, "totalPages") ?? 1);
    }

    public static IReadOnlyList<ListingSuggestion> ParseSuggestions(string json)
    {
        ThrowIfSchemaDrift(json);
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        if (!data.TryGetProperty("listingSuggestionsSearch", out var list) || list.ValueKind != JsonValueKind.Array)
            return [];
        return list.EnumerateArray()
            .Select(s => new ListingSuggestion(
                Id: Str(s, "id") ?? "",
                MlsNumber: Str(s, "listingId") ?? "",
                StreetNumber: Str(s, "streetNumber"),
                StreetName: Str(s, "streetName"),
                City: Str(s, "city"),
                ListPrice: Dec(s, "listPrice")))
            .Where(s => s.Id.Length > 0 && s.MlsNumber.Length > 0)
            .ToList();
    }

    public static ListingDetailInfo ParseListingDetail(string json)
    {
        ThrowIfSchemaDrift(json);
        using var doc = JsonDocument.Parse(json);
        var detail = doc.RootElement.GetProperty("data").GetProperty("listingDetail");
        var p = detail.GetProperty("property");
        var custom = detail.TryGetProperty("customProperty", out var cp) && cp.ValueKind == JsonValueKind.Object ? cp : (JsonElement?)null;

        var fees = new List<HoaFee>();
        (string Amount, string Freq, string? Name)[] slots =
        [
            ("AssociationFee", "AssociationFeeFrequency", "AssociationName"),
            ("AssociationFee2", "AssociationFee2Frequency", "AssociationName2"),
            ("AssociationFee3", "AssociationFee3Frequency", null),
        ];
        foreach (var (amountKey, freqKey, nameKey) in slots)
        {
            var amount = Dec(p, amountKey);
            if (amount is null or <= 0m) continue;
            fees.Add(new HoaFee(nameKey is null ? null : Str(p, nameKey), amount.Value, ParseFrequency(Str(p, freqKey))));
        }

        return new ListingDetailInfo(
            Id: detail.GetProperty("id").GetString() ?? "",
            MlsNumber: Str(p, "ListingId") ?? "",
            Availability: MapAvailability(Str(p, "StandardStatus")),
            ListPrice: Dec(p, "ListPrice"),
            PreviousListPrice: Dec(p, "PreviousListPrice"),
            LastChange: MapChange(Str(p, "MajorChangeType")),
            LastChangeAt: DateTimeOffset.TryParse(Str(p, "MajorChangeTimestamp"), out var at) ? at : null,
            YearBuilt: Dec(p, "YearBuilt") is { } y ? (int)Math.Round(y) : null,
            TaxAnnualAmount: Dec(p, "TaxAnnualAmount"),
            TaxYear: Dec(p, "TaxYear") is { } ty ? (int)Math.Round(ty) : null,
            HoaFees: fees,
            OneHomeMonthlyHoaTotal: custom is { } c && Str(c, "AssociationFeeTotalFrequency") == "Monthly" ? Dec(c, "AssociationFeeTotal") : null,
            Photo: FirstPhoto(detail),
            Location: GeoPoint.TryCreate(Dec(p, "Latitude") is { } la ? (double)la : null, Dec(p, "Longitude") is { } lo ? (double)lo : null),
            Facts: ParseFacts(p),
            Subdivision: Str(p, "SubdivisionName")?.Trim() is { Length: > 0 } sub ? (sub.Length > 120 ? sub[..120] : sub) : null,
            ListedOn: ParseListedOn(Str(p, "ListingContractDate")),
            PropertyType: Str(p, "PropertyType")?.Trim() is { Length: > 0 } type ? (type.Length > 40 ? type[..40] : type) : null);
    }

    /// <summary>All photos (medium size) in their listed order, with captions, and the public remarks. Entries without a link are skipped.</summary>
    public static ListingPhotoSet ParseListingPhotos(string json)
    {
        ThrowIfSchemaDrift(json);
        using var doc = JsonDocument.Parse(json);
        var detail = doc.RootElement.GetProperty("data").GetProperty("listingDetail");
        var remarks = detail.TryGetProperty("property", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "PublicRemarks")?.Trim() : null;
        var photos = new List<(int Order, int Index, ListingPhotoRef Photo)>();
        if (detail.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var m in media.EnumerateArray())
            {
                index++;
                if (m.ValueKind != JsonValueKind.Object) continue;
                if (Str(m, "MediaType") is { } type && type.Contains("video", StringComparison.OrdinalIgnoreCase)) continue;
                if (!m.TryGetProperty("Image", out var image) || image.ValueKind != JsonValueKind.Object) continue;
                if (!image.TryGetProperty("Medium", out var medium) || medium.ValueKind != JsonValueKind.Object) continue;
                var url = Str(medium, "mediaUrl");
                if (string.IsNullOrWhiteSpace(url)) continue;
                var caption = Str(m, "ShortDescription")?.Trim();
                if (caption is { Length: > 200 }) caption = caption[..200];
                var order = m.TryGetProperty("Order", out var ov) && (ov.ValueKind == JsonValueKind.Number ? ov.TryGetInt32(out var on) : int.TryParse(ov.GetString(), out on)) ? on : int.MaxValue - 1;
                photos.Add((order, index, new ListingPhotoRef(Str(m, "MediaKey"), url, string.IsNullOrEmpty(caption) ? null : caption)));
            }
        }
        return new ListingPhotoSet(string.IsNullOrEmpty(remarks) ? null : remarks, photos.OrderBy(x => x.Order).ThenBy(x => x.Index).Select(x => x.Photo).ToList());
    }

    public static Availability MapAvailability(string? raw) => raw switch
    {
        "Active" => Availability.Active,
        "ActiveUnderContract" => Availability.ActiveUnderContract,
        "Pending" => Availability.Pending,
        "ComingSoon" => Availability.ComingSoon,
        "Hold" => Availability.Hold,
        "Closed" => Availability.Closed,
        "Canceled" => Availability.Canceled,
        "Expired" => Availability.Expired,
        "Withdrawn" => Availability.Withdrawn,
        "Deleted" => Availability.Deleted,
        _ => Availability.Unknown,
    };

    public static ChangeEvent MapChange(string? raw) =>
        Enum.TryParse<ChangeEvent>(raw, ignoreCase: false, out var e) ? e : ChangeEvent.Unknown;

    public static FeeFrequency ParseFrequency(string? raw)
    {
        var key = new string((raw ?? "").Where(char.IsLetter).ToArray()).ToLowerInvariant();
        return key switch
        {
            "monthly" => FeeFrequency.Monthly,
            "quarterly" => FeeFrequency.Quarterly,
            "semiannually" or "semiannual" or "biannually" => FeeFrequency.SemiAnnually,
            "annually" or "annual" or "yearly" => FeeFrequency.Annually,
            "onetime" => FeeFrequency.OneTime,
            _ => FeeFrequency.Unknown,
        };
    }

    private static ListingSnapshot ParseCard(JsonElement card)
    {
        var p = card.GetProperty("property");
        return new ListingSnapshot(
            Id: card.GetProperty("id").GetString() ?? "",
            MlsNumber: Str(p, "ListingId") ?? "",
            Availability: MapAvailability(Str(p, "StandardStatus")),
            LastChange: MapChange(Str(p, "MajorChangeType")),
            LastChangeAt: DateTimeOffset.TryParse(Str(p, "MajorChangeTimestamp"), out var at) ? at : null,
            ListPrice: Dec(p, "ListPrice"),
            PreviousListPrice: Dec(p, "PreviousListPrice"),
            StreetNumber: Str(p, "StreetNumber"),
            StreetName: Str(p, "StreetName"),
            City: Str(p, "City"),
            Photo: FirstPhoto(card),
            Location: GeoPoint.TryCreate(Dec(p, "Latitude") is { } la ? (double)la : null, Dec(p, "Longitude") is { } lo ? (double)lo : null),
            Facts: ParseFacts(p),
            Subdivision: Str(p, "SubdivisionName")?.Trim() is { Length: > 0 } sub ? (sub.Length > 120 ? sub[..120] : sub) : null,
            ListedOn: ParseListedOn(Str(p, "ListingContractDate")));
    }

    /// <summary>
    /// Bedrooms, bathrooms and living area from a listing's property. Living area is what the buyers mean by square footage (building area
    /// is the fallback); a half bath counts as 0.5, and the plain bathroom total is the fallback when the full and half counts are missing.
    /// </summary>
    /// <summary>The day the listing went on the market ("2026-12-09"). Anything that is not a plausible date (or is in the future) is no date.</summary>
    public static DateOnly? ParseListedOn(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
        && day.Year >= 1990 && day <= DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2) ? day : null;

    public static HomeFacts? ParseFacts(JsonElement property)
    {
        var area = Dec(property, "LivingArea") ?? Dec(property, "BuildingAreaTotal");
        double? baths = Dec(property, "BathroomsFull") is { } full
            ? (double)full + (Dec(property, "BathroomsHalf") is { } half ? (double)half / 2.0 : 0.0)
            : Dec(property, "BathroomsTotalInteger") is { } total ? (double)total : null;
        return HomeFacts.TryCreate(Dec(property, "BedroomsTotal") is { } beds ? (double)beds : null, baths, area is { } a ? (double)a : null);
    }

    /// <summary>The listing's first photo (lowest Order), at the medium size. Null when there is none or its link is missing.</summary>
    public static ListingPhoto? FirstPhoto(JsonElement listing)
    {
        if (!listing.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array) return null;
        ListingPhoto? best = null;
        var bestOrder = int.MaxValue;
        foreach (var m in media.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object) continue;
            if (!m.TryGetProperty("Image", out var image) || image.ValueKind != JsonValueKind.Object) continue;
            if (!image.TryGetProperty("Medium", out var medium) || medium.ValueKind != JsonValueKind.Object) continue;
            var url = Str(medium, "mediaUrl");
            if (string.IsNullOrWhiteSpace(url)) continue;
            var order = int.TryParse(Str(m, "Order"), out var o) ? o : int.MaxValue - 1;
            if (order >= bestOrder) continue;
            bestOrder = order;
            best = new ListingPhoto(Str(m, "MediaKey"), url);
        }
        return best;
    }

    private static void ThrowIfSchemaDrift(string json)
    {
        var r = GraphQlErrors.Classify(json);
        if (r.Kind == GraphQlErrorKind.SchemaDrift)
            throw new OneHomeSchemaException($"OneHome schema no longer matches our query: {r.Message}");
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal? Dec(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    private static int? Int(JsonElement? e, string name) =>
        e is { } el && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
}
