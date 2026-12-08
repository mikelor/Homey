using System.Globalization;
using System.Text;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Import;

public sealed class ImportOptions
{
    /// <summary>The buyer whose ratings, rank and notes the spreadsheet holds.</summary>
    public string BuyerName { get; set; } = "Buyer";
    public string ProfileName { get; set; } = "Home search";
    /// <summary>Do everything, report, then roll back.</summary>
    public bool DryRun { get; set; }
    public TimeProvider Clock { get; set; } = TimeProvider.System;
}

public sealed class TabCount
{
    public int Read { get; set; }
    public int Imported { get; set; }
    public int AlreadyImported { get; set; }
    public int Skipped { get; set; }
}

public sealed class ImportReport
{
    public bool DryRun { get; init; }
    public Dictionary<string, TabCount> Tabs { get; } = [];
    public int PropertiesCreated { get; set; }
    public int HouseholdRowsCreated { get; set; }
    public int AssessmentsCreated { get; set; }
    public int RatingsCreated { get; set; }
    public int HoaFeesCreated { get; set; }
    public int HoaNoneConfirmed { get; set; }
    public int ListingsCreated { get; set; }
    public int CategoriesCreated { get; set; }
    public int RanksIgnoredOnPassedRows { get; set; }
    public List<string> Warnings { get; } = [];

    public TabCount Tab(string name) => Tabs.TryGetValue(name, out var t) ? t : Tabs[name] = new TabCount();

    /// <summary>A plain-text summary. Contains counts and row numbers only, never addresses or nicknames.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(DryRun ? "DRY RUN (nothing saved)" : "IMPORT COMPLETE");
        foreach (var (name, t) in Tabs)
            sb.AppendLine($"  {name,-13} read {t.Read,3}  imported {t.Imported,3}  already imported {t.AlreadyImported,3}  skipped {t.Skipped,3}");
        sb.AppendLine($"  homes created {PropertiesCreated}, household rows {HouseholdRowsCreated}, assessments {AssessmentsCreated}, ratings {RatingsCreated}");
        sb.AppendLine($"  HOA fees {HoaFeesCreated}, HOA none-confirmed {HoaNoneConfirmed}, manual listings {ListingsCreated}, new rating categories {CategoriesCreated}");
        if (RanksIgnoredOnPassedRows > 0) sb.AppendLine($"  ranks ignored on Removed rows: {RanksIgnoredOnPassedRows} (a passed home has no rank)");
        sb.AppendLine("  not imported by design: Zestimate, photos, Map #, $/Sq Ft, Fits Criteria (computed or optional)");
        sb.AppendLine($"  warnings: {Warnings.Count}");
        foreach (var w in Warnings) sb.AppendLine("    - " + w);
        return sb.ToString();
    }
}

/// <summary>
/// One-time import of the favorites tracker. After it runs, Homey is the source of truth for the household's own
/// fields. Re-running never overwrites anything a person has changed: homes already imported are left alone.
/// </summary>
public sealed class SpreadsheetImporter(HomeyDbContext db)
{
    private static readonly string[] RatingColumns = ["Kitchen", "Bathrooms", "Outside", "Location"];

