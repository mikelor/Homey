using System.Security.Cryptography;
using System.Text;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>A failure with a status the caller can show: 400 bad input, 404 not found, 409 someone else changed it.</summary>
public sealed class HomeyApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class ApiOptions
{
    /// <summary>Shared secret between Homey.Web and Homey.Api. The Api is meant to be reachable only on the private network.</summary>
    public string ServiceKey { get; set; } = "";
}

/// <summary>
/// The Api is internal: the Web app signs the person in and calls it with the service key and the member id.
/// With no key configured it only runs in Development (local), and refuses everything otherwise.
/// </summary>
public sealed class ServiceKeyMiddleware(RequestDelegate next, ApiOptions options, IHostEnvironment env)
{
    public const string KeyHeader = "X-Homey-Key";
    public const string MemberHeader = "X-Homey-Member";

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/api")) { await next(context); return; }

        if (string.IsNullOrEmpty(options.ServiceKey))
        {
            if (!env.IsDevelopment())
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new ApiErrorDto("The Api has no service key configured, so it refuses requests outside local development."));
                return;
            }
        }
        else
        {
            var given = context.Request.Headers[KeyHeader].ToString();
            var ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(options.ServiceKey));
            if (!ok)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new ApiErrorDto("Missing or wrong service key."));
                return;
            }
        }
        await next(context);
    }
}

public static class MemberResolver
{
    /// <summary>The buyer making the request. In local Development with no header, the first buyer.</summary>
    public static async Task<Member> RequireBuyerAsync(HttpContext context, HomeyDbContext db, IHostEnvironment env, CancellationToken ct)
    {
        var header = context.Request.Headers[ServiceKeyMiddleware.MemberHeader].ToString();
        Member? member = null;
        if (int.TryParse(header, out var id))
            member = await db.Members.FirstOrDefaultAsync(m => m.Id == id && m.Role == MemberRole.Buyer, ct);
        else if (string.IsNullOrEmpty(header) && env.IsDevelopment())
            member = await db.Members.Where(m => m.Role == MemberRole.Buyer).OrderBy(m => m.Id).FirstOrDefaultAsync(ct);

        return member ?? throw new HomeyApiException(StatusCodes.Status401Unauthorized, "No buyer is signed in.");
    }
}
