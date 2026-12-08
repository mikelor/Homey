using System.Net.Mail;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Admin;

/// <summary>A mistake the person at the keyboard can fix: bad input, duplicate, nobody by that name.</summary>
public sealed class AdminException(string message) : Exception(message);

/// <summary>
/// Manages who may sign in. A buyer's email is the allow-list: only a buyer with a Google email on file can get in.
/// Emails are stored trimmed and lower-case, and the database refuses anything else.
/// </summary>
public sealed class MemberAdmin(HomeyDbContext db)
{
    public async Task<IReadOnlyList<string>> ListAsync(bool reveal, CancellationToken ct = default)
    {
        var members = await db.Members.OrderBy(m => m.Id).ToListAsync(ct);
        return members.Select(m => $"{m.Id,3}  {m.DisplayName,-24} {Role(m.Role),-6} {Show(m.Email, reveal)}").ToList();
    }

    public async Task<Member> AddAsync(string name, string email, MemberRole role, CancellationToken ct = default)
    {
        var cleanName = name?.Trim() ?? "";
        if (cleanName.Length == 0) throw new AdminException("A name is required.");
        if (cleanName.Length > 100) throw new AdminException("A name can be up to 100 characters.");
        var normalized = NormalizeEmail(email);
        await RequireFreeAsync(normalized, exceptMemberId: null, ct);

        var profile = await db.SearchProfiles.OrderBy(p => p.Id).FirstOrDefaultAsync(ct);
        if (profile is null)
        {
            profile = new SearchProfile { Name = "Home search" };
            db.SearchProfiles.Add(profile);
            await db.SaveChangesAsync(ct);
        }
        var member = new Member { SearchProfileId = profile.Id, DisplayName = cleanName, Role = role, Email = normalized };
        db.Members.Add(member);
        await db.SaveChangesAsync(ct);
        return member;
    }

    public async Task<Member> SetEmailAsync(string idOrName, string email, CancellationToken ct = default)
    {
        var member = await FindAsync(idOrName, ct);
        var normalized = NormalizeEmail(email);
        await RequireFreeAsync(normalized, member.Id, ct);
        member.Email = normalized;
        await db.SaveChangesAsync(ct);
        return member;
    }

    /// <summary>Removes someone's ability to sign in without deleting them or anything they rated.</summary>
    public async Task<Member> ClearEmailAsync(string idOrName, CancellationToken ct = default)
    {
        var member = await FindAsync(idOrName, ct);
        member.Email = null;
        await db.SaveChangesAsync(ct);
        return member;
    }

    private async Task<Member> FindAsync(string idOrName, CancellationToken ct)
    {
        var key = idOrName?.Trim() ?? "";
        if (int.TryParse(key, out var id))
            return await db.Members.FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw new AdminException($"No one has id {id}.");

        var matches = await db.Members.Where(m => m.DisplayName.ToLower() == key.ToLower()).ToListAsync(ct);
        return matches.Count switch
        {
            0 => throw new AdminException($"No one is called '{key}'. Use the id from the list."),
            1 => matches[0],
            _ => throw new AdminException($"More than one person is called '{key}'. Use the id from the list."),
        };
    }

    private async Task RequireFreeAsync(string normalizedEmail, int? exceptMemberId, CancellationToken ct)
    {
        if (await db.Members.AnyAsync(m => m.Email == normalizedEmail && m.Id != exceptMemberId, ct))
            throw new AdminException("That email is already on the list for someone else.");
    }

    /// <summary>One plain address, no display name, no list, no spaces. Returned lower-case.</summary>
    public static string NormalizeEmail(string? email)
    {
        var text = email?.Trim() ?? "";
        if (text.Length == 0) throw new AdminException("An email address is required.");
        if (text.Length > 254) throw new AdminException("That email address is too long.");
        if (text.Any(char.IsWhiteSpace) || text.Contains(',') || text.Contains(';') || text.Contains('<') || text.Contains('%') || text.Contains('*'))
            throw new AdminException("That is not a plain email address.");
        try
        {
            var parsed = new MailAddress(text);
            var host = parsed.Host;
            if (parsed.Address != text || !host.Contains('.') || host.StartsWith('.') || host.EndsWith('.') || text.Count(c => c == '@') != 1)
                throw new AdminException("That is not a plain email address.");
        }
        catch (FormatException)
        {
            throw new AdminException("That is not a plain email address.");
        }
        return text.ToLowerInvariant();
    }

    public static string Show(string? email, bool reveal)
    {
        if (string.IsNullOrWhiteSpace(email)) return "(no sign-in)";
        if (reveal) return email;
        var at = email.IndexOf('@');
        return at < 1 ? "***" : email[0] + "***" + email[at..];
    }

    private static string Role(MemberRole role) => role == MemberRole.Buyer ? "buyer" : "agent";
}
