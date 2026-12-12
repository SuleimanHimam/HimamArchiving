namespace Archiving.Api.Common;

/// <summary>
/// Security response headers on every response (standards §7.1, TOR axis 2).
///
/// The CSP still allows inline script: the print and preview windows are written with
/// <c>document.write</c> and carry their own inline toolbar scripts, and an about:blank popup
/// inherits its opener's policy. Until those move to nonced scripts the policy cannot drop
/// 'unsafe-inline' without breaking printing, so stored HTML is defended by sanitising it
/// (SafeHtml / sanitizeRichHtml) and the policy here narrows everything else: no plugins, no
/// foreign base or form targets, no framing by other sites, and no fetch/XHR to other origins.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment env)
{
    internal const string Csp =
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "font-src 'self' data:; " +
        "img-src 'self' data: blob: https:; " +
        "media-src 'self' blob:; " +
        "frame-src 'self' blob:; " +
        "worker-src 'self'; " +
        // The local scan agent listens on loopback (lib/scanAgent.ts).
        "connect-src 'self' http://127.0.0.1:* http://localhost:*; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'";

    /// <summary>For stored file bytes: whatever the upload claimed to be, it runs nothing.</summary>
    internal const string SandboxCsp = "sandbox; default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'";

    public Task InvokeAsync(HttpContext ctx)
    {
        ctx.Response.OnStarting(() =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "SAMEORIGIN";
            h["Referrer-Policy"] = "strict-origin-when-cross-origin";
            // The location is for punching in at the site, on our own pages only: no embedded frame may ask for it.
            h["Permissions-Policy"] = "geolocation=(self), microphone=(), payment=(), usb=()";
            // A controller that serves stored bytes sets its own, stricter policy.
            if (!h.ContainsKey("Content-Security-Policy")) h["Content-Security-Policy"] = Csp;
            // TLS ends at the data centre's protection device, so the request reaching us is HTTP;
            // browsers ignore HSTS over HTTP and honour it once the device relays it over HTTPS.
            if (!env.IsDevelopment()) h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
            return Task.CompletedTask;
        });
        return next(ctx);
    }
}
