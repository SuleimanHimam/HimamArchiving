using System.Net;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Archiving.Infrastructure.Email;

/// <summary>Hands one message to a mail server.</summary>
public interface IEmailTransport
{
    /// <exception cref="EmailRejectedException">The server refused this message; trying again will not help.</exception>
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

public sealed class EmailRejectedException(string message, Exception inner) : Exception(message, inner);

public sealed class SmtpEmailTransport(IOptionsMonitor<EmailOptions> options) : IEmailTransport
{
    public async Task SendAsync(EmailMessage m, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (!o.Ready || o.Mode != EmailMode.Smtp) throw new InvalidOperationException("The mail server is not configured.");

        var mime = new MimeMessage { Subject = m.Subject };
        mime.From.Add(new MailboxAddress(o.FromName ?? string.Empty, o.From!));
        mime.To.Add(new MailboxAddress(m.ToName ?? string.Empty, m.To));
        // Keeps out-of-office replies from answering an unattended sender.
        mime.Headers.Add("Auto-Submitted", "auto-generated");
        mime.Body = new BodyBuilder { HtmlBody = m.Html, TextBody = m.Text }.ToMessageBody();

        using var client = new SmtpClient { Timeout = 20_000 };
        await client.ConnectAsync(o.Host!, o.Port, SocketOptions(o), ct);
        if (!string.IsNullOrWhiteSpace(o.UserName)) await client.AuthenticateAsync(o.UserName, o.Password ?? string.Empty, ct);
        try { await client.SendAsync(mime, ct); }
        catch (SmtpCommandException ex) when (ex.ErrorCode == SmtpErrorCode.RecipientNotAccepted && (int)ex.StatusCode >= 500)
        {
            throw new EmailRejectedException("The mail server refused the recipient.", ex);
        }
        await client.DisconnectAsync(true, ct);
    }

    /// <summary>Encrypted always; plain text is for a relay on this same machine only.</summary>
    internal static SecureSocketOptions SocketOptions(EmailOptions o) => o.Security.ToLowerInvariant() switch
    {
        "sslonconnect" => SecureSocketOptions.SslOnConnect,
        "starttls" => SecureSocketOptions.StartTls,
        "none" when o.Host is "localhost" || (IPAddress.TryParse(o.Host, out var ip) && IPAddress.IsLoopback(ip)) => SecureSocketOptions.None,
        _ => throw new InvalidOperationException("Email:Security must be SslOnConnect or StartTls (None is allowed for a local relay only)."),
    };
}
