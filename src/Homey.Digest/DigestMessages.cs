using System.Net;

namespace Homey.Digest;

public static class DigestMessages
{
    /// <summary>A clearly labelled message for checking that email delivery works. It contains nothing about any home.</summary>
    public static DigestMessage Test(DateTimeOffset at)
    {
        var text = "This is a test message from Homey.\r\n\r\n" +
                   "If you can read this, email delivery works. Nothing else is in it: no homes, no prices, no notes.\r\n\r\n" +
                   $"Sent {at:yyyy-MM-dd HH:mm} UTC.\r\n";
        var html = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Homey test message</title></head><body>" +
                   "<p><strong>This is a test message from Homey.</strong></p>" +
                   "<p>If you can read this, email delivery works. Nothing else is in it: no homes, no prices, no notes.</p>" +
                   $"<p>Sent {WebUtility.HtmlEncode(at.ToString("yyyy-MM-dd HH:mm"))} UTC.</p></body></html>";
        return new DigestMessage("Homey test message", text, html);
    }
}
