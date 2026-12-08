using System.Text;
using Homey.Backup;

namespace Homey.Backup.Tests;

public class PgDumpTests
{
    private const string Cs = "Host=db.internal;Port=5433;Database=homey;Username=homey;Password='p@ss;w0rd!';SSL Mode=Disable";

    private sealed class FakeRunner(Func<ProcessResult> result) : IProcessRunner
    {
        public string? File { get; private set; }
        public IReadOnlyList<string>? Args { get; private set; }
        public IReadOnlyDictionary<string, string>? Env { get; private set; }
        public TimeSpan Timeout { get; private set; }
        public Exception? Throw { get; set; }

        public Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct = default)
        {
            (File, Args, Env, Timeout) = (file, arguments, environment, timeout);
            if (Throw is not null) throw Throw;
            return Task.FromResult(result());
        }
    }

    [Fact]
    public void The_command_line_has_the_connection_details_but_never_the_password()
    {
        var args = PgDumpSource.Arguments(Cs);
        Assert.Equal(["--format=custom", "--compress=6", "--no-owner", "--no-privileges", "--host", "db.internal", "--port", "5433", "--username", "homey", "--dbname", "homey"], args);
        Assert.DoesNotContain(args, a => a.Contains("p@ss") || a.Contains("w0rd"));
    }

    [Fact]
    public void The_password_travels_in_the_environment_exactly_as_typed()
    {
        var env = PgDumpSource.Environment(Cs);
        Assert.Equal("p@ss;w0rd!", env["PGPASSWORD"]);
        Assert.Equal("disable", env["PGSSLMODE"]);
    }

    [Theory]
    [InlineData("SSL Mode=Require", "require")]
    [InlineData("SSL Mode=VerifyFull", "verify-full")]
    [InlineData("SSL Mode=Prefer", "prefer")]
    public void The_ssl_mode_is_passed_on(string setting, string expected) =>
        Assert.Equal(expected, PgDumpSource.Environment($"Host=h;Database=d;Username=u;Password=p;{setting}")["PGSSLMODE"]);

    [Fact]
    public void No_password_means_no_password_variable()
    {
        Assert.DoesNotContain("PGPASSWORD", PgDumpSource.Environment("Host=h;Database=d;Username=u").Keys);
    }

    [Fact]
    public async Task A_successful_dump_returns_the_bytes_and_runs_the_configured_program()
    {
        var runner = new FakeRunner(() => new ProcessResult(0, [1, 2, 3], ""));
        var bytes = await new PgDumpSource(Cs, "/usr/bin/pg_dump", runner).DumpAsync();
        Assert.Equal([1, 2, 3], bytes);
        Assert.Equal("/usr/bin/pg_dump", runner.File);
        Assert.Equal(TimeSpan.FromMinutes(10), runner.Timeout);
    }

    [Fact]
    public async Task A_failing_pg_dump_reports_why_without_the_password()
    {
        var runner = new FakeRunner(() => new ProcessResult(1, [], "pg_dump: error: connection to server at \"db.internal\" failed: FATAL: password authentication failed for user \"homey\""));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new PgDumpSource(Cs, "pg_dump", runner).DumpAsync());
        Assert.Contains("exited with code 1", ex.Message);
        Assert.Contains("authentication failed", ex.Message);
        Assert.DoesNotContain("w0rd", ex.Message);
    }

    [Fact]
    public async Task A_very_long_error_is_cut_short()
    {
        var runner = new FakeRunner(() => new ProcessResult(2, [], new string('x', 5000)));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new PgDumpSource(Cs, "pg_dump", runner).DumpAsync());
        Assert.True(ex.Message.Length < 400);
    }

    [Fact]
    public void The_docker_command_runs_pg_dump_inside_the_container_without_the_password_on_the_command_line()
    {
        var args = PgDumpSource.DockerArguments(Cs, "homey-postgres");
        Assert.Equal(["exec", "-e", "PGPASSWORD", "-e", "PGCONNECT_TIMEOUT", "homey-postgres", "pg_dump", "--format=custom", "--compress=6", "--no-owner", "--no-privileges",
            "--host", "localhost", "--port", "5432", "--username", "homey", "--dbname", "homey"], args);
        Assert.DoesNotContain(args, a => a.Contains("p@ss") || a.Contains("w0rd") || a.Contains("5433") || a.Contains("db.internal"));
    }

    [Fact]
    public async Task With_a_container_set_the_dump_runs_through_docker_and_the_password_stays_in_the_environment()
    {
        var runner = new FakeRunner(() => new ProcessResult(0, [9, 9], ""));
        var bytes = await new PgDumpSource(Cs, "pg_dump", runner, dockerContainer: "homey-postgres").DumpAsync();
        Assert.Equal([9, 9], bytes);
        Assert.Equal("docker", runner.File);
        Assert.Contains("homey-postgres", runner.Args!);
        Assert.Equal("p@ss;w0rd!", runner.Env!["PGPASSWORD"]);
    }

    [Fact]
    public async Task A_missing_docker_says_to_start_docker()
    {
        var runner = new FakeRunner(() => throw new InvalidOperationException()) { Throw = new System.ComponentModel.Win32Exception("not found") };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new PgDumpSource(Cs, "pg_dump", runner, dockerContainer: "homey-postgres").DumpAsync());
        Assert.Contains("Is Docker running", ex.Message);
    }

    [Fact]
    public async Task A_missing_program_says_to_install_the_client()
    {
        var runner = new FakeRunner(() => throw new InvalidOperationException()) { Throw = new System.ComponentModel.Win32Exception("not found") };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new PgDumpSource(Cs, "pg_dump", runner).DumpAsync());
        Assert.Contains("PostgreSQL client", ex.Message);
    }

    [Fact]
    public async Task The_real_runner_passes_arguments_and_environment_and_returns_the_output_and_exit_code()
    {
        // Uses the dotnet executable that is running these tests, so it works on any machine.
        var dotnet = Environment.ProcessPath!;
        var result = await new SystemProcessRunner().RunAsync(dotnet, ["--version"], new Dictionary<string, string> { ["HOMEY_TEST"] = "1" }, TimeSpan.FromSeconds(30));
        Assert.Equal(0, result.ExitCode);
        Assert.Matches(@"^\d+\.\d+", Encoding.UTF8.GetString(result.Output).Trim());
    }

    [Fact]
    public async Task The_real_runner_gives_up_on_a_program_that_runs_too_long_and_stops_it()
    {
        // A program that genuinely sleeps for thirty seconds, so the half-second limit is what ends it.
        var (file, args) = OperatingSystem.IsWindows() ? ("ping", new[] { "-n", "30", "127.0.0.1" }) : ("sleep", new[] { "30" });
        var started = DateTime.UtcNow;
        await Assert.ThrowsAsync<TimeoutException>(() => new SystemProcessRunner().RunAsync(file, args, new Dictionary<string, string>(), TimeSpan.FromMilliseconds(500)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10), "it should have been stopped, not waited for");
    }
}
