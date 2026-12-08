using System.Text;
using Homey.Digest;
using Microsoft.Extensions.Configuration;

namespace Homey.Digest.Tests;

public class OptionsTests
{
    private static DigestOptions Bind(string json)
    {
        var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();
        return config.GetSection("Digest").Get<DigestOptions>() ?? new DigestOptions();
    }

    [Fact]
    public void A_channel_list_in_configuration_is_not_doubled_by_the_default()
    {
        var o = Bind("""{ "Digest": { "Channels": [ "file" ] } }""");
        Assert.Equal(["file"], o.EffectiveChannels);
    }

    [Fact]
    public void Two_channels_stay_two()
    {
        var o = Bind("""{ "Digest": { "Channels": [ "file", "email" ] } }""");
        Assert.Equal(["file", "email"], o.EffectiveChannels);
    }

    [Fact]
    public void No_channels_configured_means_file()
    {
        Assert.Equal(["file"], new DigestOptions().EffectiveChannels);
        Assert.Equal(["file"], Bind("""{ "Digest": { "TopN": 3 } }""").EffectiveChannels);
    }

    [Fact]
    public void Channel_names_are_cleaned_up_and_deduplicated()
    {
        var o = new DigestOptions { Channels = [" File ", "FILE", "", "email"] };
        Assert.Equal(["file", "email"], o.EffectiveChannels);
    }

    [Fact]
    public void Thresholds_and_the_weekly_day_bind_from_configuration()
    {
        var o = Bind("""{ "Digest": { "TopN": 3, "LowRankFrom": 12, "WeeklyOn": "Friday", "MaxEventAgeDays": 7 } }""");
        Assert.Equal((3, 12, DayOfWeek.Friday, 7), (o.TopN, o.LowRankFrom, o.WeeklyOn, o.MaxEventAgeDays));
    }
}
