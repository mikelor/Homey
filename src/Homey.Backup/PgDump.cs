using System.Diagnostics;
using Npgsql;

namespace Homey.Backup;

public sealed record ProcessResult(int ExitCode, byte[] Output, string Error);

/// <summary>Runs a program and returns its output. A seam so the dump logic is tested without a real pg_dump.</summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct = default);
}

public sealed class SystemProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct = default)
    {
        var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);   // never joined into one string, so nothing is re-parsed by a shell
        foreach (var (key, value) in environment) info.Environment[key] = value;

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {file}.");
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeout);
        try
        {
            using var output = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(output, timeoutSource.Token);
            var error = process.StandardError.ReadToEndAsync(timeoutSource.Token);
            await process.WaitForExitAsync(timeoutSource.Token);
            await copy;
            return new ProcessResult(process.ExitCode, output.ToArray(), await error);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception killError) when (killError is InvalidOperationException or System.ComponentModel.Win32Exception) { } // it may have just exited
            throw new TimeoutException($"{Path.GetFileName(file)} did not finish within {timeout.TotalMinutes:0} minutes.");
        }
    }
}

/// <summary>Dumps the database with pg_dump in PostgreSQL's custom format (compressed, restorable with pg_restore).</summary>
/// <remarks>
/// With <paramref name="dockerContainer"/> set, pg_dump runs inside that container (<c>docker exec</c>) instead of on this machine, so
/// a PC without the PostgreSQL client tools can still back up its local database, with exactly the server's own pg_dump version.
/// </remarks>
public sealed class PgDumpSource(string connectionString, string pgDumpPath, IProcessRunner runner, TimeSpan? timeout = null, string? dockerContainer = null) : IDumpSource
{
    /// <summary>
    /// The <c>docker exec</c> command line. Inside the container the server is on its own port 5432, so the host and port from the
    /// connection string (which describe the way in from outside) are not used. The password is passed as <c>-e PGPASSWORD</c> with no
    /// value, which makes docker read it from its own environment: it is never on a command line.
    /// </summary>
    public static IReadOnlyList<string> DockerArguments(string connectionString, string container)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        return
        [
            "exec", "-e", "PGPASSWORD", "-e", "PGCONNECT_TIMEOUT", container,
            "pg_dump", "--format=custom", "--compress=6", "--no-owner", "--no-privileges",
            "--host", "localhost", "--port", "5432", "--username", b.Username ?? "postgres", "--dbname", b.Database ?? "postgres",
        ];
    }

    /// <summary>The command line for pg_dump. The password is NOT in it; it travels in the environment (see <see cref="Environment"/>).</summary>
    public static IReadOnlyList<string> Arguments(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        return
        [
            "--format=custom", "--compress=6", "--no-owner", "--no-privileges",
            "--host", b.Host ?? "localhost", "--port", b.Port.ToString(), "--username", b.Username ?? "postgres", "--dbname", b.Database ?? "postgres",
        ];
    }

    public static IReadOnlyDictionary<string, string> Environment(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        var env = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(b.Password)) env["PGPASSWORD"] = b.Password;
        env["PGSSLMODE"] = b.SslMode switch
        {
            SslMode.Disable => "disable",
            SslMode.Allow => "allow",
            SslMode.Require => "require",
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            _ => "prefer",
        };
        env["PGCONNECT_TIMEOUT"] = "30";
        return env;
    }

    public async Task<byte[]> DumpAsync(CancellationToken ct = default)
    {
        ProcessResult result;
        try
        {
            result = string.IsNullOrWhiteSpace(dockerContainer)
                ? await runner.RunAsync(pgDumpPath, Arguments(connectionString), Environment(connectionString), timeout ?? TimeSpan.FromMinutes(10), ct)
                : await runner.RunAsync("docker", DockerArguments(connectionString, dockerContainer), Environment(connectionString), timeout ?? TimeSpan.FromMinutes(10), ct);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(dockerContainer)
                ? $"Could not run '{pgDumpPath}'. Is the PostgreSQL client installed?"
                : "Could not run 'docker'. Is Docker running?");
        }
        if (result.ExitCode != 0)
        {
            var why = result.Error.Trim();
            throw new InvalidOperationException($"pg_dump exited with code {result.ExitCode}: {(why.Length > 300 ? why[..300] : why)}");
        }
        return result.Output;
    }
}