    public async Task<ImportReport> ImportAsync(SpreadsheetData data, ImportOptions options, CancellationToken ct = default)
    {
        var report = new ImportReport { DryRun = options.DryRun };
        var now = options.Clock.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profile = await db.SearchProfiles.FirstOrDefaultAsync(p => p.Name == options.ProfileName, ct);
        if (profile is null) { profile = new SearchProfile { Name = options.ProfileName }; db.SearchProfiles.Add(profile); await db.SaveChangesAsync(ct); }
        var buyer = await db.Members.FirstOrDefaultAsync(m => m.SearchProfileId == profile.Id && m.Role == MemberRole.Buyer && m.DisplayName == options.BuyerName, ct);
        if (buyer is null) { buyer = new Member { SearchProfileId = profile.Id, DisplayName = options.BuyerName, Role = MemberRole.Buyer }; db.Members.Add(buyer); await db.SaveChangesAsync(ct); }

        var categories = await db.RatingCategories.Where(c => c.SearchProfileId == profile.Id).ToDictionaryAsync(c => c.Name, StringComparer.OrdinalIgnoreCase, ct);

        var map = new Dictionary<string, MapRow>();
        foreach (var m in data.Map.Where(m => m.MlsNumber is not null))
            if (!map.TryAdd(m.MlsNumber!, m)) report.Warnings.Add($"Map tab row {m.RowNumber}: duplicate MLS #, first one used");

        // Precedence when a home appears on several tabs: it is active if it is on an active tab.
        var tabs = new (string Tab, IReadOnlyList<SheetRow> Rows)[]
        {
            (SpreadsheetData.TouredTab, data.Toured),
            (SpreadsheetData.FavoritesTab, data.Favorites),
            (SpreadsheetData.OneHomeOnlyTab, data.OneHomeOnly),
            (SpreadsheetData.RemovedTab, data.Removed),
        };

        var chosenFrom = new Dictionary<string, string>();
        var activeRanks = new Dictionary<int, int>();

        foreach (var (tab, rows) in tabs)
        {
            var count = report.Tab(tab);
            foreach (var row in rows)
            {
                count.Read++;
                var where = $"{tab} row {row.RowNumber}";

                if (row.MlsNumber is null)
                {
                    count.Skipped++;
                    report.Warnings.Add($"{where}: no MLS #, skipped (add it by hand or after an address search)");
                    continue;
                }
                if (chosenFrom.TryGetValue(row.MlsNumber, out var earlier))
                {
                    count.Skipped++;
                    report.Warnings.Add($"{where}: MLS # also on the {earlier} tab, kept that one");
                    continue;
                }
                chosenFrom[row.MlsNumber] = tab;

                var property = await db.Properties.FirstOrDefaultAsync(p => p.MlsNumber == row.MlsNumber, ct);
                if (property is not null && await db.HouseholdProperties.AnyAsync(h => h.SearchProfileId == profile.Id && h.PropertyId == property.Id, ct))
                {
                    count.AlreadyImported++;
                    continue;
                }

                if (property is null)
                {
                    var a = AddressParser.Parse(row.Address);
                    property = new Property
                    {
                        MlsNumber = row.MlsNumber, StreetNumber = a.StreetNumber, StreetName = a.StreetName, UnitNumber = a.Unit,
                        City = a.City, State = a.State, PostalCode = a.PostalCode,
                        Beds = row.Beds, Baths = row.Baths, SquareFeet = row.SquareFeet, YearBuilt = row.YearBuilt, CreatedAt = now,
                    };
                    db.Properties.Add(property);
                    report.PropertiesCreated++;
                    ApplyHoa(property, row, now, report, where);
                    await db.SaveChangesAsync(ct); // assigns the id the rows below point at
                }

                map.TryGetValue(row.MlsNumber, out var mapRow);
                var nickname = ResolveNickname(row, mapRow, report, where);
                var (stage, reasons, note) = ResolveStage(tab, row, mapRow, report, where);

                db.HouseholdProperties.Add(new HouseholdProperty
                {
                    SearchProfileId = profile.Id, Property = property, Nickname = nickname, Stage = stage, StageChangedAt = now,
                    PassReasons = reasons, PassNote = stage == Stage.Passed ? note : null,
                });
                db.StageHistories.Add(new StageHistory
                {
                    SearchProfileId = profile.Id, PropertyId = property.Id, FromStage = null, ToStage = stage, At = now,
                    Note = note, Reasons = reasons,
                });
                report.HouseholdRowsCreated++;

                if (row.Price is not null)
                {
                    db.SourceListings.Add(new SourceListing
                    {
                        PropertyId = property.Id, Source = ListingSource.Manual, SourceKey = row.MlsNumber, ListPrice = row.Price,
                        Availability = Availability.Unknown, FirstSeenAt = now, LastSeenAt = now,
                    });
                    report.ListingsCreated++;
                }

                await AddAssessmentAsync(row, stage, buyer, profile, property, categories, now, report, activeRanks, where, ct);
                count.Imported++;
                await db.SaveChangesAsync(ct);
            }
        }

        foreach (var (rank, n) in activeRanks.Where(kv => kv.Value > 1))
            report.Warnings.Add($"Rank {rank} is used by {n} active homes; ranks are kept as in the sheet, please re-order in Homey");

        if (options.DryRun) await tx.RollbackAsync(ct); else await tx.CommitAsync(ct);
        return report;
    }

