using Homey.Connectors.OneHome;
using Homey.Data;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;

// Homey.Sync: runs the OneHome sync once a day, or once on demand.
//   dotnet run --project src/Homey.Sync                     # daily scheduler (default 07:00 America/Los_Angeles)
//   dotnet run --project src/Homey.Sync -- --once           # one run now, then exit
//   dotnet run --project src/Homey.Sync -- --once --migrate # apply pending migrations first (a database you mean to change)
//
// Exit codes for --once: 0 succeeded, 1 failed or schema changed, 2 needs a person (new link or blocked),
// 3 nothing done (another sync is running, or Sync:Enabled is false).
//
// Settings: appsettings.json, then environment variables (Sync__DailyAt, OneHome__MagicLink, ConnectionStrings__homey), then the command line.
// The magic link is a credential: user secrets, an .env file that is not committed, or a Fly secret. Never appsettings.json.

var builder = Host.CreateApplicationBuilder(args);
var once = args.Contains("--once");
var migrate = args.Contains("--migrate") || builder.Configuration.GetValue<bool>("Database:MigrateOnStart");

var connection = builder.Configuration.GetConnectionString("homey") ?? builder.Configuration.GetConnectionString("Homey");
if (string.IsNullOrWhiteSpace(connection))
{
    Console.Error.WriteLine("No database connection string. Set ConnectionStrings__homey (Aspire does this for you).");
    return 2;
}

var schedule = builder.Configuration.GetSection("Sync").Get<SyncScheduleOptions>() ?? new SyncScheduleOptions();
var syncOptions = builder.Configuration.GetSection("Sync").Get<SyncOptions>() ?? new SyncOptions();
var oneHome = builder.Configuration.GetSection("OneHome").Get<OneHomeOptions>() ?? new OneHomeOptions();

builder.Services.AddDbContext<HomeyDbContext>(o => HomeyDb.Configure(o, connection));
builder.Services.AddSingleton(schedule);
builder.Services.AddSingleton(syncOptions);
builder.Services.AddSingleton(oneHome);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<IOneHomeClient, OneHomeClient>();
builder.Services.AddScoped<SyncRunner>();
builder.Services.AddSingleton<ISyncJob, ScopedSyncJob>();
if (!once) builder.Services.AddHostedService<DailySyncService>();

var host = builder.Build();

if (migrate)
{
    await using var scope = host.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<HomeyDbContext>().Database.MigrateAsync();
}

if (!once)
{
    await host.RunAsync();
    return 0;
}

if (!schedule.Enabled)
{
    Console.Error.WriteLine("Sync is disabled here (Sync:Enabled is false). Nothing was done.");
    return SyncExitCodes.For(SyncOutcome.AlreadyRunning);
}

var result = await host.Services.GetRequiredService<ISyncJob>().RunAsync(SyncTrigger.Cli);
Console.WriteLine($"Sync {result.Outcome}: {result.HomesChecked} homes checked, {result.HomesChanged} changed, {result.EventsWritten} events.");
if (!string.IsNullOrWhiteSpace(result.Message)) Console.WriteLine(result.Message);
if (result.RetryAfter is { } wait) Console.WriteLine($"Try again in {wait.TotalMinutes:F0} minute(s).");
return SyncExitCodes.For(result.Outcome);
