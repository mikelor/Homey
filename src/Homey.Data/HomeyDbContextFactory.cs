using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Homey.Data;

public static class HomeyDb
{
    /// <summary>For dependency injection: <c>services.AddDbContext&lt;HomeyDbContext&gt;(o =&gt; HomeyDb.Configure(o, cs))</c>.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString) =>
        builder.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();

    public static DbContextOptionsBuilder<HomeyDbContext> Configure(DbContextOptionsBuilder<HomeyDbContext> builder, string connectionString) =>
        builder.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
}

/// <summary>Used only by the dotnet-ef tool to create migrations. Never connects when generating one.</summary>
public sealed class HomeyDbContextFactory : IDesignTimeDbContextFactory<HomeyDbContext>
{
    public HomeyDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("HOMEY_DESIGN_CONNECTION")
                 ?? "Host=localhost;Database=homey_design;Username=postgres;Password=design-time-only";
        return new HomeyDbContext(HomeyDb.Configure(new DbContextOptionsBuilder<HomeyDbContext>(), cs).Options);
    }
}
