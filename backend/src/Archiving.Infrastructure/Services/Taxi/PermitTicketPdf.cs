using System.Globalization;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Services.Hr;
using QRCoder;
using QuestPDF.Fluent;

namespace Archiving.Infrastructure.Services.Taxi;

/// <summary>The driver's paper on an 80 mm roll, under the old system's heading. The QR holds the receipt number and nothing else.</summary>
internal static class PermitTicketPdf
{
    public static byte[] Render(DeparturePermit p, string siteName, OfficialHead head, bool isCopy) => OfficialPdf.RenderRoll(c => c.Column(col =>
    {
        col.Spacing(3);
        col.Item().Element(x => OfficialPdf.Logo(x, head, 42));
        col.Item().AlignCenter().Text("وزارة المالية - الإيرادات العامة").Bold();
        col.Item().AlignCenter().Text(head.Name).Bold();
        col.Item().AlignCenter().Text(siteName).FontSize(8);
        col.Item().AlignCenter().Text(isCopy ? "إذن مغادرة (نسخة)" : "إذن مغادرة").Bold().FontSize(13);
        col.Item().BorderBottom(1).PaddingBottom(3).AlignCenter().Text(OfficialPdf.Ltr(p.Number!)).Bold().FontSize(12);

        Line(col, "التاريخ", OfficialPdf.Ltr(HrCommon.ToLocal(p.IssuedAt).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
        Line(col, "السائق", p.DriverName);
        Line(col, "رقم البيرمت", OfficialPdf.Ltr(p.DriverPermitNumber));
        Line(col, "رقم السيارة", OfficialPdf.Ltr(p.PlateNumber));
        Line(col, "نوع المركبة", TaxiCommon.Name(p.Kind));
        Line(col, "نوع الحركة", TaxiCommon.Name(p.Movement));
        Line(col, "عدد الركاب", OfficialPdf.Number(p.PassengerCount));
        col.Item().BorderTop(1).BorderBottom(1).PaddingVertical(3).Row(r =>
        {
            r.RelativeItem().AlignMiddle().Text($"الرسوم ({TaxiCommon.Name(p.Method)})").Bold();
            r.AutoItem().Text($"{OfficialPdf.Number(p.Amount)} ₪").Bold().FontSize(13);
        });
        col.Item().PaddingTop(3).AlignCenter().Width(75).Image(Qr(p.Number!));
    }));

    private static void Line(ColumnDescriptor col, string label, string value) => col.Item().Row(r =>
    {
        r.ConstantItem(62).Text($"{label}:").SemiBold();
        r.RelativeItem().Text(value);
    });

    private static byte[] Qr(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(8);
    }
}
