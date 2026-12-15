using System.Globalization;
using Archiving.Domain.Supply;

namespace Archiving.Infrastructure.Services.Supply;

/// <summary>
/// The item catalogue as a workbook. The columns are found by their titles, in any order and under any of the names in use,
/// so the warehouse's own list can be uploaded with the missing columns added. Every sheet that has them is read.
/// </summary>
internal sealed class ItemSheet
{
    private const int MaxRows = 10_000;
    private const int HeadingWithin = 15;

    /// <summary>Code of the filled-in example row of the template, left out if somebody forgot to delete it.</summary>
    private const string Example = "مثال";

    private static readonly string[] Code = ["رمز المادة", "رمز الصنف", "الرمز"], Name = ["اسم المادة", "اسم الصنف", "الاسم"],
        Kind = ["النوع", "نوع المادة", "نوع الصنف"], Category = ["التصنيف", "الفئة", "تصنيف المادة"], Unit = ["وحدة القياس", "الوحدة"],
        Reorder = ["حد إعادة الطلب", "حد الطلب"], Min = ["الحد الأدنى"], Life = ["العمر الإنتاجي"], Warranty = ["مدة الضمان"];

    private static readonly string[][] Known = [Code, Name, Kind, Category, Unit, Reorder, Min, Life, Warranty];

    private static readonly Dictionary<string, ItemKind> Kinds = new (string Text, ItemKind Kind)[]
    {
        ("مستهلك", ItemKind.Consumable), ("مستهلكات", ItemKind.Consumable), ("مواد مستهلكة", ItemKind.Consumable), ("مادة مستهلكة", ItemKind.Consumable),
        ("مستلزم صيانة", ItemKind.MaintenanceSupply), ("مستلزمات صيانة", ItemKind.MaintenanceSupply), ("مستلزمات الصيانة", ItemKind.MaintenanceSupply),
        ("أصل ثابت", ItemKind.FixedAsset), ("أصول ثابتة", ItemKind.FixedAsset), ("عهدة", ItemKind.FixedAsset), ("عهد", ItemKind.FixedAsset),
    }.ToDictionary(x => ArabicText.Key(x.Text), x => x.Kind);

    /// <summary>KindUnknown: a type is written and is none of the three, which is said among the problems.</summary>
    public sealed record Row(string Sheet, int Line, string Code, string Name, ItemKind? Kind, bool KindUnknown, string? Category, string? Unit,
        decimal? Reorder, decimal? Min, int? Life, int? Warranty, IReadOnlyList<string> Problems);

    public required IReadOnlyList<Row> Rows { get; init; }
    /// <summary>Filled columns the catalogue has no place for, quantities above all.</summary>
    public required IReadOnlyList<string> NotStored { get; init; }

    public static (ItemSheet? Sheet, string? Error) Parse(Stream file)
    {
        if (XlsxReader.Read(file) is not { } sheets) return (null, "الملف ليس ملف Excel صالحاً. احفظه بصيغة xlsx وأعد المحاولة");
        var rows = new List<Row>();
        var notStored = new List<string>();
        var found = false;
        foreach (var sheet in sheets)
        {
            // A list taken out of another system often has a title or a logo above its headings.
            var top = sheet.Rows.Take(HeadingWithin).Select((r, i) => (Index: i, Columns: Headings(r.Cells)))
                .FirstOrDefault(h => h.Columns.ContainsKey(Code[0]) && h.Columns.ContainsKey(Name[0]));
            if (top.Columns is null) continue;
            found = true;
            var missing = new[] { Category, Unit }.Where(c => !top.Columns.ContainsKey(c[0])).Select(c => c[0]).ToList();
            if (missing.Count > 0) return (null, $"أعمدة ناقصة في ورقة «{sheet.Name}»: {string.Join("، ", missing)}");

            var below = sheet.Rows.Skip(top.Index + 1).ToList();
            rows.AddRange(below.Select(r => Parse(sheet.Name, r.Number, r.Cells, top.Columns))
                .Where(r => ArabicText.Key(r.Code) != ArabicText.Key(Example)));
            var used = top.Columns.Values.ToHashSet();
            notStored.AddRange(sheet.Rows[top.Index].Cells.Where(c => !used.Contains(c.Key) && below.Any(r => r.Cells.ContainsKey(c.Key))).Select(c => c.Value.Text));
        }
        if (!found) return (null, $"لم نجد عمودي «{Code[0]}» و«{Name[0]}» في الملف");
        if (rows.Count == 0) return (null, "لا توجد مواد في الملف");
        if (rows.Count > MaxRows) return (null, $"أكثر من {MaxRows} مادة في الملف. قسّمه على أكثر من ملف");
        return (new ItemSheet { Rows = rows, NotStored = notStored.Distinct().ToList() }, null);
    }

    /// <summary>The known columns of a row of headings, by the first of their names.</summary>
    private static Dictionary<string, int> Headings(IReadOnlyDictionary<int, XlsxCell> cells)
    {
        var columns = new Dictionary<string, int>();
        foreach (var (index, cell) in cells.OrderBy(c => c.Key))
        {
            // Without its star and without what is explained between brackets.
            var title = ArabicText.Key(cell.Text.Split('(')[0].Replace("*", ""));
            if (Known.FirstOrDefault(names => names.Any(n => ArabicText.Key(n) == title)) is { } names) columns.TryAdd(names[0], index);
        }
        return columns;
    }

    private static Row Parse(string sheet, int line, IReadOnlyDictionary<int, XlsxCell> cells, Dictionary<string, int> columns)
    {
        var problems = new List<string>();
        XlsxCell? Cell(string[] names) => columns.TryGetValue(names[0], out var i) && cells.TryGetValue(i, out var c) ? c : null;

        decimal? Amount(string[] names)
        {
            if (Cell(names) is not { } c) return null;
            if (decimal.TryParse(ArabicText.Digits(c.Text).Replace('٫', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                && v is >= 0 and < 1_000_000_000) return decimal.Round(v, 3);
            problems.Add($"«{names[0]}» ليس رقماً صالحاً");
            return null;
        }

        int? Months(string[] names)
        {
            if (Amount(names) is not { } v) return null;
            if (v == decimal.Truncate(v) && v <= 1200) return (int)v;
            problems.Add($"«{names[0]}» عدد أشهر صحيح لا يزيد عن 1200");
            return null;
        }

        ItemKind? kind = null;
        if (Cell(Kind)?.Text is { } text)
        {
            if (Kinds.TryGetValue(ArabicText.Key(text), out var k)) kind = k;
            else problems.Add($"النوع «{text}» غير معروف. المقبول: مستهلك، مستلزم صيانة، أصل ثابت");
        }
        if (Cell(Code) is null) problems.Add($"«{Code[0]}» مطلوب");
        if (Cell(Name) is null) problems.Add($"«{Name[0]}» مطلوب");
        return new Row(sheet, line, Cell(Code)?.Code ?? string.Empty, Cell(Name)?.Text ?? string.Empty, kind, kind is null && Cell(Kind) is not null, Cell(Category)?.Text, Cell(Unit)?.Text,
            Amount(Reorder), Amount(Min), Months(Life), Months(Warranty), problems);
    }
}
