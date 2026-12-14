using Homey.Connectors.OneHome;

namespace Homey.Connectors.Tests;

public class ListingPhotosTests
{
    private static string Json(string media, string property = "{\"PublicRemarks\":\"Light & airy.\\nNew roof.\"}") =>
        "{\"data\":{\"listingDetail\":{\"id\":\"x\",\"property\":" + property + ",\"media\":" + media + "}}}";

    private static string Item(string order, string key, string url, string? caption = null, string type = "Photo") =>
        $"{{\"Order\":{order},\"MediaKey\":\"{key}\",\"MediaType\":\"{type}\",\"ShortDescription\":{(caption is null ? "null" : "\"" + caption + "\"")},\"Image\":{{\"Medium\":{{\"mediaUrl\":\"{url}\"}}}}}}";

    [Fact]
    public void Photos_come_back_in_their_listed_order_with_captions_and_the_description()
    {
        var set = OneHomeParser.ParseListingPhotos(Json($"[{Item("2", "b", "https://a.cotality.com/2", "Kitchen")},{Item("1", "a", "https://a.cotality.com/1", " Front ")},{Item("3", "c", "https://a.cotality.com/3")}]"));

        Assert.Equal(["a", "b", "c"], set.Photos.Select(p => p.Key));
        Assert.Equal(["Front", "Kitchen", null], set.Photos.Select(p => p.Caption));
        Assert.Equal("Light & airy.\nNew roof.", set.Description);
    }

    [Fact]
    public void Entries_without_a_link_and_videos_are_left_out()
    {
        var set = OneHomeParser.ParseListingPhotos(Json($"[{Item("1", "a", "")},{Item("2", "v", "https://a.cotality.com/v", type: "Video")},{{\"Order\":3,\"Image\":null}},{Item("4", "d", "https://a.cotality.com/4")}]"));

        Assert.Equal(["d"], set.Photos.Select(p => p.Key));
    }

    [Fact]
    public void No_media_and_no_remarks_is_an_empty_set()
    {
        var set = OneHomeParser.ParseListingPhotos(Json("null", "{\"PublicRemarks\":null}"));

        Assert.Empty(set.Photos);
        Assert.Null(set.Description);
    }

    [Fact]
    public void An_overlong_caption_is_cut()
    {
        var set = OneHomeParser.ParseListingPhotos(Json($"[{Item("1", "a", "https://a.cotality.com/1", new string('x', 500))}]"));

        Assert.Equal(200, set.Photos[0].Caption!.Length);
    }

    [Fact]
    public void The_query_asks_only_for_fields_the_live_schema_has()
    {
        Assert.Contains("PublicRemarks", OneHomeQueries.ListingPhotos);
        Assert.Contains("ShortDescription", OneHomeQueries.ListingPhotos);
        Assert.DoesNotContain("mutation", OneHomeQueries.ListingPhotos);
    }
}
