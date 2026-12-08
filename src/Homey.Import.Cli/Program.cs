using Homey.Data;
using Homey.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

// One-time spreadsheet import.
//   dotnet run --project src/Homey.Import.Cli -- <tracker.xlsx> [--dry-run] [--migrate]
//
// Settings come from appsettings.json, then environment variables, then the command line (last one wins):
//   Import:BuyerName          the buyer whose ratings, rank and notes the sheet holds   (--buyer "Mike")
//   Import:ProfileName        the search profile name                                   (--profile "Home search")
//   Import:TrackerPath        the spreadsheet, if not given as the first argument       (--tracker "...")
//   ConnectionStrings:Homey   Npgsql connection string                                  (--connection "...")
// Environment variables use double underscores: Import__BuyerName, ConnectionStrings__Homey.
// HOMEY_CONNECTION is also accepted for the connection string. Keep passwords out of appsettings.json.
//
// The spreadsheet is only read, never changed. --dry-run does everything, prints the report, saves nothing.

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args, new Dictionary<string, string>
    {
        ["--buyer"] = "Import:BuyerName",
        ["--profile"] = "Import:ProfileName",
        ["--tracker"] = "Import:TrackerPath",
        ["--connection"] = "ConnectionStrings:Homey",
    })
    .Build();

var path = args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a) || !a.StartsWith("--") && a.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
           ?? config["Import:TrackerPath"];
var connection = config["ConnectionStrings:Homey"];
if (string.IsNullOrWhiteSpace(connection)) connection = Environment.GetEnvironmentVariable("HOMEY_CONNECTION");
connection = DatabaseUrl.Resolve(connection, Environment.GetEnvironmentVariable("DATABASE_URL")); // Fly's postgres:// form
var buyer = config["Import:BuyerName"];
var profile = config["Import:ProfileName"] ?? "Home search";
var dryRun = args.Contains("--dry-run");
var migrate = args.Contains("--migrate");

if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(buyer))
{
    Console.Error.WriteLine("Usage: Homey.Import.Cli <tracker.xlsx> [--buyer \"Name\"] [--connection \"...\"] [--dry-run] [--migrate]");
    Console.Error.WriteLine("The buyer name comes from Import:BuyerName in appsettings.json unless --buyer is given.");
    Console.Error.WriteLine("Set HOMEY_CONNECTION (or ConnectionStrings__Homey) to keep the password out of the command line.");
    return 2;
}
if (!File.Exists(path)) { Console.Error.WriteLine($"File not found: {path}"); return 2; }

Console.WriteLine($"Buyer: {buyer}; profile: {profile}; {(dryRun ? "dry run" : "saving")}");

await using var db = new HomeyDbContext(HomeyDb.Configure(new DbContextOptionsBuilder<HomeyDbContext>(), connection).Options);
if (migrate) await db.Database.MigrateAsync();
else if ((await db.Database.GetPendingMigrationsAsync()).Any())
{
    Console.Error.WriteLine("The database has pending migrations. Re-run with --migrate (only against a database you mean to change).");
    return 2;
}

var data = SpreadsheetReader.ReadFile(path);
var report = await new SpreadsheetImporter(db).ImportAsync(data, new ImportOptions { BuyerName = buyer, ProfileName = profile, DryRun = dryRun });
Console.WriteLine(report.ToText());
return 0;
