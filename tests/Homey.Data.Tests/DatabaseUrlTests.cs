using Homey.Data;
using Npgsql;

namespace Homey.Data.Tests;

public class DatabaseUrlTests
{
    [Fact]
    public void A_fly_style_url_becomes_a_connection_string()
    {
        var cs = DatabaseUrl.ToConnectionString("postgres://homey:s3cret@homey-db.flycast:5432/homey?sslmode=disable");
        var b = new NpgsqlConnectionStringBuilder(cs);
        Assert.Equal(("homey-db.flycast", 5432, "homey", "s3cret", "homey", SslMode.Disable), (b.Host, b.Port, b.Username, b.Password, b.Database, b.SslMode));
    }

    [Fact]
    public void Special_characters_in_the_password_are_decoded()
    {
        var cs = DatabaseUrl.ToConnectionString("postgres://user:p%40ss%3Aw%2Frd%21@db.internal:5433/app");
        Assert.Equal("p@ss:w/rd!", new NpgsqlConnectionStringBuilder(cs).Password);
    }

    [Fact]
    public void The_port_defaults_to_5432_and_postgresql_is_accepted_too()
    {
        var b = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgresql://u:p@db.internal/app"));
        Assert.Equal((5432, "app"), (b.Port, b.Database));
    }

    [Fact]
    public void A_url_with_no_password_still_works()
    {
        var b = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgres://trusted@db.internal/app"));
        Assert.Equal(("trusted", null), (b.Username, string.IsNullOrEmpty(b.Password) ? null : b.Password));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("mysql://u:p@db/app")]
    [InlineData("http://u:p@db/app")]
    [InlineData("postgres://u:p@db")]
    [InlineData("postgres://u:p@db/")]
    [InlineData("Host=localhost;Database=x")]
    public void Anything_that_is_not_a_usable_postgres_url_is_null_never_an_exception(string? text) =>
        Assert.Null(DatabaseUrl.ToConnectionString(text));

    [Fact]
    public void An_explicit_connection_string_beats_the_url()
    {
        var explicitCs = "Host=localhost;Database=mine;Username=u;Password=p";
        Assert.Equal(explicitCs, DatabaseUrl.Resolve(explicitCs, "postgres://x:y@fly/app"));
    }

    [Fact]
    public void The_url_is_used_when_there_is_no_explicit_string()
    {
        var cs = DatabaseUrl.Resolve("", "postgres://x:y@fly.internal/app");
        Assert.Equal("fly.internal", new NpgsqlConnectionStringBuilder(cs).Host);
        Assert.Null(DatabaseUrl.Resolve(null, null));
    }
}
