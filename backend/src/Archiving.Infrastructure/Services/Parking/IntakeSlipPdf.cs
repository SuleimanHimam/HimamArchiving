using System.Globalization;
using Archiving.Domain.Parking;
using Archiving.Infrastructure.Services.Hr;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>وصل الاستلام on an 80 mm roll, twice: the traveller's, and the one that stays with the keys. The QR holds the
/// request's number and nothing else, and no document or mobile number is printed.</summary>
internal static class IntakeSlipPdf
{
    public static byte[] Render(ParkingRequest p, string siteName, string lotName, OfficialHead head, bool isCopy) =>
        OfficialPdf.RenderRoll(c => Slip(c, p, siteName, lotName, head, "للمسافر", isCopy), c => Slip(c, p, siteName, lotName, head, "للمفاتيح", isCopy));

    private static void Slip(IContainer c, ParkingRequest p, string siteName, string lotName, OfficialHead head, string whose, bool isCopy) => c.Column(col =>
    {
        col.Spacing(3);
        col.Item().Element(x => OfficialPdf.Logo(x, head, 42));
        col.Item().AlignCenter().Text(head.Name).Bold();
        col.Item().AlignCenter().Text(siteName).FontSize(8);
        col.Item().AlignCenter().Text(isCopy ? "وصل استلام سيارة (نسخة)" : "وصل استلام سيارة").Bold().FontSize(13);
        col.Item().AlignCenter().Text(whose).FontSize(8);
        col.Item().BorderBottom(1).PaddingBottom(3).AlignCenter().Text(OfficialPdf.Ltr(p.Number)).Bold().FontSize(12);

        Line(col, "وقت الاستلام", OfficialPdf.Ltr(HrCommon.ToLocal(p.ReceivedAt).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
        Line(col, "السائق", p.DriverName);
        Line(col, "رقم السيارة", OfficialPdf.Ltr(p.PlateNumber));
        if (p.Odometer is { } km) Line(col, "العداد", OfficialPdf.Number(km));
        Line(col, "الموقف", lotName);
        col.Item().BorderTop(1).BorderBottom(1).PaddingVertical(3).Row(r =>
        {
            r.RelativeItem().AlignMiddle().Text("رقم المفاتيح").Bold();
            r.AutoItem().Text(OfficialPdf.Ltr(ParkingRules.KeyTag(p.Number))).Bold().FontSize(20);
        });
        col.Item().PaddingTop(3).AlignCenter().Width(75).Image(Qr(p.Number));
    });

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
