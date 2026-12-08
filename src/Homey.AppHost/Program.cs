var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres").WithDataVolume();
var db = postgres.AddDatabase("homey");

var api = builder.AddDotnetProject("api", "../Homey.Api/Homey.Api.csproj")
    .WithReference(db).WaitFor(db);
// Local development: apply migrations to the local container database, but do not call OneHome at startup.
// Run a sync on purpose with:  dotnet run --project src/Homey.Sync -- --once
// The magic link is passed through from the environment or user secrets (OneHome:MagicLink); it is never written to a file.
builder.AddDotnetProject("sync", "../Homey.Sync/Homey.Sync.csproj")
    .WithReference(db).WithReference(api).WaitFor(db)
    .WithEnvironment("Database__MigrateOnStart", "true")
    .WithEnvironment("Sync__RunMissedOnStartup", "false")
    .WithEnvironment("OneHome__MagicLink", builder.Configuration["OneHome:MagicLink"] ?? "");
builder.AddDotnetProject("web", "../Homey.Web/Homey.Web.csproj")
    .WithReference(api).WithExternalHttpEndpoints();

builder.Build().Run();
