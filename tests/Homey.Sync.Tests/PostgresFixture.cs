using Homey.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Homey.Sync.Tests;

/// <summary>One real Postgres container for the whole test run; every test gets its own migrated database.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17").Build();
    private int _count;

    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public async Task<string> NewDatabaseAsync()
    {
        // Every test database has its own pool of connections, and each pool keeps its idle ones for minutes. With many test databases that adds up past the
        // server's limit, so the idle ones of earlier tests are let go first (connections in use are never touched).
        NpgsqlConnection.ClearAllPools();
        var name = $"homey_test_{Interlocked.Increment(ref _count)}";
        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand($"create database {name}", admin);
            await cmd.ExecuteNonQueryAsync();
        }
        var cs = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ToString();
        await using var db = CreateContext(cs);
        await db.Database.MigrateAsync();
        return cs;
    }

    public static HomeyDbContext CreateContext(string connectionString) =>
        new(HomeyDb.Configure(new DbContextOptionsBuilder<HomeyDbContext>(), connectionString).Options);

    public async Task<HomeyDbContext> NewContextAsync() => CreateContext(await NewDatabaseAsync());
}

[CollectionDefinition("postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;
