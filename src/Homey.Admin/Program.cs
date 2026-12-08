using Homey.Admin;
using Homey.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

// Homey.Admin: who may sign in.
//   dotnet run --project src/Homey.Admin -- members list [--show-emails]
//   dotnet run --project src/Homey.Admin -- members add "Partner" partner@gmail.com [--role buyer]
//   dotnet run --project src/Homey.Admin -- members set-email Mike mike@example.com      (a name or an id from the list)
//   dotnet run --project src/Homey.Admin -- backup decrypt <backup.hybk> <restored.dump>    (no database needed; passphrase from HOMEY_BACKUP_PASSPHRASE)
//   dotnet run --project src/Homey.Admin -- members clear-email Partner                   (takes away sign-in, keeps their ratings)
//
// Connection string: ConnectionStrings:Homey in appsettings.json, the ConnectionStrings__Homey or HOMEY_CONNECTION environment
// variable, or --connection. Emails are only ever typed here, never committed. Addresses are masked unless --show-emails is given.

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args.Where(a => a != "--show-emails").ToArray(), new Dictionary<string, string> { ["--connection"] = "ConnectionStrings:Homey", ["--role"] = "role" })
    .Build();

// Values after options (--role buyer, --connection x) are not positional arguments.
var values = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] is "--role" or "--connection") { i++; continue; }
    if (args[i].StartsWith("--")) continue;
    values.Add(args[i]);
}
var reveal = args.Contains("--show-emails");

// Opening a backup needs only the file and the passphrase, never a database, so it is handled first.
if (values.Count >= 4 && values[0] == "backup" && values[1] == "decrypt")
{
    var passphrase = Environment.GetEnvironmentVariable("HOMEY_BACKUP_PASSPHRASE") ?? config["Backup:Passphrase"];
    if (string.IsNullOrEmpty(passphrase))
    {
        Console.Error.WriteLine("Set HOMEY_BACKUP_PASSPHRASE to the backup passphrase (never type it on the command line).");
        return 2;
    }
    try
    {
        await Homey.Backup.BackupFiles.DecryptFileAsync(values[2], values[3], passphrase);
        Console.WriteLine($"Opened. Wrote {values[3]}.");
        return 0;
    }
    catch (Exception ex) when (ex is Homey.Backup.BackupCryptoException or IOException)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
}

var connection = config["ConnectionStrings:Homey"];
if (string.IsNullOrWhiteSpace(connection)) connection = Environment.GetEnvironmentVariable("HOMEY_CONNECTION");
connection = DatabaseUrl.Resolve(connection, Environment.GetEnvironmentVariable("DATABASE_URL")); // Fly's postgres:// form
if (string.IsNullOrWhiteSpace(connection) || values.Count < 2 || values[0] != "members")
{
    Console.Error.WriteLine("Usage: Homey.Admin members list | add <name> <email> [--role buyer|agent] | set-email <name-or-id> <email> | clear-email <name-or-id>");
    Console.Error.WriteLine("Set HOMEY_CONNECTION (or ConnectionStrings__Homey) to the database connection string.");
    return 2;
}

await using var db = new HomeyDbContext(HomeyDb.Configure(new DbContextOptionsBuilder<HomeyDbContext>(), connection).Options);
if ((await db.Database.GetPendingMigrationsAsync()).Any())
{
    Console.Error.WriteLine("The database has pending migrations. Run the Sync worker with --migrate first (only against a database you mean to change).");
    return 2;
}

var admin = new MemberAdmin(db);
try
{
    switch (values[1])
    {
        case "list":
            foreach (var line in await admin.ListAsync(reveal)) Console.WriteLine(line);
            return 0;
        case "add" when values.Count >= 4:
        {
            var role = string.Equals(config["role"], "agent", StringComparison.OrdinalIgnoreCase) ? MemberRole.Agent : MemberRole.Buyer;
            var member = await admin.AddAsync(values[2], values[3], role);
            Console.WriteLine($"Added {member.DisplayName} (id {member.Id}, {(role == MemberRole.Buyer ? "buyer" : "agent")}), sign-in as {MemberAdmin.Show(member.Email, reveal)}.");
            return 0;
        }
        case "set-email" when values.Count >= 4:
        {
            var member = await admin.SetEmailAsync(values[2], values[3]);
            Console.WriteLine($"{member.DisplayName} (id {member.Id}) can now sign in as {MemberAdmin.Show(member.Email, reveal)}.");
            return 0;
        }
        case "clear-email" when values.Count >= 3:
        {
            var member = await admin.ClearEmailAsync(values[2]);
            Console.WriteLine($"{member.DisplayName} (id {member.Id}) can no longer sign in. Their ratings and notes are untouched.");
            return 0;
        }
        default:
            Console.Error.WriteLine("Unknown or incomplete command. Run with no arguments for usage.");
            return 2;
    }
}
catch (AdminException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
