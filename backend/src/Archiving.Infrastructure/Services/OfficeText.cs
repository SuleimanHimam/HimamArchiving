using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Archiving.Infrastructure.Services;

/// <summary>The words inside .docx and .xlsx, without a library. Null when the file is not what its name says.</summary>
internal static partial class OfficeText
{
    private const int MaxChars = 5_000_000;
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    [GeneratedRegex(@"^word/(document|header\d*|footer\d*|footnotes|endnotes)\.xml$")]
    private static partial Regex Parts();

    public static string? Docx(byte[] file)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            // The body first: it is what a snippet should come from.
            var parts = zip.Entries.Where(e => Parts().IsMatch(e.FullName)).OrderBy(e => e.FullName != "word/document.xml").ThenBy(e => e.FullName).ToList();
            if (parts.Count == 0) return null;
            var text = new StringBuilder();
            foreach (var part in parts)
                foreach (var p in XlsxReader.Part(zip, part.FullName).Descendants(Word + "p"))
                {
                    // A word may be cut into several runs by its formatting, so they are joined with nothing between them.
                    foreach (var e in p.Descendants().Where(e => e.Ancestors(Word + "p").First() == p))
                        text.Append(e.Name == Word + "t" ? e.Value : e.Name == Word + "tab" || e.Name == Word + "br" ? " " : "");
                    text.Append('\n');
                    if (text.Length > MaxChars) return text.ToString(0, MaxChars);
                }
            return text.ToString().Trim();
        }
        catch (Exception e) when (e is InvalidDataException or XmlException) { return null; }
    }

    public static string? Xlsx(byte[] file)
    {
        if (XlsxReader.Read(new MemoryStream(file)) is not { } sheets) return null;
        var text = new StringBuilder();
        foreach (var sheet in sheets)
        {
            text.Append(sheet.Name).Append('\n');
            foreach (var (_, cells) in sheet.Rows)
            {
                text.AppendJoin(" | ", cells.OrderBy(c => c.Key).Select(c => c.Value.Code)).Append('\n');
                if (text.Length > MaxChars) return text.ToString(0, MaxChars);
            }
        }
        return text.ToString().Trim();
    }
}
