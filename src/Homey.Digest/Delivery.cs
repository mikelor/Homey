using System.Net;
using System.Net.Mail;
using System.Text;

namespace Homey.Digest;

public sealed record DigestMessage(string Subject, string Text, string Html);

public interface IDigestSender
{
    /// <summary>The channel name used in Digest:Channels.</summary>
    string Channel { get; }
    Task SendAsync(DigestMessage message, CancellationToken ct = default);
}

/// <summary>Writes the digest as a .txt and a .html file. The default channel: safe on a laptop, nothing leaves the machine.</summary>
public sealed class FileDigestSender(string folder, TimeProvider clock) : IDigestSender
{
    public string Channel => "file";

    public async Task SendAsync(DigestMessage message, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var stem = Path.Combine(folder, $"digest-{clock.GetUtcNow():yyyyMMdd-HHmmss}");
        await File.WriteAllTextAsync(stem + ".txt", message.Subject + Environment.NewLine + Environment.NewLine + message.Text, Encoding.UTF8, ct);
        await File.WriteAllTextAsync(stem + ".html", message.Html, Encoding.UTF8, ct);
    }
}

/// <summary>Sends the digest by SMTP to one configured address. Off unless "email" is in Digest:Channels and the settings are complete.</summary>
public sealed class SmtpDigestSender : IDigestSender
{
    private readonly SmtpOptions _smtp;

    public SmtpDigestSender(SmtpOptions smtp)
    {
        if (string.IsNullOrWhiteSpace(smtp.Host) || string.IsNullOrWhiteSpace(smtp.From) || string.IsNullOrWhiteSpace(smtp.To))
            throw new InvalidOperationException("The email channel needs Digest:Smtp:Host, From and To.");
        _smtp = smtp;
    }

    public string Channel => "email";

    public async Task SendAsync(DigestMessage message, CancellationToken ct = default)
    {
        using var mail = BuildMessage(_smtp, message);
        using var client = new SmtpClient(_smtp.Host, _smtp.Port) { EnableSsl = _smtp.UseSsl };
        if (!string.IsNullOrEmpty(_smtp.User)) client.Credentials = new NetworkCredential(_smtp.User, _smtp.Password);
        await client.SendMailAsync(mail, ct);
    }

    public static MailMessage BuildMessage(SmtpOptions smtp, DigestMessage message)
    {
        var mail = new MailMessage(smtp.From, smtp.To) { Subject = message.Subject, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.Text, Encoding.UTF8, "text/plain"));
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.Html, Encoding.UTF8, "text/html"));
        return mail;
    }
}

public static class DigestSenders
{
    /// <summary>Builds the configured channels. A bad setting fails at startup, not at 07:00 on a Tuesday.</summary>
    public static IReadOnlyList<IDigestSender> Create(DigestOptions options, TimeProvider clock)
    {
        var senders = new List<IDigestSender>();
        foreach (var channel in options.EffectiveChannels)
        {
            senders.Add(channel switch
            {
                "file" => new FileDigestSender(options.OutputFolder, clock),
                "email" => new SmtpDigestSender(options.Smtp),
                _ => throw new InvalidOperationException($"Digest channel '{channel}' is not known. Use file or email."),
            });
        }
        return senders;
    }
}
