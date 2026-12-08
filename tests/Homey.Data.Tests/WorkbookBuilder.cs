using ClosedXML.Excel;
using Homey.Import;

namespace Homey.Data.Tests;

/// <summary>Builds a synthetic tracker workbook with the same tabs and headers as the real one. No real data.</summary>
sealed class WorkbookBuilder
{
    private readonly XLWorkbook _wb = new();
    private readonly Dictionary<string, int> _next = [];

    private static readonly string[] FavoritesHeaders =
        ["Ranking", "Map #", "Photo", "Address", "Name", "Price ($)", "HOA ($/mo)", "Zestimate ($)", "Beds", "Baths", "Sq Ft", "$ / Sq Ft", "Zillow Status", "Kitchen", "Bathrooms", "Outside", "Location", "Notes", "MLS #"];
    private static readonly string[] TouredHeaders =
        ["Ranking", "Photo", "Address", "Name", "Price ($)", "HOA ($/mo)", "Beds", "Baths", "Sq Ft", "Zillow Status", "MLS #", "My Status", "Kitchen", "Bathrooms", "Outside", "Location", "Notes"];
    private static readonly string[] RemovedHeaders =
        ["Ranking", "Photo", "Address", "Name", "Price ($)", "HOA ($/mo)", "Beds", "Baths", "Sq Ft", "MLS #", "My Status", "Kitchen", "Bathrooms", "Outside", "Location", "Notes"];
    private static readonly string[] OneHomeHeaders =
        ["Ranking", "Photo", "Address", "Name", "Price ($)", "HOA ($/mo)", "Beds", "Baths", "Sq Ft", "$ / Sq Ft", "Year Built", "Fits Criteria", "OneHome Status", "MLS #", "My Status", "Kitchen", "Bathrooms", "Outside", "Location", "Notes"];

    public WorkbookBuilder()
    {
        Sheet(SpreadsheetData.FavoritesTab, FavoritesHeaders);
        Sheet(SpreadsheetData.TouredTab, TouredHeaders);
        Sheet(SpreadsheetData.RemovedTab, RemovedHeaders);
        Sheet(SpreadsheetData.OneHomeOnlyTab, OneHomeHeaders);
        // Map tab: title rows, then the header starts in column L (12), like the real sheet.
        var map = _wb.AddWorksheet(SpreadsheetData.MapTab);
        map.Cell(1, 1).Value = "Favorites Map";
        map.Cell(2, 1).Value = "Pin numbers match the Map # column on the Favorites tab.";
        string[] mapHeaders = ["#", "Rank", "Photo", "Address", "MLS #", "Name", "Price", "Bd/Ba", "My Status"];
        for (var i = 0; i < mapHeaders.Length; i++) map.Cell(3, 12 + i).Value = mapHeaders[i];
        _next[SpreadsheetData.MapTab] = 4;
    }

    private void Sheet(string name, string[] headers)
    {
        var ws = _wb.AddWorksheet(name);
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
        _next[name] = 2;
    }

    public WorkbookBuilder Row(string tab, Dictionary<string, object?> values)
    {
        var ws = _wb.Worksheet(tab);
        var r = _next[tab]++;
        var headers = ws.Row(1).CellsUsed().ToDictionary(c => c.GetString(), c => c.Address.ColumnNumber);
        foreach (var (key, value) in values)
        {
            if (value is null) continue;
            var cell = ws.Cell(r, headers[key]);
            switch (value)
            {
                case int i: cell.Value = i; break;
                case double d: cell.Value = d; break;
                case decimal m: cell.Value = (double)m; break;
                default: cell.Value = value.ToString(); break;
            }
        }
        return this;
    }

    public WorkbookBuilder MapRow(object mls, string name, string status)
    {
        var ws = _wb.Worksheet(SpreadsheetData.MapTab);
        var r = _next[SpreadsheetData.MapTab]++;
        if (mls is int i) ws.Cell(r, 16).Value = i; else ws.Cell(r, 16).Value = mls.ToString();
        ws.Cell(r, 17).Value = name;
        ws.Cell(r, 20).Value = status;
        return this;
    }

    public SpreadsheetData Build()
    {
        using var ms = new MemoryStream();
        _wb.SaveAs(ms);
        ms.Position = 0;
        return SpreadsheetReader.Read(ms);
    }
}
