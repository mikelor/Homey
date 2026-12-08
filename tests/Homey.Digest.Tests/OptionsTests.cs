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

    [Fact]
    public void Smtp_settings_bind_from_the_same_keys_a_json_file_or_an_env_file_would_use()
    {
        // .env uses Digest__Smtp__To, which .NET reads as Digest:Smtp:To; a JSON file nests the same names.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Digest:Smtp:Host"] = "smtp.example.invalid",
            ["Digest:Smtp:Port"] = "587",
            ["Digest:Smtp:UseSsl"] = "true",
            ["Digest:Smtp:User"] = "sender@example.invalid",
            ["Digest:Smtp:Password"] = "app-password",
            ["Digest:Smtp:From"] = "sender@example.invalid",
            ["Digest:Smtp:To"] = "me@example.invalid",
        }).Build();
        var smtp = config.GetSection("Digest").Get<DigestOptions>()!.Smtp;
        Assert.Equal(("smtp.example.invalid", 587, true, "sender@example.invalid", "app-password", "sender@example.invalid", "me@example.invalid"),
            (smtp.Host, smtp.Port, smtp.UseSsl, smtp.User, smtp.Password, smtp.From, smtp.To));
    }

    [Fact]
    public void Nothing_is_missing_when_the_server_the_addresses_and_the_password_are_set()
    {
        var smtp = new SmtpOptions { Host = "h.invalid", From = "a@b.invalid", To = "c@d.invalid", User = "a@b.invalid", Password = "pw" };
        Assert.Empty(smtp.MissingSettings());
    }

    [Fact]
    public void Missing_settings_are_named_by_the_keys_to_set_and_never_include_values()
    {
        var smtp = new SmtpOptions { Host = "", From = "a@b.invalid", To = "", User = "a@b.invalid", Password = "" };
        var missing = smtp.MissingSettings();
        Assert.Equal(["Digest:Smtp:Host", "Digest:Smtp:To", "Digest:Smtp:Password"], missing);
        Assert.DoesNotContain(missing, m => m.Contains("a@b.invalid"));
    }

    [Fact]
    public void A_server_that_needs_no_login_does_not_need_a_password()
    {
        var smtp = new SmtpOptions { Host = "relay.invalid", From = "a@b.invalid", To = "c@d.invalid", User = null, Password = null };
        Assert.Empty(smtp.MissingSettings());
    }

    [Theory]
    [InlineData("mike@example.invalid", "m***@example.invalid")]
    [InlineData("a@example.invalid", "a***@example.invalid")]
    [InlineData("nonsense", "***")]
    [InlineData("", "***")]
    public void Addresses_are_masked_before_they_are_shown_on_screen_or_in_logs(string address, string masked) =>
        Assert.Equal(masked, SmtpOptions.Mask(address));

    [Fact]
    public void The_test_message_says_plainly_that_it_is_a_test_and_carries_nothing_private()
    {
        var m = DigestMessages.Test(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero));
        Assert.Equal("Homey test message", m.Subject);
        Assert.Contains("test", m.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("email delivery works", m.Text);
        Assert.Contains("test", m.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MLS", m.Text);
    }
}

