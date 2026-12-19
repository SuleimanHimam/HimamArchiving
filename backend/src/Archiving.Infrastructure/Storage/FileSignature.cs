namespace Archiving.Infrastructure.Storage;

/// <summary>What a file is, read from its first bytes. The name and the type the browser claims are never asked (standards §7.4).</summary>
public static class FileSignature
{
    /// <summary>The content type of a PDF, JPEG or PNG; null for anything else.</summary>
    public static string? PdfOrImage(ReadOnlySpan<byte> content) =>
        content.StartsWith("%PDF-"u8) ? "application/pdf"
        : content.StartsWith<byte>([0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : content.StartsWith<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : null;

    public static string Extension(string? contentType) => contentType switch
    {
        "application/pdf" => ".pdf",
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        _ => ".bin",
    };
}
