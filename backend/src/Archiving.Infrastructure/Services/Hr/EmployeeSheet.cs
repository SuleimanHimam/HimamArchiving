using System.Globalization;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>The «الموظفين» sheet of the template: its columns by their titles, whatever order they are in.</summary>
internal sealed class EmployeeSheet
{
    private const string SheetName = "الموظفين";
    private const int MaxRows = 5000;

    /// <summary>Number of the filled-in example row of the template, left out if somebody forgot to delete it.</summary>
    private const string Example = "E-0000";

    private const string Number = "رقم الموظف", Name = "الاسم الرباعي بالعربية", NameEn = "الاسم بالإنجليزية", Gender = "الجنس",
        BirthDate = "تاريخ الميلاد", NationalId = "رقم الهوية", Mobile = "رقم الجوال", Appointment = "نوع التعيين", Class = "الفئة",
        Grade = "الدرجة", JobTitle = "المسمى الوظيفي", Unit = "الوحدة التنظيمية", Seat = "المنصب الإشرافي", Manager = "رقم المدير المباشر",
        Acting = "وظيفة التكليف / القائم بالأعمال", ActingUntil = "تاريخ انتهاء التكليف", Site = "مكان العمل", HireDate = "تاريخ التعيين",
        Roster = "نظام الدوام", Login = "اسم المستخدم في Active Directory", Email = "البريد الإلكتروني الرسمي",
        Annual = "رصيد الإجازة السنوية الافتتاحي", Casual = "رصيد الإجازة العارضة الافتتاحي", CutOff = "تاريخ القطع للرصيد", Notes = "ملاحظات";

    private static readonly string[] Required = [Number, Name, Gender, NationalId, Appointment, JobTitle, Unit, Site, HireDate];

    /// <summary>Columns with no place in the platform, or whose value is made by an approved action and not by an upload.</summary>
    private static readonly string[] NotStoredColumns = [Class, Manager, Acting, ActingUntil, Roster, Notes];

    public sealed record Row(int Line, string Number, string Name, string? NameEn, string? Gender, DateOnly? BirthDate, string? NationalId,
        string? Mobile, string? Appointment, string? Grade, string JobTitle, string Unit, string? Seat, string? Site, DateOnly? HireDate,
        string? Login, string? Email, decimal? Annual, decimal? Casual, DateOnly? CutOff, IReadOnlyList<string> Problems);

    public required IReadOnlyList<Row> Rows { get; init; }
    public required IReadOnlyList<string> NotStored { get; init; }

    public static (EmployeeSheet? Sheet, string? Error) Parse(Stream file)
    {
        if (XlsxReader.Read(file) is not { } sheets) return (null, "الملف ليس ملف Excel صالحاً. احفظه بصيغة xlsx وأعد المحاولة");
        var sheet = sheets.FirstOrDefault(s => ArabicText.Key(s.Name) == ArabicText.Key(SheetName)) ?? sheets.FirstOrDefault();
        if (sheet is null || sheet.Rows.Count == 0) return (null, "الملف فارغ");

        var columns = new Dictionary<string, int>();
        foreach (var (index, cell) in sheet.Rows[0].Cells) columns.TryAdd(Title(cell.Text), index);
        var missing = Required.Where(t => !columns.ContainsKey(Title(t))).ToList();
        if (missing.Count > 0) return (null, $"الملف لا يطابق القالب. أعمدة ناقصة: {string.Join("، ", missing)}");

        var rows = sheet.Rows.Skip(1).Select(r => Parse(r.Number, r.Cells, columns))
            .Where(r => !string.Equals(r.Number, Example, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) return (null, "لا يوجد موظفون في الملف");
        if (rows.Count > MaxRows) return (null, $"أكثر من {MaxRows} موظف في الملف. قسّمه على أكثر من ملف");

        var lines = rows.Select(r => r.Line).ToHashSet();
        var filled = sheet.Rows.Where(r => lines.Contains(r.Number)).SelectMany(r => r.Cells.Keys).ToHashSet();
        return (new EmployeeSheet
        {
            Rows = rows,
            NotStored = NotStoredColumns.Where(t => columns.TryGetValue(Title(t), out var i) && filled.Contains(i)).ToList(),
        }, null);
    }

    /// <summary>A heading without its star and without what is explained between brackets.</summary>
    private static string Title(string heading) => ArabicText.Key(heading.Split('(')[0].Replace("*", ""));

    private static Row Parse(int line, IReadOnlyDictionary<int, XlsxCell> cells, Dictionary<string, int> columns)
    {
        var problems = new List<string>();
        XlsxCell? Cell(string title) => columns.TryGetValue(Title(title), out var i) && cells.TryGetValue(i, out var c) ? c : null;
        string? Text(string title) => Cell(title)?.Text;
        // Numbers people type with Arabic digits, or that Excel holds as a number.
        string? Code(string title) => Cell(title) is { } c ? ArabicText.Digits(c.IsNumber ? Whole(c.Text) : c.Text).Replace(" ", "") : null;

        DateOnly? Date(string title)
        {
            if (Cell(title) is not { } c) return null;
            if (c.IsNumber && double.TryParse(c.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is >= 1 and < 2958466)
                return DateOnly.FromDateTime(DateTime.FromOADate(serial));
            if (DateOnly.TryParseExact(ArabicText.Digits(c.Text), ["d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "yyyy-M-d", "yyyy/M/d"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
            problems.Add($"«{title}» ليس تاريخاً بصيغة يوم/شهر/سنة");
            return null;
        }

        decimal? Amount(string title)
        {
            if (Cell(title) is not { } c) return null;
            if (decimal.TryParse(ArabicText.Digits(c.Text).Replace('٫', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 1000)
                return decimal.Round(v, 2);
            problems.Add($"«{title}» ليس رقماً صالحاً");
            return null;
        }

        foreach (var title in Required)
            if (Cell(title) is null) problems.Add($"«{title}» مطلوب");

        return new Row(line, Code(Number) ?? string.Empty, Text(Name) ?? string.Empty, Text(NameEn), Text(Gender), Date(BirthDate), Code(NationalId),
            Code(Mobile), Text(Appointment), Text(Grade), Text(JobTitle) ?? string.Empty, Text(Unit) ?? string.Empty, Text(Seat), Text(Site),
            Date(HireDate), Text(Login), Text(Email), Amount(Annual), Amount(Casual), Date(CutOff), problems);
    }

    /// <summary>1.23E+8 and 123.0 as 123000000 and 123.</summary>
    private static string Whole(string number) =>
        decimal.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v == decimal.Truncate(v)
            ? v.ToString("0", CultureInfo.InvariantCulture) : number;
}
