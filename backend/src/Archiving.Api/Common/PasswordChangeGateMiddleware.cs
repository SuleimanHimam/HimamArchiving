using System.Text.Json;
using Archiving.Infrastructure.Security;

namespace Archiving.Api.Common;

/// <summary>A session signed in with a password an administrator chose may do one thing: replace it.
/// The token carries <see cref="JwtTokenService.PasswordChangeClaim"/> until the person signs in again with
/// their own, so the check costs no database read. Hiding the rest of the app in the browser is
/// presentation only; this is the gate.</summary>
public sealed class PasswordChangeGateMiddleware(RequestDelegate next)
{
    /// <summary>Signing out, reading oneself and changing the password live under /api/auth; branding
    /// paints the screen the change happens on.</summary>
    private static readonly string[] Allowed = ["/api/auth", "/api/branding"];

    public async Task InvokeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        var gated = path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs");
        if (!gated
            || ctx.User.FindFirst(JwtTokenService.PasswordChangeClaim) is null
            || Allowed.Any(a => path.StartsWithSegments(a, StringComparison.OrdinalIgnoreCase)))
        {
            await next(ctx);
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            error = "password_change_required",
            message = "يجب تغيير كلمة المرور قبل المتابعة",
        }));
    }
}
