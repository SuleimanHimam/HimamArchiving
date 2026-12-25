using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Archiving.Api.Authorization;

/// <summary>
/// Lets in the authority's website, which calls from its own server with a shared key in <see cref="Header"/>. The setting holds the
/// key's SHA-256, never the key. While it is not set the service does not exist: 404, like any unknown address.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class BookingServiceKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string Header = "X-Booking-Key", Setting = "ParkingBooking:KeySha256";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var expected = Expected(context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()[Setting]);
        if (expected is null) { context.Result = new NotFoundResult(); return; }
        var sent = context.HttpContext.Request.Headers[Header].ToString();
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(sent)), expected)) context.Result = new UnauthorizedResult();
    }

    /// <summary>A setting that is not a SHA-256 opens nothing.</summary>
    private static byte[]? Expected(string? hex)
    {
        try { return hex?.Trim() is { Length: 64 } text ? Convert.FromHexString(text) : null; }
        catch (FormatException) { return null; }
    }
}
