using System.Net.Mail;

namespace Archiving.Infrastructure.Email;

public static class EmailAddresses
{
    private static readonly string[] Reserved = [".local", ".invalid", ".test", ".example", ".localhost"];

    /// <summary>A plain, well-formed address in lower case, or null. No display names and no line breaks,
    /// which is what header injection would need.</summary>
    public static string? Clean(string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(v) || v.Length > 254 || v.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        return MailAddress.TryCreate(v, out var a) && a.Address == v && a.Host.Contains('.') ? v : null;
    }

    /// <summary>
    /// Where a person's mail goes: the official address when one is set, else the login e-mail. A login under
    /// a reserved domain (admin@….local) is only a user name, so a real server is never handed it; test mode
    /// accepts it because nothing leaves.
    /// </summary>
    public static string? Resolve(string? official, string? login, EmailMode mode)
    {
        if (Clean(official) is { } set) return set;
        if (Clean(login) is not { } fallback) return null;
        return mode == EmailMode.Test || !Reserved.Any(r => fallback.EndsWith(r, StringComparison.Ordinal)) ? fallback : null;
    }
}
