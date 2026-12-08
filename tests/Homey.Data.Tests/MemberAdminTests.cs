using Homey.Admin;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Data.Tests;

public class EmailRulesTests
{
    [Theory]
    [InlineData("mike@example.com", "mike@example.com")]
    [InlineData("  Mike@Example.COM ", "mike@example.com")]
    [InlineData("first.last+tag@sub.example.co", "first.last+tag@sub.example.co")]
    public void Valid_addresses_are_trimmed_and_lower_cased(string input, string expected) =>
        Assert.Equal(expected, MemberAdmin.NormalizeEmail(input));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonsense")]
    [InlineData("a@b")]
    [InlineData("a b@example.com")]
    [InlineData("@example.com")]
    [InlineData("a@@example.com")]
    [InlineData("Mike <mike@example.com>")]
    [InlineData("a@example.com, b@example.com")]
    [InlineData("%@example.com")]
    public void Anything_that_is_not_a_single_plain_address_is_refused(string input) =>
        Assert.Throws<AdminException>(() => MemberAdmin.NormalizeEmail(input));

    [Fact]
    public void A_very_long_address_is_refused() =>
        Assert.Throws<AdminException>(() => MemberAdmin.NormalizeEmail(new string('a', 250) + "@example.com"));

    [Theory]
    [InlineData("mike@example.com", "m***@example.com")]
    [InlineData(null, "(no sign-in)")]
    [InlineData("", "(no sign-in)")]
    public void Addresses_are_masked_unless_you_ask_to_see_them(string? email, string expected) =>
        Assert.Equal(expected, MemberAdmin.Show(email, reveal: false));

    [Fact]
    public void Revealing_shows_the_whole_address() =>
        Assert.Equal("mike@example.com", MemberAdmin.Show("mike@example.com", reveal: true));
}

[Collection("postgres")]
public class MemberAdminTests(PostgresFixture pg)
{
    private async Task<(HomeyDbContext Db, MemberAdmin Admin)> StartAsync()
    {
        var db = await pg.NewContextAsync();
        return (db, new MemberAdmin(db));
    }

    [Fact]
    public async Task Adding_the_first_person_creates_the_search_profile()
    {
        var (db, admin) = await StartAsync();
        var member = await admin.AddAsync("Mike", "Mike@Example.com", MemberRole.Buyer);
        Assert.Equal(("Mike", "mike@example.com", MemberRole.Buyer), (member.DisplayName, member.Email, member.Role));
        Assert.Equal(1, await db.SearchProfiles.CountAsync());
    }

    [Fact]
    public async Task A_second_person_joins_the_same_search()
    {
        var (db, admin) = await StartAsync();
        var first = await admin.AddAsync("Mike", "mike@example.com", MemberRole.Buyer);
        var second = await admin.AddAsync("Partner", "partner@example.com", MemberRole.Buyer);
        Assert.Equal(first.SearchProfileId, second.SearchProfileId);
        Assert.Equal(1, await db.SearchProfiles.CountAsync());
    }

    [Fact]
    public async Task An_email_already_on_the_list_is_refused_whatever_the_capitalization()
    {
        var (_, admin) = await StartAsync();
        await admin.AddAsync("Mike", "mike@example.com", MemberRole.Buyer);
        var ex = await Assert.ThrowsAsync<AdminException>(() => admin.AddAsync("Other", "MIKE@example.com", MemberRole.Buyer));
        Assert.Contains("already", ex.Message);
    }

    [Fact]
    public async Task A_blank_name_is_refused()
    {
        var (_, admin) = await StartAsync();
        await Assert.ThrowsAsync<AdminException>(() => admin.AddAsync("  ", "a@example.com", MemberRole.Buyer));
    }

    [Fact]
    public async Task An_imported_buyer_with_no_email_can_be_given_one_by_name_or_by_id()
    {
        var (db, admin) = await StartAsync();
        var profile = new SearchProfile { Name = "Home search" };
        db.SearchProfiles.Add(profile);
        await db.SaveChangesAsync();
        var imported = new Member { SearchProfileId = profile.Id, DisplayName = "Mike", Role = MemberRole.Buyer };
        db.Members.Add(imported);
        await db.SaveChangesAsync();

        var set = await admin.SetEmailAsync("mike", "Mike@Example.com");
        Assert.Equal("mike@example.com", set.Email);

        var cleared = await admin.ClearEmailAsync(imported.Id.ToString());
        Assert.Null(cleared.Email);
        await using var fresh = PostgresFixture.CreateContext(db.Database.GetConnectionString()!);
        Assert.Null((await fresh.Members.SingleAsync()).Email);
    }

    [Fact]
    public async Task A_name_that_matches_nobody_or_two_people_is_refused()
    {
        var (_, admin) = await StartAsync();
        await admin.AddAsync("Sam", "sam1@example.com", MemberRole.Buyer);
        await admin.AddAsync("Sam", "sam2@example.com", MemberRole.Buyer);
        var many = await Assert.ThrowsAsync<AdminException>(() => admin.SetEmailAsync("sam", "x@example.com"));
        Assert.Contains("More than one", many.Message);
        var none = await Assert.ThrowsAsync<AdminException>(() => admin.SetEmailAsync("nobody", "x@example.com"));
        Assert.Contains("No one", none.Message);
    }

    [Fact]
    public async Task Setting_an_email_that_belongs_to_someone_else_is_refused()
    {
        var (_, admin) = await StartAsync();
        await admin.AddAsync("A", "a@example.com", MemberRole.Buyer);
        await admin.AddAsync("B", "b@example.com", MemberRole.Buyer);
        await Assert.ThrowsAsync<AdminException>(() => admin.SetEmailAsync("B", "a@example.com"));
    }

    [Fact]
    public async Task Setting_your_own_email_again_is_fine()
    {
        var (_, admin) = await StartAsync();
        await admin.AddAsync("A", "a@example.com", MemberRole.Buyer);
        var again = await admin.SetEmailAsync("A", "A@Example.com");
        Assert.Equal("a@example.com", again.Email);
    }

    [Fact]
    public async Task The_list_masks_addresses_by_default_and_shows_roles()
    {
        var (_, admin) = await StartAsync();
        await admin.AddAsync("Mike", "mike@example.com", MemberRole.Buyer);
        await admin.AddAsync("No login", "agent@example.com", MemberRole.Agent);
        await admin.ClearEmailAsync("No login");

        var lines = await admin.ListAsync(reveal: false);
        Assert.Contains(lines, l => l.Contains("Mike") && l.Contains("buyer") && l.Contains("m***@example.com") && !l.Contains("mike@example.com"));
        Assert.Contains(lines, l => l.Contains("No login") && l.Contains("agent") && l.Contains("(no sign-in)"));
        Assert.Contains((await admin.ListAsync(reveal: true)), l => l.Contains("mike@example.com"));
    }
}
