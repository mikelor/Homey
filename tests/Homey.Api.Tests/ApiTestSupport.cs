using System.Net.Http.Json;
using System.Text.Json;
using Homey.Connectors.OneHome;
using Availability = Homey.Data.Availability;
using FeeFrequency = Homey.Data.FeeFrequency;
using ChangeEvent = Homey.Data.ChangeEvent;
using ListingSnapshot = Homey.Data.ListingSnapshot;
using HoaFee = Homey.Data.HoaFee;
using Homey.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Homey.Api.Tests;

sealed class ApiFactory(string connectionString, string? serviceKey = null, string environment = "Development", IOneHomeClient? oneHome = null, Dictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:homey", connectionString);
        if (serviceKey is not null) builder.UseSetting("Api:ServiceKey", serviceKey);
        foreach (var (key, value) in settings ?? []) builder.UseSetting(key, value);
        if (oneHome is not null)
        {
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<IOneHomeClient>();
                s.AddScoped(_ => oneHome);
            });
        }
    }
}

static class Http
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Task<T?> GetAsync<T>(this HttpClient c, string url) => c.GetFromJsonAsync<T>(url, Json);

    public static Task<HttpResponseMessage> PutAsync<T>(this HttpClient c, string url, T body) => c.PutAsJsonAsync(url, body, Json);

    public static Task<HttpResponseMessage> PostAsync<T>(this HttpClient c, string url, T body) => c.PostAsJsonAsync(url, body, Json);

    public static async Task<string> ErrorAsync(this HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<Contracts.ApiErrorDto>(Json))?.Message ?? "";
}

/// <summary>Seeds a small household directly through the data layer.</summary>
sealed class Seeder(string connectionString)
{
    public HomeyDbContext Db() => PostgresFixture.CreateContext(connectionString);

    public int ProfileId { get; private set; }
    public int BuyerId { get; private set; }
    public Dictionary<string, int> Categories { get; } = [];
    public static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    public async Task<Seeder> HouseholdAsync(int buyers = 1)
    {
        await using var db = Db();
        var profile = new SearchProfile { Name = "Home search" };
        db.SearchProfiles.Add(profile);
        await db.SaveChangesAsync();
        ProfileId = profile.Id;
        for (var i = 0; i < buyers; i++)
        {
            var m = new Member { SearchProfileId = profile.Id, DisplayName = i == 0 ? "Mike" : "Partner", Role = MemberRole.Buyer };
            db.Members.Add(m);
            await db.SaveChangesAsync();
            if (i == 0) BuyerId = m.Id;
        }
        foreach (var (name, weight, order) in new[] { ("Kitchen", 1m, 0), ("Bathrooms", 1m, 1), ("Outside", 1m, 2), ("Location", 2m, 3) })
        {
            var c = new RatingCategory { SearchProfileId = profile.Id, Name = name, Weight = weight, SortOrder = order };
            db.RatingCategories.Add(c);
            await db.SaveChangesAsync();
            Categories[name] = c.Id;
        }
        return this;
    }

    public async Task<int> HomeAsync(string mls, string? nickname = "Nick", Stage? stage = Stage.NewCandidate, decimal? price = 500000m,
        int? rank = null, bool favorite = true, string street = "Fixture", string number = "100", Availability availability = Availability.Active)
    {
        await using var db = Db();
        var home = new Property { MlsNumber = mls, StreetNumber = number, StreetName = street, City = "Las Vegas", Beds = 3, Baths = 2, SquareFeet = 1800, YearBuilt = 2010, CreatedAt = Now.AddDays(-20) };
        db.Properties.Add(home);
        await db.SaveChangesAsync();
        if (stage is not null)
            db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = ProfileId, PropertyId = home.Id, Nickname = nickname, Stage = stage.Value, StageChangedAt = Now.AddDays(-5) });
        if (rank is not null)
            db.Assessments.Add(new Assessment { MemberId = BuyerId, PropertyId = home.Id, Rank = rank, UpdatedAt = Now.AddDays(-5) });
        db.SourceListings.Add(new SourceListing
        {
            PropertyId = home.Id, Source = ListingSource.OneHome, SourceKey = "k" + mls, IsFavorite = favorite, ListPrice = price, Availability = availability,
            FirstSeenAt = Now.AddDays(-20), LastSeenAt = Now, TaxAnnualAmount = 3000m,
        });
        await db.SaveChangesAsync();
        return home.Id;
    }

    public async Task FeeAsync(int propertyId, string name, decimal amount, FeeFrequency frequency, FeeSource source)
    {
        await using var db = Db();
        db.HoaFees.Add(new HoaFee { PropertyId = propertyId, Name = name, Amount = amount, Frequency = frequency, Source = source });
        await db.SaveChangesAsync();
    }

    public async Task EventAsync(int propertyId, ChangeEventKind kind, string? oldValue = null, string? newValue = null, TimeSpan? age = null)
    {
        await using var db = Db();
        db.ChangeEvents.Add(new ChangeEvent { PropertyId = propertyId, Kind = kind, OldValue = oldValue, NewValue = newValue, DetectedAt = Now - (age ?? TimeSpan.FromHours(2)) });
        await db.SaveChangesAsync();
    }

    public async Task AssumptionsAsync()
    {
        await using var db = Db();
        var profile = await db.SearchProfiles.SingleAsync(p => p.Id == ProfileId);
        profile.CostAssumptionsJson = Domain.CostAssumptions.ToJson(new Domain.CostAssumptions
        {
            InterestRate = 0.06m, TermYears = 30, DownPaymentPct = 0.20m, PropertyTaxRate = 0.006m, InsuranceAnnual = 1200m,
        });
        await db.SaveChangesAsync();
    }
}
