using System.Text;
using Archiving.Infrastructure.Security;

namespace Archiving.Api.Common;

/// <summary>Configuration that must be wrong loudly rather than run quietly insecure.</summary>
public static class StartupGuards
{
    /// <summary>HMAC-SHA256 needs at least 256 bits of key.</summary>
    public const int MinJwtKeyBytes = 32;

    /// <summary>
    /// The tracked appsettings.json carries a placeholder signing key so the file documents the
    /// setting. If an install never replaces it, every token would be signed with a key that is
    /// public in the repository and anyone could mint an administrator token. Outside Development
    /// the service refuses to start instead.
    /// </summary>
    public static string? JwtKeyProblem(JwtOptions? jwt, bool isDevelopment)
    {
        var key = jwt?.Key ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key)) return "Jwt:Key is not set.";
        if (isDevelopment) return null;
        if (key.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase) || key == "SET_BY_INSTALLER")
            return "Jwt:Key is still the placeholder value; set a random secret of at least 32 bytes.";
        if (Encoding.UTF8.GetByteCount(key) < MinJwtKeyBytes)
            return $"Jwt:Key is shorter than {MinJwtKeyBytes} bytes.";
        return null;
    }
}
