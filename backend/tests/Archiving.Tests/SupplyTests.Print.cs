using System.IO.Compression;
using System.Xml.Linq;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Supply;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>What supply prints and exports (QA 69).</summary>
public sealed partial class SupplyTests
{
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static bool IsPdf(byte[] b) => b.AsSpan(0, 4).SequenceEqual("%PDF"u8);

    /// <summary>The cells of an exported workbook, row by row; a number keeps its "v".</summary>
    private static List<List<string>> Cells(byte[] xlsx)
    {
        using var zip = new ZipArchive(new MemoryStream(xlsx));
        foreach (var part in zip.Entries) { using var s = part.Open(); XDocument.Load(s); }   // every part is well formed
        using var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        return XDocument.Load(sheet).Descendants(Sheet + "row")
            .Select(r => r.Elements(Sheet + "c").Select(c => c.Element(Sheet + "v") is { } v ? $"v{v.Value}" : c.Value).ToList()).ToList();
    }

    [Fact]
    public async Task A_document_prints_whatever_its_kind_and_stage()
    {
        var f = NewDb();
        var received = await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var draft = (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Paper.Id, 1)]))).Value!;
        foreach (var id in new[] { received.Id, draft.Id })
        {
            var file = (await docs.PrintAsync(id)).Value!;
            Assert.True(IsPdf(file.Content));
            Assert.EndsWith(".pdf", file.FileName);
        }
        Assert.False((await Documents(f.Db, new Scope(false)).PrintAsync(999)).Succeeded);

        // Long names, unbroken runs and many rows: more pages, never a failure.
        var run = new string('ط', 150);
        var lines = Enumerable.Range(1, 120).Select(i => new DocumentLineDto(i, 1, run, "FixedAsset", run, i, i, run, run, null, "Good", 1_234_567.89m, null, null, null, null, run, run)).ToList();
        foreach (var type in Enum.GetValues<DocumentType>())
            Assert.True(IsPdf(SupplyDocumentPdf.Render(
                received with { Status = "Submitted", Title = run, Notes = run, RecipientName = run, Supplier = run, Lines = lines }, type,
                new OfficialHead(run, run, "<svg/>"u8.ToArray()), [new ApprovalStepDto(run, run, "Approved", DateTime.UtcNow, run)],
                [("أمين المستودع", run), ("المستلم", null), ("عضو", run), ("عضو", run)], new PrintStamp(run, DateTime.UtcNow))));
    }

    [Theory]
    [InlineData("balances")]
    [InlineData("item-card")]
    [InlineData("consumption")]
    [InlineData("maintenance")]
    [InlineData("stagnant")]
    [InlineData("custody")]
    public async Task A_report_prints_and_exports(string report)
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var q = new ReportFileQuery(ItemId: f.Paper.Id, EmployeeId: f.Staff.Id, From: new(2026, 1, 1), To: new(2027, 12, 31));
        Assert.True(IsPdf((await Stock(f.Db).ReportFileAsync(report, q)).Value!.Content));
        var xlsx = (await Stock(f.Db).ReportFileAsync(report, q with { Format = "xlsx" })).Value!;
        Assert.EndsWith(".xlsx", xlsx.FileName);
        Assert.NotEmpty(Cells(xlsx.Content));
    }

    [Fact]
    public async Task An_exported_report_carries_its_numbers_as_numbers()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var rows = Cells((await Stock(f.Db).ReportFileAsync("balances", new ReportFileQuery("xlsx", W1))).Value!.Content);
        Assert.Equal("أرصدة المستودعات", rows[0].Single());
        Assert.Contains(rows, r => r.Contains("ورق تجريبي") && r.Contains("v20"));
        Assert.All(rows.SelectMany(r => r), c => Assert.DoesNotContain(c, x => (int)x is 0x2066 or 0x2069));
    }

    [Fact]
    public void Text_is_exported_as_text_and_odd_characters_are_dropped()
    {
        var sheet = new ReportSheet("=1+1", [], [("أ", 1), ("ب", 1)], [["=cmd()", 1.5m], ["a\u0001b<&>\U0001F600", null]]);
        var rows = Cells(sheet.ToXlsx());
        Assert.Equal(["=1+1"], rows[0]);
        Assert.Contains(rows, r => r.SequenceEqual(["=cmd()", "v1.5"]));
        Assert.Contains(rows, r => r.FirstOrDefault() == "ab<&>\U0001F600");
        using var zip = new ZipArchive(new MemoryStream(sheet.ToXlsx()));
        using var s = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        Assert.Empty(XDocument.Load(s).Descendants(Sheet + "f"));   // no formulas
    }

    [Fact]
    public async Task A_report_asked_for_wrongly_says_so()
    {
        var f = NewDb();
        Assert.Equal("التقرير غير موجود", (await Stock(f.Db).ReportFileAsync("payroll", new ReportFileQuery())).Error);
        Assert.Equal("اختر الصنف", (await Stock(f.Db).ReportFileAsync("item-card", new ReportFileQuery())).Error);
        Assert.Equal("الفترة غير صالحة", (await Stock(f.Db).ReportFileAsync("consumption", new ReportFileQuery(From: new(2026, 2, 1), To: new(2026, 1, 1)))).Error);
        Assert.False((await Stock(f.Db).ReportFileAsync("custody", new ReportFileQuery())).Succeeded);
    }

    [Fact]
    public async Task Stagnant_items_follow_the_days_asked_for()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        foreach (var m in await f.Db.StockMovements.ToListAsync()) m.MovementDate = SupplyCommon.Today().AddDays(-30);
        await f.Db.SaveChangesAsync();
        Assert.Equal((180, 0), ((await Stock(f.Db).StagnantReportAsync()).Days, (await Stock(f.Db).StagnantReportAsync()).Items.Count));   // the default
        Assert.NotEmpty((await Stock(f.Db).StagnantReportAsync(20)).Items);
        Assert.Equal(1, (await Stock(f.Db).StagnantReportAsync(-5)).Days);
    }
}
