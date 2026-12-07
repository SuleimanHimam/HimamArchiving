using System.Globalization;
using Archiving.Application.Features.Core;
using Archiving.Domain.Hr;
using QuestPDF.Drawing.Exceptions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>The year's balance of the leave's type, as the form's personnel section asks for it.
/// Entitled + Previous − Used = Remaining.</summary>
internal sealed record LeaveFormBalance(int Year, decimal Entitled, decimal Previous, decimal Used, decimal Remaining);

/// <summary>Everything the paper shows. Dates and times are already on the Hebron clock.</summary>
internal sealed record LeaveForm(
    string Institution, string? InstitutionEn, byte[]? Logo,
    LeaveKind Kind, string TypeName, string Number, LeaveRequestStatus Status,
    string EmployeeNumber, string EmployeeName, string JobTitle, string? UnitName,
    LeaveUnit Unit, DateOnly From, DateOnly To, TimeOnly? FromTime, TimeOnly? ToTime, decimal Quantity, string Reason, string? Substitute,
    DateOnly? SubmittedOn, DateOnly? ReturnsOn, LeaveFormBalance? Balance,
    IReadOnlyList<ApprovalStepDto> Steps, string? PrintedBy, DateTime PrintedAt);

/// <summary>
/// The paper forms of a leave request, after the General Personnel Council's own: form no. 4 for leave and the
/// private/official departure form, under the authority's name. A mission has no form there and prints as a
/// plain sheet. Arabic whatever language the screen is in: these are official papers.
/// </summary>
internal static class LeaveFormPdf
{
    private const string Font = "IBM Plex Sans Arabic";
    // As the Council's forms name it; to be confirmed against the authority's own structure.
    private const string Administration = "الإدارة العامة للشؤون الإدارية والمالية";
    private static readonly CultureInfo Arabic = CultureInfo.GetCultureInfo("ar");

