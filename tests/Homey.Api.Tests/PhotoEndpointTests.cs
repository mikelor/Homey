using System.Net;
using System.Net.Http.Json;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class PhotoEndpointTests(PostgresFixture pg)
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client, int WithPhoto, int WithoutPhoto)> StartAsync()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var factory = new ApiFactory(cs);
        await using var db = seed.Db();
        var profile = await db.SearchProfiles.FirstAsync();
        var a = new Property { MlsNumber = "1001", StreetNumber = "1", StreetName = "Has Photo St", CreatedAt = DateTimeOffset.UtcNow };
        var b = new Property { MlsNumber = "1002", StreetNumber = "2", StreetName = "No Photo St", CreatedAt = DateTimeOffset.UtcNow };
        db.Properties.AddRange(a, b);
        await db.SaveChangesAsync();
        db.HouseholdProperties.AddRange(
            new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = a.Id, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow },
            new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = b.Id, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow });
        db.PropertyPhotos.Add(new PropertyPhoto { PropertyId = a.Id, MediaKey = "k1", ContentType = "image/jpeg", Bytes = Jpeg, FetchedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return (seed, factory, factory.CreateClient(), a.Id, b.Id);
    }

    [Fact]
    public async Task The_saved_photo_is_returned_as_the_image_it_is()
    {
        var (_, factory, client, withPhoto, _) = await StartAsync();
        using var _f = factory;

        var r = await client.GetAsync($"/api/homes/{withPhoto}/photo");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/jpeg", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Jpeg, await r.Content.ReadAsByteArrayAsync());
        Assert.NotNull(r.Headers.ETag);
    }

    [Fact]
    public async Task A_home_without_a_photo_is_not_found()
    {
        var (_, factory, client, _, without) = await StartAsync();
        using var _f = factory;

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/homes/{without}/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/homes/999999/photo")).StatusCode);
    }

    [Fact]
    public async Task The_home_list_and_home_page_say_which_homes_have_a_photo_without_carrying_it()
    {
        var (_, factory, client, withPhoto, without) = await StartAsync();
        using var _f = factory;

        var list = (await client.GetFromJsonAsync<HomeListDto>("/api/homes?view=all", Http.Json))!;
        Assert.True(list.Homes.Single(h => h.Id == withPhoto).HasPhoto);
        Assert.False(list.Homes.Single(h => h.Id == without).HasPhoto);

        var detail = (await client.GetFromJsonAsync<HomeDetailDto>($"/api/homes/{withPhoto}", Http.Json))!;
        Assert.True(detail.HasPhoto);
    }
}
