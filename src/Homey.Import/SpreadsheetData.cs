namespace Homey.Import;

/// <summary>One data row from a tracker tab, with values exactly as the sheet holds them (parsed, not yet judged).</summary>
public sealed record SheetRow(
    string Tab,
    int RowNumber,
    string? Name,
    string? Address,
    string? MlsNumber,
    decimal? Price,
    string? HoaRaw,
    decimal? Beds,
    decimal? Baths,
    int? SquareFeet,
    int? YearBuilt,
    int? Rank,
    string? Kitchen,
    string? Bathrooms,
    string? Outside,
    string? Location,
    string? Notes,
    string? Status);

/// <summary>A row on the Map tab, which holds the current Name and My Status for the Favorites tab.</summary>
public sealed record MapRow(int RowNumber, string? MlsNumber, string? Name, string? Status);

public sealed record SpreadsheetData(
    IReadOnlyList<SheetRow> Favorites,
    IReadOnlyList<SheetRow> Toured,
    IReadOnlyList<SheetRow> Removed,
    IReadOnlyList<SheetRow> OneHomeOnly,
    IReadOnlyList<MapRow> Map)
{
    public const string FavoritesTab = "Favorites";
    public const string TouredTab = "Toured";
    public const string RemovedTab = "Removed";
    public const string OneHomeOnlyTab = "OneHome Only";
    public const string MapTab = "Map";
}
