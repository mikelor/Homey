using Homey.Data;
using Homey.Digest;

namespace Homey.Digest.Tests;

public class RelistTextTests
{
    [Theory]
    [InlineData("2811534|withdrawn|99", "Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days")]
    [InlineData("2811534|closed|1", "Relisted under MLS 2839324; the old listing, MLS 2811534, was sold after 1 day")]
    [InlineData("2811534|expired|", "Relisted under MLS 2839324; the old listing, MLS 2811534, was expired")]
    [InlineData("2811534|canceled|40", "Relisted under MLS 2839324; the old listing, MLS 2811534, was canceled after 40 days")]
    [InlineData("2811534|ended|7", "Relisted under MLS 2839324; the old listing, MLS 2811534, was taken off the market after 7 days")]
    [InlineData("2811534", "Relisted under MLS 2839324; the old listing, MLS 2811534, was taken off the market")]
    [InlineData(null, "Relisted under MLS 2839324; the old listing, MLS , was taken off the market")]
    public void A_relist_event_says_the_new_mls_the_old_one_and_how_it_ended(string? oldValue, string expected) =>
        Assert.Equal(expected, EventText.Describe(ChangeEventKind.Relisted, oldValue, "2839324"));
}
