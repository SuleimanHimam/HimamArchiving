using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Archiving.Infrastructure.Services;

/// <summary>A cell as it was typed. <see cref="IsNumber"/>: Excel holds it as a number, which is also how it holds a date.</summary>
internal readonly record struct XlsxCell(string Text, bool IsNumber)
{
    /// <summary>The cell as a code or a number of somebody: Latin digits, and 1.23E+8 and 123.0 as 123000000 and 123.</summary>
    public string Code => ArabicText.Digits(IsNumber && decimal.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
        && v == decimal.Truncate(v) ? v.ToString("0", CultureInfo.InvariantCulture) : Text);
}

internal sealed record XlsxSheet(string Name, IReadOnlyList<(int Number, IReadOnlyDictionary<int, XlsxCell> Cells)> Rows);

/// <summary>
/// The sheets of an .xlsx workbook as text: the reading half of what <see cref="ReportSheet"/> writes, without a library.
/// The file comes from outside, so what it may unpack to is bounded and its XML may not refer to anything.
/// </summary>
internal static class XlsxReader
{
    private const long MaxPart = 60_000_000;
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>Null when the file is not a workbook this can read.</summary>
    public static IReadOnlyList<XlsxSheet>? Read(Stream file)
    {
        try
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var workbook = Part(zip, "xl/workbook.xml");
            var targets = Part(zip, "xl/_rels/workbook.xml.rels").Root!.Elements()
                .ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
            var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? []
                : Part(zip, "xl/sharedStrings.xml").Root!.Elements(Main + "si").Select(Text).ToList();

            var sheets = new List<XlsxSheet>();
            foreach (var s in workbook.Root!.Element(Main + "sheets")!.Elements(Main + "sheet"))
            {
                var target = targets[(string)s.Attribute(Rel + "id")!];
                var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
                sheets.Add(new XlsxSheet((string?)s.Attribute("name") ?? string.Empty, Rows(Part(zip, path), shared)));
            }
            return sheets;
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or NullReferenceException or KeyNotFoundException
            or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static List<(int, IReadOnlyDictionary<int, XlsxCell>)> Rows(XDocument sheet, List<string> shared)
    {
        var rows = new List<(int, IReadOnlyDictionary<int, XlsxCell>)>();
        var number = 0;
        foreach (var row in sheet.Root!.Element(Main + "sheetData")!.Elements(Main + "row"))
        {
            number = (int?)row.Attribute("r") ?? number + 1;
            var cells = new Dictionary<int, XlsxCell>();
            var column = -1;
            foreach (var c in row.Elements(Main + "c"))
            {
                column = (string?)c.Attribute("r") is { } reference ? Column(reference) : column + 1;
                var type = (string?)c.Attribute("t");
                var text = type switch
                {
                    "s" => shared[int.Parse(c.Element(Main + "v")!.Value, CultureInfo.InvariantCulture)],
                    "inlineStr" => c.Element(Main + "is") is { } inline ? Text(inline) : string.Empty,
                    "e" => string.Empty,   // a formula that failed
                    _ => c.Element(Main + "v")?.Value ?? string.Empty,
                };
                if (text.Trim().Length > 0) cells[column] = new XlsxCell(text.Trim(), type is null or "n");
            }
            if (cells.Count > 0) rows.Add((number, cells));
        }
        return rows;
    }

    /// <summary>A string may be split into runs by its formatting; phonetic hints are not part of it.</summary>
    private static string Text(XElement e) =>
        string.Concat(e.Descendants(Main + "t").Where(t => t.Parent!.Name != Main + "rPh").Select(t => t.Value));

    /// <summary>"C7" → 2.</summary>
    private static int Column(string reference)
    {
        var n = 0;
        foreach (var c in reference.TakeWhile(char.IsAsciiLetter)) n = checked(n * 26 + (char.ToUpperInvariant(c) - 'A' + 1));
        return n - 1;
    }

    internal static XDocument Part(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path) ?? throw new InvalidDataException(path);
        if (entry.Length > MaxPart) throw new InvalidDataException("too large");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPart,
        });
        return XDocument.Load(reader);
    }
}
