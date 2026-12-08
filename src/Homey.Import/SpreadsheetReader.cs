using System.Globalization;
using ClosedXML.Excel;

namespace Homey.Import;

/// <summary>Reads the favorites tracker. Finds columns by header name, so column order does not matter.</summary>
public static class SpreadsheetReader
{
    /// <summary>
    /// Opens the file with shared read access, because OneDrive or Excel may hold it open. The file is never modified.
    /// </summary>
    public static SpreadsheetData ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(stream);
    }

    public static SpreadsheetData Read(Stream stream)
    {
        using var wb = new XLWorkbook(stream);
        return new SpreadsheetData(
            ReadTab(wb, SpreadsheetData.FavoritesTab),
            ReadTab(wb, SpreadsheetData.TouredTab),
            ReadTab(wb, SpreadsheetData.RemovedTab),
            ReadTab(wb, SpreadsheetData.OneHomeOnlyTab),
            ReadMap(wb));
    }

    private static List<SheetRow> ReadTab(XLWorkbook wb, string tab)
    {
        var rows = new List<SheetRow>();
        if (!wb.TryGetWorksheet(tab, out var ws)) return rows;
        if (!TryFindHeader(ws, out var headerRow, out var cols)) return rows;

        var last = ws.LastRowUsed()?.RowNumber() ?? headerRow;
        for (var r = headerRow + 1; r <= last; r++)
        {
            string? Text(string name) => cols.TryGetValue(name, out var c) ? CellText(ws.Cell(r, c)) : null;
            decimal? Num(string name) => cols.TryGetValue(name, out var c) ? CellNumber(ws.Cell(r, c)) : null;

            var row = new SheetRow(
                Tab: tab, RowNumber: r,
                Name: Text("Name"), Address: Text("Address"), MlsNumber: NormalizeMls(Text("MLS #")),
                Price: Num("Price ($)"), HoaRaw: Text("HOA ($/mo)"),
                Beds: Num("Beds"), Baths: Num("Baths"), SquareFeet: (int?)Num("Sq Ft"), YearBuilt: (int?)Num("Year Built"),
                Rank: (int?)Num("Ranking"),
                Kitchen: Text("Kitchen"), Bathrooms: Text("Bathrooms"), Outside: Text("Outside"), Location: Text("Location"),
                Notes: Text("Notes"), Status: Text("My Status"));

            if (IsBlank(row)) continue;
            rows.Add(row);
        }
        return rows;
    }

    private static List<MapRow> ReadMap(XLWorkbook wb)
    {
        var rows = new List<MapRow>();
        if (!wb.TryGetWorksheet(SpreadsheetData.MapTab, out var ws)) return rows;
        if (!TryFindHeader(ws, out var headerRow, out var cols)) return rows;
        var last = ws.LastRowUsed()?.RowNumber() ?? headerRow;
        for (var r = headerRow + 1; r <= last; r++)
        {
            var mls = cols.TryGetValue("MLS #", out var m) ? NormalizeMls(CellText(ws.Cell(r, m))) : null;
            if (mls is null) continue;
            rows.Add(new MapRow(r, mls,
                cols.TryGetValue("Name", out var n) ? CellText(ws.Cell(r, n)) : null,
                cols.TryGetValue("My Status", out var s) ? CellText(ws.Cell(r, s)) : null));
        }
        return rows;
    }

    private static bool TryFindHeader(IXLWorksheet ws, out int headerRow, out Dictionary<string, int> cols)
    {
        cols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        headerRow = 0;
        var limit = Math.Min(15, ws.LastRowUsed()?.RowNumber() ?? 0);
        for (var r = 1; r <= limit; r++)
        {
            var row = ws.Row(r);
            var cells = row.CellsUsed().ToList();
            if (!cells.Any(c => string.Equals(CellText(c), "MLS #", StringComparison.OrdinalIgnoreCase))) continue;
            headerRow = r;
            foreach (var c in cells)
            {
                var name = CellText(c);
                if (name is not null && !cols.ContainsKey(name)) cols[name] = c.Address.ColumnNumber;
            }
            return true;
        }
        return false;
    }

    private static bool IsBlank(SheetRow r) =>
        r.MlsNumber is null && r.Address is null && r.Name is null && r.Notes is null;

    /// <summary>MLS numbers come as numbers (2801495) or text; compare them as plain digit strings.</summary>
    public static string? NormalizeMls(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var t = raw.Trim();
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d == decimal.Truncate(d)
            ? decimal.Truncate(d).ToString(CultureInfo.InvariantCulture)
            : t;
    }

    private static string? CellText(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        var text = cell.DataType == XLDataType.Number
            ? cell.GetDouble().ToString("0.################", CultureInfo.InvariantCulture)
            : cell.GetString();
        text = text.Trim();
        return text.Length == 0 ? null : text;
    }

    private static decimal? CellNumber(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        if (cell.DataType == XLDataType.Number) return (decimal)cell.GetDouble();
        var t = cell.GetString().Trim().Replace("$", "").Replace(",", "");
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
