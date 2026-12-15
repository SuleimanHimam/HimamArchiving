using Archiving.Application.Features.Supply;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Archiving.Tests;

/// <summary>The item catalogue from a workbook: checked first, each bad row on its own, nothing registered changed unasked.</summary>
public sealed partial class SupplyTests
{
    private static readonly string[] ItemHeadings = ["رمز المادة *", "اسم المادة *", "النوع *", "التصنيف *", "وحدة القياس *", "حد إعادة الطلب"];

    private static ItemImportService ItemImport(Fixture f) => new(f.Db,
        new SupplyCatalogService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter()), new NoopAuditWriter(), NullLogger<ItemImportService>.Instance);

    /// <summary>With a title line above the headings, as a list printed from another system has.</summary>
    private static async Task<Archiving.Application.Common.Models.Result<ItemImportResult>> ImportItemsAsync(Fixture f, object?[][] rows, bool dryRun = false,
        bool update = false, string? kind = null, string[]? headings = null)
    {
        var sheet = new ReportSheet("كشف المواد", [], (headings ?? ItemHeadings).Select(h => (h, 2f)).ToList(), rows);
        using var file = new MemoryStream(sheet.ToXlsx());
        return await ItemImport(f).ImportAsync(file, new ItemImportOptions(update, kind, dryRun));
    }

    [Fact]
    public async Task A_check_writes_nothing_and_the_import_adds_items_with_their_new_categories()
    {
        var f = NewDb();
        object?[][] rows =
        [
            ["330362", "ريشة باطون", "مستلزم صيانة", "عدد", "حبة", 5],
            [330201, "فرشاة دهان", "مستلزمات الصيانة", "عُدد", "حبة", null],       // a number, and the same category written otherwise
            ["٤٠٠١٢", "ماوس", "مستهلك", "قرطاسيه", "حبة", "٣"],                    // Arabic digits, a category already there
            ["60017", "مكيف 1 طن", "عهدة", "أجهزة", "جهاز", null],
        ];
        var check = (await ImportItemsAsync(f, rows, dryRun: true)).Value!;
        Assert.Equal((true, 4, 4, 0, 0), (check.DryRun, check.Rows, check.Added, check.Failed, check.Unchanged));
        Assert.Equal([new ItemImportCategory("عدد", "MaintenanceSupply", 2)], check.NewCategories);
        Assert.Equal(3, await f.Db.Items.CountAsync());
        Assert.Equal(3, await f.Db.ItemCategories.CountAsync());

        Assert.Equal(4, (await ImportItemsAsync(f, rows)).Value!.Added);
        var items = await f.Db.Items.AsNoTracking().Include(i => i.Category).ToDictionaryAsync(i => i.Code);
        Assert.Equal((ItemKind.MaintenanceSupply, 5m, "حبة", "عدد"), (items["330362"].Kind, items["330362"].ReorderLevel, items["330362"].Unit, items["330362"].Category.Name));
        Assert.Equal(items["330362"].CategoryId, items["330201"].CategoryId);
        Assert.Equal("CAT-001", items["330201"].Category.Code);
        Assert.Equal((f.Paper.CategoryId, 3m), (items["40012"].CategoryId, items["40012"].ReorderLevel));
        Assert.Equal(ItemKind.FixedAsset, items["60017"].Kind);

        // Uploaded again: nothing twice.
        var again = (await ImportItemsAsync(f, rows)).Value!;
        Assert.Equal((0, 0, 4, 0), (again.Added, again.Updated, again.Unchanged, again.Failed));
        Assert.Empty(again.Issues);
    }

    [Fact]
    public async Task A_bad_row_is_named_and_does_not_hold_the_rest()
    {
        var f = NewDb();
        var r = (await ImportItemsAsync(f,
        [
            ["A1", "تايمر", "مستلزم صيانة", "كهرباء", "حبة", null],
            ["A1", "تايمر آخر", "مستلزم صيانة", "كهرباء", "حبة", null],            // the code again
            ["A2", "تايمر", "مستلزم صيانة", "كهرباء", "حبة", null],                // the name again: told, and added
            ["A3", "بلا وحدة", "مستهلك", "تنظيف", null, null],
            ["A4", "نوع غريب", "شيء", "تنظيف", "حبة", null],
            ["A5", "بلا نوع", null, "تنظيف", "حبة", null],
            ["A6", "حد خاطئ", "مستهلك", "تنظيف", "حبة", "كثير"],
            [null, "بلا رمز", "مستهلك", "تنظيف", "حبة", null],
            [new string('9', 33), "رمز طويل", "مستهلك", "تنظيف", "حبة", null],
            ["مثال", "سطر القالب", "مستهلك", "قرطاسية", "رزمة", 20],
        ])).Value!;
        Assert.Equal((9, 2, 7), (r.Rows, r.Added, r.Failed));
        Assert.Equal(["كهرباء"], r.NewCategories.Select(c => c.Name));   // the category of failed rows is not left behind
        Assert.DoesNotContain(await f.Db.ItemCategories.ToListAsync(), c => c.Name == "تنظيف");
        string Why(string code, bool error = true) => Assert.Single(r.Issues, i => i.Code == code && i.IsError == error).Message;
        Assert.Contains("مكرر", Why("A1"));
        Assert.Contains("A1", Why("A2", error: false));
        Assert.Contains("وحدة القياس", Why("A3"));
        Assert.Contains("غير معروف", Why("A4"));
        Assert.Contains("النوع", Why("A5"));
        Assert.Contains("رقماً", Why("A6"));
        Assert.Contains("رمز المادة", Why(""));
        Assert.Contains("32", Why(new string('9', 33)));
    }

    [Fact]
    public async Task What_is_registered_changes_only_when_asked_and_an_empty_cell_clears_nothing()
    {
        var f = NewDb();
        object?[][] rows = [["I-2", "ورق تصوير", null, null, null, null]];
        var kept = (await ImportItemsAsync(f, rows)).Value!;
        Assert.Equal((0, 1), (kept.Updated, kept.Unchanged));
        Assert.Contains("الاسم", Assert.Single(kept.Issues).Message);
        Assert.Equal("ورق تجريبي", (await f.Db.Items.AsNoTracking().SingleAsync(i => i.Code == "I-2")).Name);

        Assert.Equal(1, (await ImportItemsAsync(f, rows, update: true)).Value!.Updated);
        var paper = await f.Db.Items.AsNoTracking().SingleAsync(i => i.Code == "I-2");
        Assert.Equal(("ورق تصوير", "رزمة", 5m, f.Paper.CategoryId), (paper.Name, paper.Unit, paper.ReorderLevel, paper.CategoryId));
    }

    [Fact]
    public async Task An_item_with_movements_keeps_its_kind()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var r = (await ImportItemsAsync(f, [["I-2", "ورق تجريبي", "أصل ثابت", "أجهزة", "رزمة", null]], update: true)).Value!;
        Assert.Equal((0, 1), (r.Updated, r.Failed));
        Assert.Contains("حركات", Assert.Single(r.Issues).Message);
    }

    [Fact]
    public async Task The_warehouses_own_headings_are_read_and_the_kind_can_be_said_once_for_the_file()
    {
        var f = NewDb();
        string[] headings = ["رمز المادة", "اسم المادة", "التصنيف", "الوحدة", "الكمية"];
        object?[][] rows = [["90112", "مكعبات سم", "مكافحة", "علبة", 7]];
        Assert.Equal(1, (await ImportItemsAsync(f, rows, dryRun: true, headings: headings)).Value!.Failed);
        var r = (await ImportItemsAsync(f, rows, kind: "Consumable", headings: headings)).Value!;
        Assert.Equal((1, 0), (r.Added, r.Failed));
        Assert.Equal(["الكمية"], r.NotStored);
        Assert.False(await f.Db.StockMovements.AnyAsync());

        Assert.Contains("وحدة القياس", (await ImportItemsAsync(f, rows, headings: ["رمز المادة", "اسم المادة", "التصنيف", "ملاحظة", "الكمية"])).Error);
        Assert.Contains("رمز المادة", (await ImportItemsAsync(f, rows, headings: ["1", "2", "3", "4", "5"])).Error);
        Assert.False((await ImportItemsAsync(f, rows, kind: "Nothing", headings: headings)).Succeeded);
        using var junk = new MemoryStream("ليس ملف Excel"u8.ToArray());
        Assert.Contains("Excel", (await ItemImport(f).ImportAsync(junk, new ItemImportOptions(false, null, true))).Error);
    }

    [Fact]
    public async Task A_stopped_category_is_not_written_into()
    {
        var f = NewDb();
        (await f.Db.ItemCategories.SingleAsync(c => c.Name == "قرطاسية")).IsActive = false;
        await f.Db.SaveChangesAsync();
        var r = (await ImportItemsAsync(f, [["N1", "قلم", "مستهلك", "قرطاسية", "حبة", null]])).Value!;
        Assert.Equal((0, 1), (r.Added, r.Failed));
        Assert.Contains("موقوف", Assert.Single(r.Issues).Message);
    }

    [Fact]
    public async Task A_category_registered_under_another_kind_is_pointed_out_once()
    {
        var f = NewDb();
        var r = (await ImportItemsAsync(f, [["N1", "قلم", "مستلزم صيانة", "قرطاسية", "حبة", null], ["N2", "دفتر", "مستلزم صيانة", "قرطاسية", "حبة", null]], dryRun: true)).Value!;
        Assert.Equal(2, r.Added);
        Assert.Contains("بنوع آخر", Assert.Single(r.Issues).Message);
    }

    [Fact]
    public async Task The_template_is_read_by_the_import()
    {
        var f = NewDb();
        using var template = new MemoryStream(ItemImport(f).Template());
        Assert.Contains("لا توجد مواد", (await ItemImport(f).ImportAsync(template, new ItemImportOptions(false, null, true))).Error);
    }
}
