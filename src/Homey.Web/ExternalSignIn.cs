using System.Security.Claims;
using Homey.Contracts;
using Homey.Web.Api;
using Microsoft.AspNetCore.Authentication;

namespace Homey.Web;

public sealed class GoogleSignInOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    /// <summary>Google sign-in is offered only when both the client id and the secret are set.</summary>
    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>Claim names used between the Google handler and our decision.</summary>
public static class ExternalClaims
{
    public const string EmailVerified = "urn:google:email_verified";
}

public sealed record ExternalSignInResult(MemberDto? Member, string? Reason)
{
    public bool Allowed => Member is not null;
}

/// <summary>Where the identity Google vouched for comes from. A seam so tests can supply one without talking to Google.</summary>
public interface IExternalIdentity
{
    Task<ClaimsPrincipal?> ReadAsync(HttpContext http);
}

/// <summary>The real thing: the temporary cookie the Google handler leaves after a successful sign-in at Google.</summary>
public sealed class CookieExternalIdentity : IExternalIdentity
{
    public async Task<ClaimsPrincipal?> ReadAsync(HttpContext http)
    {
        var result = await http.AuthenticateAsync(Auth.ExternalScheme);
        return result.Succeeded ? result.Principal : null;
    }
}

/// <summary>
/// Decides whether the person Google just vouched for may use Homey. Fails closed: a missing or unverified email, or an email
/// that is not on the allow-list (a buyer with that email in the database), is refused. Matching is exact; there are no
/// wildcards and no "anyone at this domain".
/// </summary>
public static class ExternalSignIn
{
    /// <summary>One message for every refusal, so the page never reveals which emails are on the list.</summary>
    public const string RefusalMessage = "That Google account is not allowed to use Homey. Ask the owner to add it.";

    public static async Task<ExternalSignInResult> DecideAsync(ClaimsPrincipal external, IHomeyApi api, CancellationToken ct = default)
    {
        var email = external.FindFirst(ClaimTypes.Email)?.Value?.Trim();
        if (string.IsNullOrEmpty(email)) return new ExternalSignInResult(null, "no email");

        var verified = external.FindFirst(ExternalClaims.EmailVerified)?.Value;
        if (!string.Equals(verified, "true", StringComparison.OrdinalIgnoreCase)) return new ExternalSignInResult(null, "email not verified");

        var member = await api.MemberByEmailAsync(email, ct);
        return member is null ? new ExternalSignInResult(null, "not on the list") : new ExternalSignInResult(member, null);
    }

    /// <summary>"mike@example.com" becomes "m***@example.com" for logs.</summary>
    public static string Mask(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "***";
        var at = email.IndexOf('@');
        return at < 1 ? "***" : email[0] + "***" + email[at..];
    }
}
