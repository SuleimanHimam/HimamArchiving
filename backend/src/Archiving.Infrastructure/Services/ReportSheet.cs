using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using QuestPDF.Fluent;

namespace Archiving.Infrastructure.Services;

/// <summary>A report as rows: what is printed and what is exported are the same. Cells are text, whole or decimal
/// numbers, or dates; null is left blank.</summary>
internal sealed record ReportSheet(string Title, IReadOnlyList<(string Label, string Value)> Filters,
    IReadOnlyList<(string Title, float Width)> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, string? Summary = null)
{
    /// <summary>The official printed page.</summary>
    public byte[] ToPdf(OfficialHead head, PrintStamp stamp) => OfficialPdf.Render(c => c.Column(col =>
    {
        col.Spacing(8);
        col.Item().Element(x => OfficialPdf.Header(x, head));
        col.Item().AlignCenter().Text(Title).Bold().FontSize(15);
        if (Filters.Count > 0) col.Item().AlignCenter().Text(string.Join("   ·   ", Filters.Select(f => $"{f.Label}: {f.Value}"))).FontSize(10);
        if (Rows.Count == 0) col.Item().AlignCenter().PaddingVertical(20).Text("لا توجد بيانات");
        else col.Item().Element(x => OfficialPdf.Table(x, Columns, Rows.Select(r => (IReadOnlyList<string>)r.Select(Printed).ToList()).ToList()));
        if (Summary is not null) col.Item().Text(Summary).SemiBold();
    }), f => OfficialPdf.PagedFooter(f, stamp), landscape: Columns.Count > 6);

    private static string Printed(object? v) => v switch
    {
        null => string.Empty,
        decimal d => OfficialPdf.Number(d),
        int i => OfficialPdf.Number(i),
        DateOnly d => OfficialPdf.Day(d),
        _ => v.ToString() ?? string.Empty,
    };

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>
    /// The same report as an Excel workbook of one sheet, right to left. Written by hand: it needs five small parts
    /// and no library. Text goes in as text, so a value that starts with "=" is never run as a formula.
    /// </summary>
    public byte[] ToXlsx()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Part(zip, "[Content_Types].xml", w =>
            {
                w.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
                Element(w, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
                Element(w, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"));
                Element(w, "Override", ("PartName", "/xl/worksheets/sheet1.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"));
                Element(w, "Override", ("PartName", "/xl/styles.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"));
                w.WriteEndElement();
            });
            Part(zip, "_rels/.rels", w => Relationships(w, ("rId1", $"{Rel}/officeDocument", "xl/workbook.xml")));
            Part(zip, "xl/_rels/workbook.xml.rels", w => Relationships(w, ("rId1", $"{Rel}/worksheet", "worksheets/sheet1.xml"), ("rId2", $"{Rel}/styles", "styles.xml")));
            Part(zip, "xl/workbook.xml", w =>
            {
                w.WriteStartElement("workbook", Main);
                w.WriteStartElement("sheets");
                w.WriteStartElement("sheet");
                w.WriteAttributeString("name", "تقرير");
                w.WriteAttributeString("sheetId", "1");
                w.WriteAttributeString("r", "id", Rel, "rId1");
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
            });
            // Style 0 plain, 1 bold.
            Part(zip, "xl/styles.xml", w => w.WriteRaw($"""
                <styleSheet xmlns="{Main}"><fonts count="2"><font><sz val="11"/><name val="Arial"/></font><font><b/><sz val="11"/><name val="Arial"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
                """));
            Part(zip, "xl/worksheets/sheet1.xml", Worksheet);
        }
        return buffer.ToArray();
    }

    private void Worksheet(XmlWriter w)
    {
        w.WriteStartElement("worksheet", Main);
        w.WriteStartElement("sheetViews");
        Element(w, "sheetView", ("rightToLeft", "1"), ("workbookViewId", "0"));
        w.WriteEndElement();
        w.WriteStartElement("cols");
        for (var i = 0; i < Columns.Count; i++)
            Element(w, "col", ("min", $"{i + 1}"), ("max", $"{i + 1}"), ("width", (Columns[i].Width * 10 + 4).ToString(CultureInfo.InvariantCulture)), ("customWidth", "1"));
        w.WriteEndElement();
        w.WriteStartElement("sheetData");
        Row(w, [Title], bold: true);
        foreach (var f in Filters) Row(w, [$"{f.Label}: {f.Value}"]);
        Row(w, []);
        Row(w, Columns.Select(c => (object?)c.Title).ToList(), bold: true);
        foreach (var r in Rows) Row(w, r);
        if (Summary is not null) { Row(w, []); Row(w, [Summary], bold: true); }
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void Row(XmlWriter w, IReadOnlyList<object?> cells, bool bold = false)
    {
        w.WriteStartElement("row");
        foreach (var v in cells)
        {
            w.WriteStartElement("c");
            if (bold) w.WriteAttributeString("s", "1");
            if (v is decimal or int) w.WriteElementString("v", Convert.ToString(v, CultureInfo.InvariantCulture));
            else if (v is not null)
            {
                w.WriteAttributeString("t", "inlineStr");
                w.WriteStartElement("is");
                w.WriteElementString("t", Clean(v is DateOnly d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : v.ToString() ?? string.Empty));
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    /// <summary>Without what XML cannot hold, and without the marks that only steer printed text.</summary>
    private static string Clean(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes())
            if (r.Value is not (0x2066 or 0x2069) && (r.Value > 0xFFFF || XmlConvert.IsXmlChar((char)r.Value))) b.Append(r.ToString());
        return b.ToString();
    }

    private static void Relationships(XmlWriter w, params (string Id, string Type, string Target)[] all)
    {
        w.WriteStartElement("Relationships", PackageRel);
        foreach (var r in all) Element(w, "Relationship", ("Id", r.Id), ("Type", r.Type), ("Target", r.Target));
        w.WriteEndElement();
    }

    private static void Element(XmlWriter w, string name, params (string Name, string Value)[] attributes)
    {
        w.WriteStartElement(name);
        foreach (var a in attributes) w.WriteAttributeString(a.Name, a.Value);
        w.WriteEndElement();
    }

    private static void Part(ZipArchive zip, string path, Action<XmlWriter> write)
    {
        using var stream = zip.CreateEntry(path).Open();
        using var w = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        w.WriteStartDocument(true);
        write(w);
    }
}
