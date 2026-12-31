using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>One employee's first sign-in: their employee number and the one-time password made for them.</summary>
internal sealed record CredentialSlip(string Number, string Name, string Unit, string Password);

/// <summary>
/// The one-time passwords of a staff upload as slips to cut apart, one per employee, so each person is handed only their own.
/// Rendered once, for the upload that made the accounts, and never stored: losing it means resetting the password.
/// </summary>
internal static class CredentialSlipsPdf
{
    public static byte[] Render(IReadOnlyList<CredentialSlip> slips, DateOnly expiresOn, OfficialHead head, PrintStamp stamp) => OfficialPdf.Render(
        c => c.Column(col =>
        {
            col.Spacing(8);
            col.Item().Element(x => OfficialPdf.Header(x, head));
            col.Item().AlignCenter().Text("بيانات الدخول الأولى للموظفين").Bold().FontSize(14);
            col.Item().Text("سرّي. قصّ القسائم وسلّم كل موظف قسيمته وحده، ثم أتلف ما يبقى من الورقة.").FontSize(9.5f);
            foreach (var s in slips)
                col.Item().ShowEntire().BorderTop(.75f).PaddingTop(8).Column(slip =>
                {
                    slip.Spacing(3);
                    slip.Item().Text(s.Name).Bold();
                    slip.Item().Text(s.Unit).FontSize(9.5f);
                    slip.Item().Row(r =>
                    {
                        r.Spacing(18);
                        r.RelativeItem().Element(x => Typed(x, "اسم المستخدم (الرقم الوظيفي)", s.Number));
                        r.RelativeItem().Element(x => Typed(x, "كلمة المرور المؤقتة", s.Password));
                    });
                    slip.Item().Text($"تُستخدم مرة واحدة حتى {OfficialPdf.Day(expiresOn)}. عند أول دخول يطلب النظام كلمة مرور جديدة تختارها أنت ولا يعرفها غيرك.")
                        .FontSize(9);
                });
        }),
        foot => OfficialPdf.PagedFooter(foot, stamp));

    /// <summary>Something the employee types exactly as printed. Each character is laid out on its own, left to right and
    /// spaced, so the order on paper never rests on how mixed letters, digits and symbols are resolved on a right-to-left
    /// page, and no two characters run together. (A PDF reader's extracted text of such a value is not in printed order.)</summary>
    private static void Typed(IContainer c, string label, string value) => c.Row(r =>
    {
        r.AutoItem().Text($"{label}:").SemiBold();
        r.RelativeItem().PaddingRight(4).BorderBottom(.5f).BorderColor(Colors.Grey.Darken1).MinHeight(16)
            .ContentFromLeftToRight().AlignLeft().Row(chars =>
            {
                chars.Spacing(1.5f);
                foreach (var ch in value) chars.AutoItem().Text(ch.ToString()).FontSize(12);
            });
    });
}
