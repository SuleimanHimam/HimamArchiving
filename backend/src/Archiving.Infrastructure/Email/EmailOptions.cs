namespace Archiving.Infrastructure.Email;

public enum EmailMode
{
    /// <summary>Nothing is queued.</summary>
    Off,
    /// <summary>Queued and logged per person, never handed to a mail server. The default, so a test
    /// environment shows who would get what before a mailbox exists.</summary>
    Test,
    Smtp,
}

/// <summary>
/// The outgoing mail server (section "Email"). The password belongs in the server's own settings file or
/// the environment variable <c>Email__Password</c>, never in the repository or the database.
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public EmailMode Mode { get; set; } = EmailMode.Test;
    public string? Host { get; set; }
    public int Port { get; set; } = 465;
    /// <summary>SslOnConnect (465), StartTls (587), or None for a relay on this machine only.</summary>
    public string Security { get; set; } = "SslOnConnect";
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }
    public string? FromName { get; set; }
    public int IntervalSeconds { get; set; } = 30;
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Whether mail can leave: always in test mode, and in SMTP once a host and sender are set.</summary>
    public bool Ready => Mode == EmailMode.Test
        || (Mode == EmailMode.Smtp && !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From));
}
