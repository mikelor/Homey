using Homey.Data;
using Homey.Import;
using Microsoft.EntityFrameworkCore;

// One-time spreadsheet import.
//   dotnet run --project src/Homey.Import.Cli -- <tracker.xlsx> --buyer "Name" [--dry-run] [--migrate]
// Connection string: --connection "<npgsql string>" or the HOMEY_CONNECTION environment variable.
// The spreadsheet is only read, never changed. --dry-run does everything, prints the report, saves nothing.

var path = args.FirstOrDefault(a => !a.StartsWith("--"));
string? Option(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

var connection = Option("--connection") ?? Environment.GetEnvironmentVariable("HOMEY_CONNECTION");
var buyer = Option("--buyer");
var dryRun = args.Contains("--dry-run");
var migrate = args.Contains("--migrate");

if (path is null || connection is null || buyer is null)
{
    Console.Error.WriteLine("Usage: Homey.Import.Cli <tracker.xlsx> --buyer \"Name\" [--connection \"...\"] [--dry-run] [--migrate]");
    Console.Error.WriteLine("Set HOMEY_CONNECTION instead of --connection to keep the password out of the command line.");
    return 2;
}
if (!File.Exists(path)) { Console.Error.WriteLine($"File not found: {path}"); return 2; }

await using var db = new HomeyDbContext(HomeyDb.Configure(new DbContextOptionsBuilder<HomeyDbContext>(), connection).Options);
if (migrate) await db.Database.MigrateAsync();
else if ((await db.Database.GetPendingMigrationsAsync()).Any())
{
    Console.Error.WriteLine("The database has pending migrations. Re-run with --migrate (only against a database you mean to change).");
    return 2;
}

var data = SpreadsheetReader.ReadFile(path);
var report = await new SpreadsheetImporter(db).ImportAsync(data, new ImportOptions { BuyerName = buyer, DryRun = dryRun });
Console.WriteLine(report.ToText());
return 0;