    private async Task AddAssessmentAsync(SheetRow row, Stage stage, Member buyer, SearchProfile profile, Property property,
        Dictionary<string, RatingCategory> categories, DateTimeOffset now, ImportReport report,
        Dictionary<int, int> activeRanks, string where, CancellationToken ct)
    {
        int? rank = row.Rank;
        if (rank is not null && stage == Stage.Passed) { report.RanksIgnoredOnPassedRows++; rank = null; }
        if (rank is not null && rank <= 0) { report.Warnings.Add($"{where}: rank {rank} is not positive, ignored"); rank = null; }
        if (rank is not null) activeRanks[rank.Value] = activeRanks.GetValueOrDefault(rank.Value) + 1;

        var ratings = new List<(string Category, RatingValue Value)>();
        var cells = new[] { row.Kitchen, row.Bathrooms, row.Outside, row.Location };
        for (var i = 0; i < RatingColumns.Length; i++)
        {
            if (cells[i] is null) continue;
            if (TryParseRating(cells[i]!, out var value)) ratings.Add((RatingColumns[i], value));
            else report.Warnings.Add($"{where}: {RatingColumns[i]} rating is not Low, Med or High, ignored");
        }

        if (rank is null && row.Notes is null && ratings.Count == 0) return;

        var assessment = new Assessment { MemberId = buyer.Id, PropertyId = property.Id, Notes = row.Notes, Rank = rank, UpdatedAt = now };
        db.Assessments.Add(assessment);
        report.AssessmentsCreated++;

        foreach (var (name, value) in ratings)
        {
            if (!categories.TryGetValue(name, out var category))
            {
                category = new RatingCategory { SearchProfileId = profile.Id, Name = name, Weight = 1m, SortOrder = categories.Count };
                db.RatingCategories.Add(category);
                await db.SaveChangesAsync(ct);
                categories[name] = category;
                report.CategoriesCreated++;
            }
            assessment.Ratings.Add(new Rating { CategoryId = category.Id, Value = value, UpdatedAt = now });
            report.RatingsCreated++;
        }
    }

    private void ApplyHoa(Property property, SheetRow row, DateTimeOffset now, ImportReport report, string where)
    {
        var raw = row.HoaRaw?.Trim();
        if (string.IsNullOrEmpty(raw)) return; // unknown stays unknown
        if (raw.Equals("none", StringComparison.OrdinalIgnoreCase)) { property.HoaNoneConfirmed = true; report.HoaNoneConfirmed++; return; }
        if (!decimal.TryParse(raw.Replace("$", "").Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            report.Warnings.Add($"{where}: HOA value is not a number or None, ignored");
            return;
        }
        if (amount == 0m) { property.HoaNoneConfirmed = true; report.HoaNoneConfirmed++; return; }
        property.HoaFees.Add(new HoaFee
        {
            Name = "HOA (imported)", Amount = Math.Round(amount, 2), Frequency = FeeFrequency.Monthly, Source = FeeSource.Manual,
            IsMandatory = true, AsOf = now, Note = "Imported from the spreadsheet; replaced by the real breakdown on first sync.",
        });
        report.HoaFeesCreated++;
    }

    private static string? ResolveNickname(SheetRow row, MapRow? map, ImportReport report, string where)
    {
        var name = row.Name;
        if (row.Tab == SpreadsheetData.FavoritesTab && map?.Name is { } mapName)
        {
            if (name is not null && !string.Equals(name, mapName, StringComparison.Ordinal))
                report.Warnings.Add($"{where}: Name differs from the Map tab; Map tab wins");
            name = mapName;
        }
        if (name is { Length: > 40 })
        {
            report.Warnings.Add($"{where}: nickname longer than 40 characters, shortened");
            name = name[..40].TrimEnd();
        }
        return name;
    }

    private static (Stage Stage, List<string> Reasons, string Note) ResolveStage(string tab, SheetRow row, MapRow? map, ImportReport report, string where)
    {
        var note = $"Imported from the spreadsheet ({tab} tab).";
        switch (tab)
        {
            case SpreadsheetData.RemovedTab:
                return (Stage.Passed, [PassReasons.ImportedUnspecified], note);
            case SpreadsheetData.TouredTab:
                return (FromStatus(row.Status ?? "Toured"), [], note);
            case SpreadsheetData.FavoritesTab:
                return (FromStatus(map?.Status ?? "Interested?"), [], note);
            default:
                return (FromStatus(row.Status ?? "Interested?"), [], note);
        }

        Stage FromStatus(string status)
        {
            switch (status.Trim().ToLowerInvariant())
            {
                case "interested?" or "interested": return Stage.NewCandidate;
                case "want to tour": return Stage.WantToTour;
                case "toured": return Stage.TouredCandidate;
                case "pass": return Stage.Passed;
                case "offer": return Stage.Offered;
                case "off market":
                    report.Warnings.Add($"{where}: status Off market is an availability, not a stage; imported as New candidate");
                    return Stage.NewCandidate;
                default:
                    report.Warnings.Add($"{where}: unknown status, imported as New candidate");
                    return Stage.NewCandidate;
            }
        }
    }

    private static bool TryParseRating(string text, out RatingValue value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "low": value = RatingValue.Low; return true;
            case "med" or "medium": value = RatingValue.Med; return true;
            case "high": value = RatingValue.High; return true;
            default: value = default; return false;
        }
    }
}
