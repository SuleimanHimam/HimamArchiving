using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Archiving.Infrastructure.Services.Hr;

internal sealed record ClearancePaperItem(string Party, bool IsCleared, string? ClearedBy, DateOnly? ClearedOn, string? Note);

/// <summary>Everything the clearance paper shows. Dates are already on the Hebron clock.</summary>
internal sealed record ClearancePaper(
    string Number, DateOnly IssuedOn, string EmployeeNumber, string EmployeeName, string? UnitName, string? SeatTitle, string JobTitle,
    DateOnly? HireDate, string? DecisionNumber, DateOnly? EndedOn, string? Reason, IReadOnlyList<ClearancePaperItem> Items);

/// <summary>
/// براءة الذمة as a paper the employee takes away. An interim layout of ours: the authority has not sent its own
/// form. Arabic whatever language the screen is in.
/// </summary>
internal static class ClearancePdf
{
    public static byte[] Render(ClearancePaper p, OfficialHead head, PrintStamp stamp) => OfficialPdf.Render(
        c => c.Column(col =>
        {
            col.Spacing(11);
            col.Item().Element(x => OfficialPdf.Header(x, head));
            col.Item().AlignCenter().Border(2).PaddingVertical(4).PaddingHorizontal(24).Text("براءة ذمة").Bold().FontSize(16);
            Pair(col, ("رقم براءة الذمة", OfficialPdf.Ltr(p.Number)), ("تاريخ الإصدار", OfficialPdf.Day(p.IssuedOn)));

            Heading(col, "بيانات الموظف");
            Pair(col, ("الاسم", p.EmployeeName), ("الرقم الوظيفي", OfficialPdf.Ltr(p.EmployeeNumber)));
            Pair(col, ("الوحدة", p.UnitName), ("المقعد الوظيفي", p.SeatTitle));
            Pair(col, ("المسمى الوظيفي", p.JobTitle), ("تاريخ التعيين", p.HireDate is { } h ? OfficialPdf.Day(h) : null));

            Heading(col, "قرار انتهاء الخدمة");
            Pair(col, ("رقم القرار", p.DecisionNumber is { } n ? OfficialPdf.Ltr(n) : null), ("تاريخ النفاذ", p.EndedOn is { } d ? OfficialPdf.Day(d) : null));
            col.Item().Element(x => OfficialPdf.Field(x, "السبب", p.Reason));

            Heading(col, "الجهات");
            col.Item().Element(x => OfficialPdf.Table(x,
                [("م", .4f), ("الجهة", 2f), ("الحالة", .9f), ("أخلاها", 1.6f), ("التاريخ", 1.1f), ("ملاحظات", 2f)],
                p.Items.Select((i, at) => (IReadOnlyList<string>)
                [
                    OfficialPdf.Ltr((at + 1).ToString(CultureInfo.InvariantCulture)), i.Party, i.IsCleared ? "مُخلى" : "بانتظار",
                    i.ClearedBy ?? string.Empty, i.ClearedOn is { } on ? OfficialPdf.Day(on) : string.Empty, i.Note ?? string.Empty,
                ]).ToList()));

            col.Item().PaddingTop(4).Text("تشهد الهيئة بأن الجهات المذكورة أعلاه أخلت طرف الموظف، وصدرت براءة الذمة بناءً على ذلك.");
            col.Item().PaddingTop(16).Row(r =>
            {
                r.Spacing(24);
                foreach (var who in new[] { "توقيع الموظف", "شؤون الموظفين", "الختم" }) r.RelativeItem().Element(x => OfficialPdf.Field(x, who, null));
            });
        }),
        foot => OfficialPdf.PagedFooter(foot, stamp));

    private static void Heading(ColumnDescriptor col, string text) => col.Item().PaddingTop(4).Text(text).Bold().Underline().FontSize(12.5f);

    private static void Pair(ColumnDescriptor col, (string Label, string? Value) a, (string Label, string? Value) b) => col.Item().Row(r =>
    {
        r.Spacing(24);
        r.RelativeItem().Element(x => OfficialPdf.Field(x, a.Label, a.Value));
        r.RelativeItem().Element(x => OfficialPdf.Field(x, b.Label, b.Value));
    });
}
