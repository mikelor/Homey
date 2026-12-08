using Homey.Digest;

namespace Homey.Sync;

/// <summary>Runs the digest in its own DI scope after a sync.</summary>
public sealed class ScopedDigestJob(IServiceScopeFactory scopes) : IDigestJob
{
    public async Task<string> RunAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<DigestService>().RunAsync(preview: false, ct);
        return result.Outcome switch
        {
            DigestOutcome.Sent => $"sent \"{result.Report!.Subject}\"",
            DigestOutcome.Failed => $"delivery failed: {result.Message}",
            DigestOutcome.NothingToSend => "nothing to report",
            DigestOutcome.Disabled => "disabled",
            _ => result.Outcome.ToString(),
        };
    }
}
