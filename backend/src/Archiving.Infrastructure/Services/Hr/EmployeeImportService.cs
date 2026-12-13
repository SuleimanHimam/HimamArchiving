using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Archiving.Infrastructure.Services.Hr;

/// <inheritdoc cref="IEmployeeImportService"/>
/// <remarks>
/// Each row is checked against the register first, then written through the services the screens use, so their rules, balances
/// as movements and the audit trail are the same. A row is one transaction: it goes in whole or not at all, and one bad row
/// does not hold the rest. The file itself is read and not kept.
/// </remarks>
public sealed class EmployeeImportService(AppDbContext db, IEmployeeService employees, IEmployeeFileService files, ILeaveService leave,
    IAccessScope scope, IAuditWriter audit, ILogger<EmployeeImportService> logger) : IEmployeeImportService
{
    private const int MaxIssues = 1000;

    private sealed record Opening(long LeaveTypeId, int Year, decimal Days, DateOnly CutOff);

    /// <summary>What a row comes to. Existing null = a new employee.</summary>
    private sealed record Plan(EmployeeSheet.Row Row, Employee? Existing, SaveEmployeeRequest? Employee, SaveProfileRequest? Profile,
        IReadOnlyList<Opening> Openings)
    {
        public bool Changes => Employee is not null || Profile is not null || Openings.Count > 0;
    }

    public byte[] Template()
    {
        using var stream = typeof(EmployeeImportService).Assembly.GetManifestResourceStream("employees.xlsx")
            ?? throw new InvalidOperationException("The employee template is not in the build.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public async Task<Result<EmployeeImportResult>> ImportAsync(Stream file, EmployeeImportOptions options, CancellationToken ct = default)
    {
        // The upload fills the HR file and the leave balances as well, so it needs the right to both.
        if (!await scope.HasPermissionAsync("HrProfile.Edit", ct))
            return Result<EmployeeImportResult>.Fail("الاستيراد يحتاج صلاحية تعديل الملف الوظيفي");
        if ((options.AnnualLeaveTypeId ?? options.CasualLeaveTypeId) is not null && !await scope.HasPermissionAsync("HrLeave.Edit", ct))
            return Result<EmployeeImportResult>.Fail("الأرصدة الافتتاحية تحتاج صلاحية تعديل الإجازات. ألغِ اختيار أنواع الإجازات أو اطلب الصلاحية");

        var (sheet, error) = EmployeeSheet.Parse(file);
        if (sheet is null) return Result<EmployeeImportResult>.Fail(error!);

        var register = await EmployeeRegister.LoadAsync(db, scope, options, ct);
        foreach (var id in new[] { options.AnnualLeaveTypeId, options.CasualLeaveTypeId }.OfType<long>())
            if (!register.LeaveTypes.TryGetValue(id, out var type) || !type.DeductsBalance)
                return Result<EmployeeImportResult>.Fail("نوع الإجازة المختار للرصيد غير موجود أو بلا رصيد");

        var issues = new List<EmployeeImportIssue>();
        int added = 0, completed = 0, unchanged = 0;
        foreach (var plan in PlanRows(sheet, register, options, issues))
        {
            if (!plan.Changes) { unchanged++; continue; }
            if (!options.DryRun && await WriteAsync(plan, ct) is { } problem)
            {
                issues.Add(new(plan.Row.Line, plan.Row.Number, true, problem));
                continue;
            }
            if (plan.Existing is null) added++; else completed++;
        }

        var failed = sheet.Rows.Count - added - completed - unchanged;
        await audit.WriteAsync(options.DryRun ? "ImportChecked" : "Imported", "EmployeeImport", 0, "استيراد الموظفين",
            newValues: $"rows={sheet.Rows.Count}, added={added}, completed={completed}, unchanged={unchanged}, failed={failed}", ct: ct);
        return Result<EmployeeImportResult>.Ok(new EmployeeImportResult(options.DryRun, sheet.Rows.Count, added, completed, unchanged, failed,
            issues.OrderByDescending(i => i.IsError).ThenBy(i => i.Row).Take(MaxIssues).ToList(), sheet.NotStored));
    }

    /// <summary>Writes a row. Null when it is in, otherwise why it is not.</summary>
    private async Task<string?> WriteAsync(Plan plan, CancellationToken ct)
    {
        try
        {
            var written = await db.InTransactionAsync(async () =>
            {
                var id = plan.Existing?.Id ?? 0;
                if (plan.Employee is { } save)
                {
                    var r = plan.Existing is null ? await employees.CreateAsync(save, ct) : await employees.UpdateAsync(id, save, ct);
                    if (!r.Succeeded) return Result<bool>.Fail(r.Error!);
                    id = r.Value!.Id;
                }
                if (plan.Profile is { } profile)
                {
                    var r = await files.SaveProfileAsync(id, profile, ct);
                    if (!r.Succeeded) return Result<bool>.Fail(r.Error!);
                }
                foreach (var o in plan.Openings)
                {
                    var r = await leave.AdjustAsync(new LeaveAdjustmentRequest(id, o.LeaveTypeId, o.Year, o.Days, nameof(LeaveMovementKind.Opening),
                        $"رصيد افتتاحي من ملف الاستيراد، كما في {o.CutOff:yyyy-MM-dd}"), ct);
                    if (!r.Succeeded) return Result<bool>.Fail(r.Error!);
                }
                return Result<bool>.Ok(true);
            }, r => r.Succeeded, ct);
            return written.Succeeded ? null : written.Error;
        }
        catch (DbUpdateException e)
        {
            // Somebody entered the same number, seat or account meanwhile. The row can be uploaded again.
            logger.LogWarning(e, "Employee import: row {Row} was not saved", plan.Row.Line);
            return "تعذّر حفظ الصف. أعد فحص الملف وحاول مجدداً";
        }
        finally { db.ChangeTracker.Clear(); }   // rows do not need each other, and thousands of them would slow every save
    }

    private static List<Plan> PlanRows(EmployeeSheet sheet, EmployeeRegister register, EmployeeImportOptions options, List<EmployeeImportIssue> issues)
    {
        var plans = new List<Plan>();
        Dictionary<string, int> numbers = new(StringComparer.OrdinalIgnoreCase), ids = [];
        Dictionary<long, int> seats = [], logins = [];
        // What is wrong with a list or a choice, and not with the employee, is said once with how many rows it touches.
        Dictionary<string, (int Row, int Count)> shared = [];

        foreach (var row in sheet.Rows)
        {
            var errors = new List<string>(row.Problems);
            void Warn(string message) => issues.Add(new(row.Line, row.Number, false, message));
            void WarnOnce(string message) => shared[message] = shared.TryGetValue(message, out var seen) ? (seen.Row, seen.Count + 1) : (row.Line, 1);

            if (row.Number.Length > 0 && !numbers.TryAdd(row.Number, row.Line)) errors.Add($"رقم الموظف مكرر في الصف {numbers[row.Number]}");
            if (row.NationalId is { } nationalId)
            {
                if (!ids.TryAdd(nationalId, row.Line)) errors.Add($"رقم الهوية مكرر في الصف {ids[nationalId]}");
                if (nationalId.Length != 9 || !nationalId.All(char.IsAsciiDigit)) Warn("رقم الهوية ليس 9 أرقام. تأكد منه، فقد يحذف Excel الصفر من أوله");
            }

            var category = row.Appointment is { } a ? Categories.GetValueOrDefault(ArabicText.Key(a)) : null;
            if (row.Appointment is not null && category is null)
                errors.Add($"نوع التعيين «{row.Appointment}» غير معروف. المقبول: مثبّت، مياومة، عقد، عسكري");
            var gender = row.Gender is { } g ? Genders.GetValueOrDefault(ArabicText.Key(g)) : null;
            if (row.Gender is not null && gender is null) errors.Add($"الجنس «{row.Gender}» غير معروف. المقبول: ذكر، أنثى");
            if (row.BirthDate is { } born && (born.Year < 1900 || (row.HireDate is { } hired && born >= hired))) errors.Add("تاريخ الميلاد غير منطقي");

            var (unit, unitProblem) = row.Unit.Length > 0 ? register.Unit(row.Unit) : (null, null);
            if (unitProblem is not null) errors.Add(unitProblem);
            var site = row.Site is { } s ? register.Site(s) : null;
            if (row.Site is not null && site is null) errors.Add($"مكان العمل «{row.Site}» غير موجود في «المعابر ومواقع العمل»");

            var loginName = row.Login ?? row.Email;
            var login = register.Login(row.Login) ?? register.Login(row.Email);
            if (loginName is not null && login is null) Warn($"لا حساب في النظام باسم «{loginName}». أنشئ الحساب ثم أعد رفع الملف لربطه");

            var existing = register.Employees.GetValueOrDefault(row.Number);
            if (register.Deleted.Contains(row.Number)) errors.Add("رقم الموظف يعود لموظف محذوف، ولا يُستخدم مرة أخرى");
            if (existing is not null && !register.Reaches(existing.OrgUnitId)) errors.Add("الموظف مسجّل في وحدة خارج نطاق صلاحيتك");

            long? seat = null;
            if (row.Seat is { } seatTitle && unit is { } seatUnit)
            {
                (seat, var seatProblem) = register.Seat(seatUnit, seatTitle);
                if (seat is not { } chosen) errors.Add(seatProblem!);
                else if (register.SeatHolder(chosen, existing?.Id, login ?? existing?.UserId) is { } holder) errors.Add($"المقعد «{seatTitle}» مشغول ({holder})");
                else if (!seats.TryAdd(chosen, row.Line)) errors.Add($"المقعد «{seatTitle}» مطلوب أيضاً في الصف {seats[chosen]}");
            }
            if (login is { } account)
            {
                if (register.AccountHolder(account, existing?.Id) is { } other) errors.Add($"الحساب «{loginName}» مرتبط بموظف آخر ({other})");
                else if (!logins.TryAdd(account, row.Line)) errors.Add($"الحساب «{loginName}» مكرر في الصف {logins[account]}");
            }

            var appointment = row.Appointment is { } at ? register.Lookup(LookupCategories.AppointmentType, at) : null;
            if (category is not null && appointment is null)
                WarnOnce($"نوع التعيين «{row.Appointment}» غير موجود في القوائم المرجعية، فلن يُحفظ في الملف الوظيفي. أضفه ثم أعد رفع الملف");
            var grade = row.Grade is { } gr ? register.Lookup(LookupCategories.Grade, gr) : null;
            if (row.Grade is not null && grade is null)
                WarnOnce($"الدرجة «{row.Grade}» غير موجودة في القوائم المرجعية، فلن تُحفظ. أضفها ثم أعد رفع الملف");

            if (errors.Count > 0)
            {
                issues.AddRange(errors.Select(e => new EmployeeImportIssue(row.Line, row.Number, true, e)));
                continue;
            }

            var openings = Openings(row, existing, category!.Value, register, options, Warn, WarnOnce);
            var found = new Found(category.Value, gender!.Value, unit!.Value, seat, site, login, appointment, grade);
            plans.Add(existing is null ? Added(row, found, openings)
                : Completed(row, found, existing, register.Profiles.GetValueOrDefault(existing.Id), openings, Warn));
        }
        issues.AddRange(shared.Select(u => new EmployeeImportIssue(u.Value.Row, null, false,
            u.Value.Count == 1 ? u.Key : $"{u.Key} (ورد في {u.Value.Count} صفوف)")));
        return plans;
    }

    /// <summary>What the words of a row stand for in the register.</summary>
    private sealed record Found(EmployeeCategory Category, Gender Gender, long Unit, long? Seat, long? Site, long? Login, long? Appointment, long? Grade);

    private static Plan Added(EmployeeSheet.Row row, Found f, IReadOnlyList<Opening> openings) => new(row, null,
        new SaveEmployeeRequest(row.Number, row.Name, row.NameEn, f.Category.ToString(), f.Unit, f.Seat, row.JobTitle, f.Site, row.HireDate, f.Login),
        new SaveProfileRequest(row.BirthDate, null, null, f.Appointment, f.Grade, row.NationalId, row.Mobile, null, f.Gender.ToString()), openings);

    /// <summary>Somebody already registered: what is missing is filled in and what is there stays. Moving them, or changing their
    /// grade, is an approved action and not an upload.</summary>
    private static Plan Completed(EmployeeSheet.Row row, Found f, Employee e, EmployeeProfile? p, IReadOnlyList<Opening> openings, Action<string> warn)
    {
        var different = new List<string>();
        void Compare(bool differs, string what) { if (differs) different.Add(what); }
        Compare(ArabicText.Key(e.FullName) != ArabicText.Key(row.Name), "الاسم");
        Compare(e.OrgUnitId != f.Unit, "الوحدة");
        Compare(e.Category != f.Category, "نوع التعيين");
        Compare(ArabicText.Key(e.JobTitle) != ArabicText.Key(row.JobTitle), "المسمى الوظيفي");
        Compare(e.HireDate is not null && e.HireDate != row.HireDate, "تاريخ التعيين");
        Compare(e.SiteId is not null && e.SiteId != f.Site, "مكان العمل");
        Compare(e.PositionId is not null && f.Seat is not null && e.PositionId != f.Seat, "المنصب");
        Compare(e.UserId is not null && f.Login is not null && e.UserId != f.Login, "الحساب");
        Compare(p?.GradeId is not null && f.Grade is not null && p.GradeId != f.Grade, "الدرجة");
        if (different.Count > 0) warn($"الموظف مسجّل، ويختلف عن الملف في: {string.Join("، ", different)}. لم يتغيّر شيء منها");

        // A seat belongs to its unit, and only somebody in service holds one.
        var seat = e.PositionId ?? (e.OrgUnitId == f.Unit && e.Status == EmployeeStatus.Active ? f.Seat : null);
        var register = new SaveEmployeeRequest(e.EmployeeNumber, e.FullName, e.FullNameEn ?? row.NameEn, e.Category.ToString(), e.OrgUnitId, seat,
            e.JobTitle, e.SiteId ?? f.Site, e.HireDate ?? row.HireDate, e.UserId ?? f.Login, HrCommon.B64(e.RowVersion));
        var fillsRegister = register.FullNameEn != e.FullNameEn || register.PositionId != e.PositionId || register.SiteId != e.SiteId
            || register.HireDate != e.HireDate || register.UserId != e.UserId;

        var profile = new SaveProfileRequest(p?.BirthDate ?? row.BirthDate, p?.MaritalStatusId, p?.Address, p?.AppointmentTypeId ?? f.Appointment,
            p?.GradeId ?? f.Grade, p?.NationalIdEnc is null ? row.NationalId : null, p?.MobileEnc is null ? row.Mobile : null,
            p is null ? null : HrCommon.B64(p.RowVersion), (p?.Gender ?? f.Gender).ToString());
        var fillsProfile = p is null || p.Gender is null || profile.BirthDate != p.BirthDate || profile.AppointmentTypeId != p.AppointmentTypeId
            || profile.GradeId != p.GradeId || profile.NationalId is not null || profile.Mobile is not null;

        return new Plan(row, e, fillsRegister ? register : null, fillsProfile ? profile : null, openings);
    }

    /// <summary>The balances as opening movements of the year they were cut off in, once per year.</summary>
    private static List<Opening> Openings(EmployeeSheet.Row row, Employee? existing, EmployeeCategory category, EmployeeRegister register,
        EmployeeImportOptions options, Action<string> warn, Action<string> warnOnce)
    {
        var openings = new List<Opening>();
        foreach (var (days, typeId, title) in new[]
                 { (row.Annual, options.AnnualLeaveTypeId, "السنوية"), (row.Casual, options.CasualLeaveTypeId, "العارضة") })
        {
            if (days is not > 0 || typeId is not { } type) continue;
            if (row.CutOff is not { } cut) warn($"رصيد الإجازة {title} بلا تاريخ قطع، فلن يُسجّل");
            else if (!register.LeaveTypes[type].AppliesTo(existing?.Category ?? category))
                warnOnce($"رصيد الإجازة {title} لن يُسجّل: نوع الإجازة المختار لا يشمل فئة الموظف. بعد الاستيراد اختر نوعاً يشملها وأعد رفع الملف");
            else if (existing is null || !register.Opened.Contains((existing.Id, type, cut.Year))) openings.Add(new(type, cut.Year, days.Value, cut));
        }
        return openings;
    }

    /// <summary>The words of the template's lists.</summary>
    private static readonly Dictionary<string, EmployeeCategory?> Categories = new()
    {
        [ArabicText.Key("مثبّت")] = EmployeeCategory.Civil, [ArabicText.Key("مدني")] = EmployeeCategory.Civil,
        [ArabicText.Key("عقد")] = EmployeeCategory.Contract, [ArabicText.Key("عسكري")] = EmployeeCategory.Military,
        [ArabicText.Key("مياومة")] = EmployeeCategory.DailyWage,
    };

    private static readonly Dictionary<string, Gender?> Genders = new()
    {
        [ArabicText.Key("ذكر")] = Gender.Male, [ArabicText.Key("أنثى")] = Gender.Female,
    };
}
