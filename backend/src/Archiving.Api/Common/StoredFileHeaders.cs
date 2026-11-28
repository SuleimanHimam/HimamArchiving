namespace Archiving.Api.Common;

/// <summary>
/// Response headers for bytes a user uploaded. The stored content type is whatever the uploader's
/// browser claimed, so it is never trusted to decide how the reader's browser handles the file:
/// only types that cannot carry script are named as themselves, everything else goes out as an
/// opaque download, and the response is sandboxed so even a mislabelled file runs nothing.
/// </summary>
public static class StoredFileHeaders
{
    private static readonly HashSet<string> Previewable = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf", "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/tiff",
        "text/plain",
    };

    private static readonly HashSet<string> Inert = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "application/msword", "application/vnd.ms-excel", "application/vnd.ms-powerpoint",
        "application/zip", "text/csv", "application/octet-stream",
    };

    /// <summary>True when the browser may show the file in place (PDF viewer, image).</summary>
    public static bool IsPreviewable(string? contentType) => Previewable.Contains(Bare(contentType));

    /// <summary>The content type to send: the stored one if it is safe, otherwise octet-stream.</summary>
    public static string SafeContentType(string? contentType)
    {
        var bare = Bare(contentType);
        return Previewable.Contains(bare) || Inert.Contains(bare) ? bare : "application/octet-stream";
    }

    /// <summary>Applies the sandbox policy and returns the content type to pass to <c>File(...)</c>.</summary>
    public static string Apply(HttpResponse response, string? contentType)
    {
        response.Headers["Content-Security-Policy"] = SecurityHeadersMiddleware.SandboxCsp;
        response.Headers["X-Content-Type-Options"] = "nosniff";
        return SafeContentType(contentType);
    }

    private static string Bare(string? contentType) =>
        (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
}
