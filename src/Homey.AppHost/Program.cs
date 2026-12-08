var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres").WithDataVolume();
var db = postgres.AddDatabase("homey");

// Api: internal. Local development only: no service key, migrations applied to the local container database,
// and the OneHome link passed through (from the environment or user secrets) for the Refresh button.
var api = builder.AddDotnetProject("api", "../Homey.Api/Homey.Api.csproj")
    .WithReference(db).WaitFor(db)
    .WithEnvironment("Database__MigrateOnStart", "true")
    .WithEnvironment("OneHome__MagicLink", builder.Configuration["OneHome:MagicLink"] ?? "");
// Local development: apply migrations to the local container database, but do not call OneHome at startup.
// Run a sync on purpose with:  dotnet run --project src/Homey.Sync -- --once
// The magic link is passed through from the environment or user secrets (OneHome:MagicLink); it is never written to a file.
builder.AddDotnetProject("sync", "../Homey.Sync/Homey.Sync.csproj")
    .WithReference(db).WithReference(api).WaitFor(db)
    .WithEnvironment("Database__MigrateOnStart", "true")
    .WithEnvironment("Sync__RunMissedOnStartup", "false")
    .WithEnvironment("OneHome__MagicLink", builder.Configuration["OneHome:MagicLink"] ?? "");
// Web: the pages people use. Signs people in (local development sign-in only; production has no sign-in until D-12 is decided).
// Google sign-in is passed through from the environment or user secrets (Authentication:Google:ClientId / ClientSecret). With
// neither set, only the local development sign-in is offered.
builder.AddDotnetProject("web", "../Homey.Web/Homey.Web.csproj")
    .WithReference(api).WaitFor(api).WithExternalHttpEndpoints()
    .WithEnvironment("Authentication__Google__ClientId", builder.Configuration["Authentication:Google:ClientId"] ?? "")
    .WithEnvironment("Authentication__Google__ClientSecret", builder.Configuration["Authentication:Google:ClientSecret"] ?? "");

builder.Build().Run();