    public static byte[] Render(LeaveForm f)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        LetterheadRenderer.RegisterFonts();
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.MarginHorizontal(40);
            page.MarginVertical(28);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(t => t.FontFamily(Font).FontSize(11).LineHeight(1.25f));
            switch (f.Kind)
            {
                case LeaveKind.Departure: page.Content().Element(c => Departure(c, f)); break;
                case LeaveKind.Leave: page.Content().Element(c => Leave(c, f)); break;
                default: page.Content().Element(c => Plain(c, f)); break;
            }
            page.Footer().BorderTop(.75f).PaddingTop(3).Row(r =>
            {
                r.RelativeItem().Text(f.Kind == LeaveKind.Leave ? "نموذج رقم (4) ديوان الموظفين العام (إجازة داخلية)" : string.Empty).FontSize(8);
                r.RelativeItem().AlignLeft().Text($"{Ltr(f.Number)} · {(f.PrintedBy is { } by ? $"طُبع بواسطة {by}" : "أصدره النظام")} · {Ltr(f.PrintedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture))}").FontSize(8);
            });
        })).GeneratePdf();
    }

    // ---- form no. 4 ----

    private static void Leave(IContainer c, LeaveForm f) => c.Column(col =>
    {
        col.Spacing(11);
        col.Item().Element(x => Header(x, f));
        col.Item().AlignCenter().Text(Administration).Bold().FontSize(13);
        Pair(col, ("رقم الموظف", Ltr(f.EmployeeNumber)), ("رقم الطلب", Ltr(f.Number)));
        Pair(col, ("التاريخ", Day(DateOnly.FromDateTime(f.PrintedAt))), ("", null), trailBlank: true);
        col.Item().AlignCenter().Border(2).PaddingVertical(4).PaddingHorizontal(24).Text($"طلب إجازة: {f.TypeName}").Bold().FontSize(15);
        NotApproved(col, f);

        Pair(col, ("الاسم", f.EmployeeName), ("الوظيفة", f.JobTitle));
        Pair(col, ("التاريخ المحدد للقيام بالإجازة", Day(f.From)), ("مدة الإجازة المطلوبة", Length(f)));
        Pair(col, ("سبب القيام بالإجازة", f.Reason), ("تاريخ تقديم الطلب", f.SubmittedOn is { } s ? Day(s) : null));
        Pair(col, ("", null), ("توقيع الموظف", null), leadBlank: true);

        Heading(col, "لاستعمال وحدة شؤون الموظفين");
        if (f.Balance is { } b)
        {
            col.Item().Row(r =>
            {
                r.Spacing(12);
                r.RelativeItem().Element(x => Field(x, $"مقدار الإجازة المستحقة {Ltr(b.Year.ToString(CultureInfo.InvariantCulture))}", Num(b.Entitled)));
                r.RelativeItem().Element(x => Field(x, "استنفد منها", Num(b.Used)));
                r.RelativeItem().Element(x => Field(x, "الرصيد المتبقي", Num(b.Remaining)));
            });
            Pair(col, ($"الرصيد السابق {Ltr((b.Year - 1).ToString(CultureInfo.InvariantCulture))}", Num(b.Previous)), ("التوقيع", null));
        }
        else Pair(col, ("الرصيد", "لا تُخصم هذه الإجازة من الرصيد"), ("التوقيع", null));

        var (direct, final) = Decisions(f.Status, f.Steps);
        col.Item().PaddingTop(2).LineHorizontal(1.25f);
        col.Item().Row(r =>
        {
            r.Spacing(24);
            r.RelativeItem().Column(d =>
            {
                d.Spacing(9);
                d.Item().Text("لاستعمال المسؤول المباشر").Bold().Underline().FontSize(12);
                d.Item().Element(x => Field(x, "أوافق / لا أوافق", Verdict(direct)));
                d.Item().Element(x => Field(x, "مدة الإجازة المصدق عليها", f.Status == LeaveRequestStatus.Approved ? Length(f) : null));
                d.Item().Element(x => Field(x, "يقوم بالعمل مكانه السيد/ة", f.Substitute));
                d.Item().Element(x => Field(x, "توقيع المسؤول المباشر", Signed(direct)));
            });
            r.RelativeItem().Column(d =>
            {
                d.Spacing(9);
                d.Item().Text("لاستعمال الهيئة").Bold().Underline().FontSize(12);
                d.Item().Element(x => Field(x, "أوافق / لا أوافق", Verdict(final)));
                d.Item().Element(x => Field(x, "الصفة", final?.StageName));
                d.Item().Element(x => Field(x, "التوقيع", Signed(final)));
            });
        });

        Path(col, f);

        Heading(col, "إقرار القيام بالإجازة");
        col.Item().Element(x => Field(x, "يوم وتاريخ القيام بالإجازة", DayName(f.From)));
        col.Item().Element(x => Field(x, "يوم وتاريخ العودة من الإجازة", f.ReturnsOn is { } ret ? DayName(ret) : null));
        Signatures(col);
        col.Item().LineHorizontal(1.25f);
        Heading(col, "إقرار العودة من الإجازة");
        col.Item().Element(x => Field(x, "يوم وتاريخ العودة الفعلي من الإجازة", null));
        Signatures(col);
    });

    private static void Signatures(ColumnDescriptor col) => col.Item().Row(r =>
    {
        r.Spacing(12);
        foreach (var who in new[] { "توقيع الموظف", "توقيع المسؤول المباشر", "توقيع المدير العام" })
            r.RelativeItem().Element(x => Field(x, who, null));
    });

    // ---- departure: two copies on one sheet, to be cut apart ----

    private static void Departure(IContainer c, LeaveForm f) => c.Column(col =>
    {
        col.Item().Element(x => DepartureCopy(x, f));
        col.Item().PaddingVertical(22).LineHorizontal(.75f).LineDashPattern([4f, 4f]);
        col.Item().Element(x => DepartureCopy(x, f));
    });

    private static void DepartureCopy(IContainer c, LeaveForm f) => c.Column(col =>
    {
        var (direct, final) = Decisions(f.Status, f.Steps);
        col.Spacing(13);
        col.Item().AlignCenter().Text(f.Institution).Bold().FontSize(13);
        col.Item().AlignCenter().Text(Administration).Bold();
        col.Item().AlignCenter().Text($"نموذج مغادرة: {f.TypeName}").Bold().FontSize(13);
        NotApproved(col, f);
        Pair(col, ("اليوم", Arabic.DateTimeFormat.GetDayName(f.From.DayOfWeek)), ("الموافق", Day(f.From)));
        col.Item().Row(r =>
        {
            r.Spacing(12);
            r.RelativeItem(2).Element(x => Field(x, "الاسم", f.EmployeeName));
            r.RelativeItem(2).Element(x => Field(x, "الدائرة", f.UnitName));
            r.RelativeItem(1.3f).Element(x => Field(x, "الرقم الوظيفي", Ltr(f.EmployeeNumber)));
        });
        col.Item().Row(r =>
        {
            r.Spacing(12);
            r.RelativeItem(2).Element(x => Field(x, "جهة المغادرة", f.Reason));
            r.RelativeItem().Element(x => Field(x, "ساعة المغادرة", Time(f.FromTime)));
            r.RelativeItem().Element(x => Field(x, "ساعة العودة", Time(f.ToTime)));
        });
        Pair(col, ("توقيع الموظف", null), ("رقم الطلب", Ltr(f.Number)));
        Pair(col, ("توقيع المسؤول المباشر", Signed(direct)), ("توقيع مدير عام الإدارة", Signed(final)));
        Pair(col, ("", null), (Administration, null), leadBlank: true);
        Path(col, f);
    });

    // ---- mission ----

    private static void Plain(IContainer c, LeaveForm f) => c.Column(col =>
    {
        col.Spacing(8);
        col.Item().Element(x => Header(x, f));
        col.Item().AlignCenter().Border(2).PaddingVertical(4).PaddingHorizontal(24).Text(f.TypeName).Bold().FontSize(15);
        NotApproved(col, f);
        Pair(col, ("رقم الموظف", Ltr(f.EmployeeNumber)), ("رقم الطلب", Ltr(f.Number)));
        Pair(col, ("الاسم", f.EmployeeName), ("الوظيفة", f.JobTitle));
        Pair(col, ("الدائرة", f.UnitName), ("المدة", Length(f)));
        Pair(col, ("من", Day(f.From)), ("إلى", Day(f.To)));
        col.Item().Element(x => Field(x, "السبب", f.Reason));
        Heading(col, "الاعتماد");
        foreach (var s in f.Steps.Where(s => s.Action is "Approved" or "Rejected")) col.Item().Text($"{s.StageName}: {Verdict(s)} · {Signed(s)}");
    });

    // ---- pieces ----

    private static void Header(IContainer c, LeaveForm f) => c.BorderBottom(1.5f).PaddingBottom(5).Row(r =>
    {
        r.RelativeItem().AlignMiddle().Column(x =>
        {
            x.Item().AlignCenter().Text("دولة فلسطين").Bold().FontSize(13);
            x.Item().AlignCenter().Text(f.Institution).Bold().FontSize(12);
        });
        if (Logo(f.Logo) is { } logo) r.ConstantItem(70).Height(56).AlignCenter().Image(logo).FitArea();
        r.RelativeItem().AlignMiddle().Column(x =>
        {
            x.Item().AlignCenter().Text("State of Palestine").Bold().FontSize(12);
            if (f.InstitutionEn is not null) x.Item().AlignCenter().Text(f.InstitutionEn).Bold().FontSize(10);
        });
    });

    /// <summary>A logo that is no picture the printer reads (an SVG, say) leaves the form without one.</summary>
    private static Image? Logo(byte[]? bytes)
    {
        if (bytes is null) return null;
        try { return Image.FromBinaryData(bytes); }
        catch (Exception ex) when (ex is DocumentComposeException or DocumentDrawingException) { return null; }
    }

    private static void Heading(ColumnDescriptor col, string text) =>
        col.Item().PaddingTop(2).AlignCenter().Text(text).Bold().Underline().FontSize(12.5f);

    private static void NotApproved(ColumnDescriptor col, LeaveForm f)
    {
        if (f.Status != LeaveRequestStatus.Approved)
            col.Item().Border(1).Padding(3).AlignCenter().Text("هذا الطلب غير معتمد، ولا يُعدّ إذناً بالغياب").Bold();
    }

    private static void Pair(ColumnDescriptor col, (string Label, string? Value) a, (string Label, string? Value) b, bool leadBlank = false, bool trailBlank = false) =>
        col.Item().Row(r =>
        {
            r.Spacing(24);
            if (leadBlank) r.RelativeItem();
            else r.RelativeItem().Element(x => Field(x, a.Label, a.Value));
            if (trailBlank) r.RelativeItem();
            else r.RelativeItem().Element(x => Field(x, b.Label, b.Value));
        });

    /// <summary>Everyone who decided, in order: the form has room for two, a path may have more.</summary>
    private static void Path(ColumnDescriptor col, LeaveForm f)
    {
        var steps = f.Steps.Where(s => s.Action is "Approved" or "Rejected")
            .Select(s => $"{s.StageName}: {(s.Action == "Approved" ? "موافقة" : "رفض")} {Signed(s)}").ToList();
        if (steps.Count > 0) col.Item().Text($"مسار الاعتماد الإلكتروني: {string.Join("، ", steps)}").FontSize(9);
    }

    /// <summary>A label and its value on a ruled line; an empty value leaves the line to be filled in by hand.</summary>
    private static void Field(IContainer c, string label, string? value) => c.Row(r =>
    {
        r.AutoItem().Text($"{label}:").SemiBold();
        r.RelativeItem().PaddingRight(4).BorderBottom(.5f).BorderColor(Colors.Grey.Darken1).MinHeight(16).Text(value ?? string.Empty);
    });

    /// <summary>The first decision is the direct manager's and the last the authority's, whatever lies between;
    /// while the request is still on its way there is no last one. A stage acted on again counts by its latest action.</summary>
    internal static (ApprovalStepDto? Direct, ApprovalStepDto? Final) Decisions(LeaveRequestStatus status, IReadOnlyList<ApprovalStepDto> steps)
    {
        var decided = steps.GroupBy(s => s.StageName).Select(g => g.OrderBy(s => s.At).Last())
            .Where(s => s.Action is "Approved" or "Rejected").OrderBy(s => s.At).ToList();
        var over = status is LeaveRequestStatus.Approved or LeaveRequestStatus.Rejected;
        return (decided.FirstOrDefault(), over && decided.Count > 1 ? decided[^1] : null);
    }

    private static string? Verdict(ApprovalStepDto? s) => s?.Action switch
    {
        "Approved" => "أوافق",
        "Rejected" => $"لا أوافق. {s.Note}",
        _ => null,
    };

    private static string? Signed(ApprovalStepDto? s) =>
        s is null ? null : $"{s.ActorName} {Day(DateOnly.FromDateTime(HrCommon.ToLocal(s.At)))}";

    private static string Day(DateOnly d) => Ltr(d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
    private static string DayName(DateOnly d) => $"{Arabic.DateTimeFormat.GetDayName(d.DayOfWeek)} {Day(d)}";
    private static string? Time(TimeOnly? t) => t is { } v ? Ltr(v.ToString("HH:mm", CultureInfo.InvariantCulture)) : null;
    private static string Num(decimal n) => Ltr(n.ToString("0.##", CultureInfo.InvariantCulture));
    private static string Length(LeaveForm f)
    {
        var plural = f.Quantity is >= 3 and <= 10;   // Arabic counts three to ten in the plural
        return $"{Num(f.Quantity)} {(f.Unit == LeaveUnit.Hours ? plural ? "ساعات" : "ساعة" : plural ? "أيام" : "يوم")}";
    }

    /// <summary>A left-to-right run inside Arabic text: without the isolate, 15/12/2026 may print reordered.</summary>
    private static string Ltr(string v) => $"\u2066{v}\u2069";
}
