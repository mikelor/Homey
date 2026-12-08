var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres").WithDataVolume();
var db = postgres.AddDatabase("homey");

var api = builder.AddDotnetProject("api", "../Homey.Api/Homey.Api.csproj")
    .WithReference(db).WaitFor(db);
builder.AddDotnetProject("sync", "../Homey.Sync/Homey.Sync.csproj")
    .WithReference(db).WithReference(api).WaitFor(db);
builder.AddDotnetProject("web", "../Homey.Web/Homey.Web.csproj")
    .WithReference(api).WithExternalHttpEndpoints();

builder.Build().Run();
