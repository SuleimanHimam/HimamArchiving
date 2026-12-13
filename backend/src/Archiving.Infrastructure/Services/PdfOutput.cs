using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// The way every paper with text on it becomes a PDF. QuestPDF (seen on 2026.6.0) is not safe to run
/// twice at once: the pages draw correctly, but the table that turns glyphs back into letters comes out
/// partly zeroed, so the file cannot be searched, copied from or indexed. Papers are therefore generated
/// one at a time per process; a letter takes about 3 ms, so the wait is not felt.
/// </summary>
internal static class PdfOutput
{
    private static readonly Lock Gate = new();

    public static byte[] ToPdf(this IDocument document)
    {
        lock (Gate) return document.GeneratePdf();
    }
}
