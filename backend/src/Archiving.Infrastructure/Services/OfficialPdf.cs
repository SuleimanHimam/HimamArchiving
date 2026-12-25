using System.Globalization;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Drawing.Exceptions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Archiving.Infrastructure.Services;

/// <summary>The institution as an official paper names it.</summary>
internal sealed record OfficialHead(string Name, string? NameEn, byte[]? Logo)
{
    public static async Task<OfficialHead> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var i = await db.Institutions.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Name, x.NameEn, x.LogoBase64 }).FirstOrDefaultAsync(ct);
        return new OfficialHead(i?.Name ?? string.Empty, i?.NameEn, LetterheadRenderer.DecodeLogo(i?.LogoBase64));
    }
}

/// <summary>Who printed a paper and when, on the Hebron clock. Nobody: the system made it.</summary>
internal sealed record PrintStamp(string? By, DateTime At);

/// <summary>The common dress of the papers the system prints: page, heading, ruled fields, tables and foot. Arabic
/// whatever language the screen is in.</summary>
internal static class OfficialPdf
{
    private const string Font = "IBM Plex Sans Arabic";

    public static byte[] Render(Action<IContainer> content, Action<IContainer> footer, bool landscape = false)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        LetterheadRenderer.RegisterFonts();
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.MarginHorizontal(40);
            page.MarginVertical(28);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(t => t.FontFamily(Font).FontSize(11).LineHeight(1.25f));
            page.Content().Element(content);
            page.Footer().BorderTop(.75f).PaddingTop(3).Element(footer);
        })).ToPdf();
    }

    /// <summary>Short papers on an 80 mm receipt roll, each as long as what is on it and cut from the next.</summary>
    public static byte[] RenderRoll(params Action<IContainer>[] papers)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        LetterheadRenderer.RegisterFonts();
        return Document.Create(doc =>
        {
            foreach (var content in papers)
                doc.Page(page =>
                {
                    page.ContinuousSize(80, Unit.Millimetre);
                    page.Margin(4, Unit.Millimetre);
                    page.ContentFromRightToLeft();
                    page.DefaultTextStyle(t => t.FontFamily(Font).FontSize(9).LineHeight(1.2f));
                    page.Content().Element(content);
                });
        }).ToPdf();
    }

    /// <summary>The institution's emblem alone, centred; nothing when there is none the printer reads.</summary>
    public static void Logo(IContainer c, OfficialHead h, float height)
    {
        if (Picture(h.Logo) is { } logo) c.Height(height).AlignCenter().Image(logo).FitArea();
    }

    /// <summary>The state and the institution on either side of its emblem.</summary>
    public static void Header(IContainer c, OfficialHead h) => c.BorderBottom(1.5f).PaddingBottom(5).Row(r =>
    {
        r.RelativeItem().AlignMiddle().Column(x =>
        {
            x.Item().AlignCenter().Text("دولة فلسطين").Bold().FontSize(13);
            x.Item().AlignCenter().Text(h.Name).Bold().FontSize(12);
        });
        if (Picture(h.Logo) is { } logo) r.ConstantItem(70).Height(56).AlignCenter().Image(logo).FitArea();
        r.RelativeItem().AlignMiddle().Column(x =>
        {
            x.Item().AlignCenter().Text("State of Palestine").Bold().FontSize(12);
            if (h.NameEn is not null) x.Item().AlignCenter().Text(h.NameEn).Bold().FontSize(10);
        });
    });

    /// <summary>Foot of a paper that may run over several pages.</summary>
    public static void PagedFooter(IContainer c, PrintStamp stamp) => c.Row(r =>
    {
        r.RelativeItem().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(8));
            t.Span("صفحة ");
            t.CurrentPageNumber();
            t.Span(" من ");
            t.TotalPages();
        });
        r.RelativeItem().AlignLeft().Text(Stamp(stamp)).FontSize(8);
    });

    public static string Stamp(PrintStamp s) =>
        $"{(s.By is { } by ? $"طُبع بواسطة {by}" : "أصدره النظام")} · {Ltr(s.At.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture))}";

    /// <summary>A label and its value on a ruled line; an empty value leaves the line to be filled in by hand.</summary>
    public static void Field(IContainer c, string label, string? value) => c.Row(r =>
    {
        r.AutoItem().Text($"{label}:").SemiBold();
        r.RelativeItem().PaddingRight(4).BorderBottom(.5f).BorderColor(Colors.Grey.Darken1).MinHeight(16).Text(value ?? string.Empty);
    });

    /// <summary>A ruled table whose headings repeat on every page.</summary>
    public static void Table(IContainer c, IReadOnlyList<(string Title, float Width)> columns, IReadOnlyList<IReadOnlyList<string>> rows) => c.Table(t =>
    {
        t.ColumnsDefinition(d => { foreach (var col in columns) d.RelativeColumn(col.Width); });
        t.Header(h =>
        {
            foreach (var col in columns)
                h.Cell().Border(.75f).Background(Colors.Grey.Lighten3).Padding(4).Text(col.Title).SemiBold().FontSize(10);
        });
        foreach (var cell in rows.SelectMany(r => r))
            t.Cell().Border(.5f).BorderColor(Colors.Grey.Darken1).PaddingHorizontal(4).PaddingVertical(3).Text(cell).FontSize(10);
    });

    public static string Day(DateOnly d) => Ltr(d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
    public static string Number(decimal n) => Ltr(n.ToString("#,0.###", CultureInfo.InvariantCulture));

    /// <summary>A left-to-right run inside Arabic text: without the isolate, 15/12/2026 may print reordered.</summary>
    public static string Ltr(string v) => $"\u2066{v}\u2069";

    /// <summary>A logo that is no picture the printer reads (an SVG, say) leaves the paper without one.</summary>
    private static Image? Picture(byte[]? bytes)
    {
        if (bytes is null) return null;
        try { return Image.FromBinaryData(bytes); }
        catch (Exception ex) when (ex is DocumentComposeException or DocumentDrawingException) { return null; }
    }
}
