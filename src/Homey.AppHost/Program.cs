var builder = DistributedApplication.CreateBuilder(args);

// ---- The local database: it keeps its data between runs --------------------------------------------------------------------
// Four things make that true, and each one is deliberate:
//  1. A named data volume ("homey-postgres-data"). The default name depends on the folder this project lives in, so moving the
//     repository would silently start an empty database. This name never changes.
//  2. A fixed password, kept in user secrets (Parameters:homey-db-password; local-env.ps1 creates it once). By default Aspire makes
//     a new random password on every run, and a database that already exists keeps the old one, so the Api could not connect.
//  3. A pinned PostgreSQL major version. A data folder written by one major version will not start under another.
//  4. A fixed host port (54320) and container name (homey-postgres), so the tools in local-tool.ps1 and the backup job can find it.
// Stopping the AppHost stops the container but never touches the volume. `docker volume rm homey-postgres-data` is the only thing
// that deletes the data.
var postgresPassword = builder.AddParameter("homey-db-password", secret: true);
var postgres = builder.AddPostgres("postgres", password: postgresPassword, port: 54320)
    .WithImageTag("18")
    .WithContainerName("homey-postgres")
    .WithDataVolume("homey-postgres-data");
var db = postgres.AddDatabase("homey");

// Settings that are passed through from the environment, user secrets or .env when they are set (never when empty, so a missing
// value cannot blank out a default). Secrets are never written to a file by the AppHost.
IResourceBuilder<T> PassThrough<T>(IResourceBuilder<T> resource, params string[] keys) where T : IResourceWithEnvironment
{
    foreach (var key in keys)
        if (builder.Configuration[key] is { Length: > 0 } value) resource = resource.WithEnvironment(key.Replace(":", "__"), value);
    return resource;
}

// Api: internal. Local development only: no service key, and it applies the migrations to the local database when it starts. It is
// the ONLY service that does (two at once race each other on a new database and one crashes), so Sync waits until the Api is healthy.
// The OneHome link is passed through (from the environment or user secrets) for the Refresh button.
var api = builder.AddDotnetProject("api", "../Homey.Api/Homey.Api.csproj")
    .WithReference(db).WaitFor(db)
    .WithHttpHealthCheck("/health")
    .WithEnvironment("Database__MigrateOnStart", "true")
    .WithEnvironment("OneHome__MagicLink", builder.Configuration["OneHome:MagicLink"] ?? "");

// Sync: leaves migrations to the Api, and does not call OneHome at startup (Sync__RunMissedOnStartup=false). It does
// run its daily 07:00 sync, backup and digest if the laptop is awake and the AppHost is running. Run one on purpose with:
//   .\local-tool.ps1 sync --once
// The magic link is passed through from the environment or user secrets (OneHome:MagicLink); it is never written to a file.
// Backups (Backup:*) and the digest (Digest:*) are off or file-only unless you set them in .env; see docs/local-aspire.md.
// The database is a container, so the backup runs pg_dump inside it (no PostgreSQL client tools needed on the laptop).
var sync = builder.AddDotnetProject("sync", "../Homey.Sync/Homey.Sync.csproj")
    .WithReference(db).WithReference(api).WaitFor(api)
    .WithEnvironment("Database__MigrateOnStart", "false")
    .WithEnvironment("Sync__RunMissedOnStartup", "false")
    .WithEnvironment("Backup__DockerContainer", "homey-postgres")
    .WithEnvironment("OneHome__MagicLink", builder.Configuration["OneHome:MagicLink"] ?? "");
PassThrough(sync,
    "Backup:Enabled", "Backup:Store", "Backup:Folder", "Backup:Passphrase", "Backup:KeepDays", "Backup:MinKeep",
    "Backup:Graph:ClientId", "Backup:Graph:TokenFile",
    "Digest:Enabled", "Digest:Channels:0", "Digest:Channels:1", "Digest:OutputFolder", "Digest:BackupRequired",
    "Digest:Smtp:Host", "Digest:Smtp:Port", "Digest:Smtp:User", "Digest:Smtp:From", "Digest:Smtp:To", "Digest:Smtp:Password");

// Web: the pages people use. Local development sign-in (pick a person, no password) is available because this runs in Development;
// it exists only on this laptop and never in production. Google sign-in is passed through from the environment or user secrets
// (Authentication:Google:ClientId / ClientSecret) when you have them; with neither set, only the local sign-in is offered.
builder.AddDotnetProject("web", "../Homey.Web/Homey.Web.csproj")
    .WithReference(api).WaitFor(api).WithExternalHttpEndpoints()
    .WithEnvironment("Authentication__Google__ClientId", builder.Configuration["Authentication:Google:ClientId"] ?? "")
    .WithEnvironment("Authentication__Google__ClientSecret", builder.Configuration["Authentication:Google:ClientSecret"] ?? "");

builder.Build().Run();
