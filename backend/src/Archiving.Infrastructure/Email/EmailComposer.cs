using System.Net;
using System.Text;

namespace Archiving.Infrastructure.Email;

public sealed record EmailMessage(string To, string? ToName, string Subject, string Html, string Text);

/// <summary>One notification as an Arabic e-mail. Every value is text from the database, so all of it is encoded.</summary>
public static class EmailComposer
{
    private const string DefaultColor = "#1B4C9E";   // mail clients have no design tokens; the institution's colour overrides it
    private const string Footer = "رسالة آلية من النظام، لا ترد عليها.";

    public static EmailMessage Compose(string to, string? toName, string title, string? body, string? link,
        string institution, string? color)
    {
        var subject = new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (subject.Length > 200) subject = subject[..200];
        var accent = IsHex(color) ? color! : DefaultColor;

        var html = new StringBuilder()
            .Append("<!DOCTYPE html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"></head>")
            .Append("<body style=\"margin:0;padding:24px;background:#f4f5f7;font-family:Tahoma,Arial,sans-serif;direction:rtl;text-align:right\">")
            .Append("<div style=\"max-width:560px;margin:0 auto;background:#fff;border:1px solid #e2e4e8;border-radius:8px;overflow:hidden\">")
            .Append("<div style=\"background:").Append(accent).Append(";color:#fff;padding:14px 20px;font-weight:bold\">").Append(E(institution)).Append("</div>")
            .Append("<div style=\"padding:20px;color:#222;font-size:15px;line-height:1.8\">");
        if (!string.IsNullOrWhiteSpace(toName)) html.Append("<p style=\"margin:0 0 12px\">").Append(E(toName)).Append("، تحية طيبة</p>");
        html.Append("<p style=\"margin:0 0 8px;font-weight:bold\">").Append(E(title)).Append("</p>");
        if (!string.IsNullOrWhiteSpace(body)) html.Append("<p style=\"margin:0 0 16px\">").Append(E(body).Replace("\n", "<br>")).Append("</p>");
        if (link is not null)
            html.Append("<p style=\"margin:0 0 16px\"><a href=\"").Append(E(link)).Append("\" style=\"display:inline-block;background:").Append(accent)
                .Append(";color:#fff;text-decoration:none;padding:10px 18px;border-radius:6px\">فتح في النظام</a></p>");
        html.Append("</div><div style=\"padding:12px 20px;border-top:1px solid #e2e4e8;color:#777;font-size:12px\">")
            .Append(Footer).Append("</div></div></body></html>");

        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(toName)) text.Append(toName).Append("، تحية طيبة\n\n");
        text.Append(title).Append('\n');
        if (!string.IsNullOrWhiteSpace(body)) text.Append(body).Append('\n');
        if (link is not null) text.Append('\n').Append(link).Append('\n');
        text.Append('\n').Append(Footer).Append('\n');

        return new EmailMessage(to, toName, subject, html.ToString(), text.ToString());
    }

    private static string E(string? v) => WebUtility.HtmlEncode(v ?? string.Empty);

    private static bool IsHex(string? c) => c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit);
}
