using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Persistence;

/// <summary>
/// A trial HR and payroll setup for test environments: grades and a scale, leave types per category,
/// pay elements with rates, tax brackets, a leave approval path, and a handful of generated employees
/// with their balances, so a leave request and a payroll month can be walked through end to end.
///
/// <para><b>Not business rules.</b> Values follow the draft research reference
/// (05_البنية_والخطة/مرجع_الرواتب_والموارد_البشرية_مسودة.md); every row is named "(تجريبي)" and coded
/// TRIAL_*, and the Authority's approved figures replace them. Runs only when the host turns it on
/// (Development, or <c>Seed:TrialHrPack=true</c>), never by default.</para>
///
/// <para>Idempotent: each part is skipped when its TRIAL_ rows exist, so an admin's edits survive a restart.</para>
/// </summary>
public static class TrialHrPack
{
    public const string Tag = " (تجريبي)";
    public const string LeaveWorkflowName = "مسار الإجازات" + Tag;
    private static readonly DateOnly From = new(DateTime.UtcNow.Year, 1, 1);

    public static async Task SeedAsync(AppDbContext db, CancellationToken ct = default)
    {
        var grades = await GradesAsync(db, ct);
        var appointment = await LookupAsync(db, LookupCategories.AppointmentType, "TRIAL_PERM", "دائم" + Tag, 1, ct);
        var contractAppt = await LookupAsync(db, LookupCategories.AppointmentType, "TRIAL_CONTRACT", "عقد" + Tag, 2, ct);
        var spouse = await LookupAsync(db, LookupCategories.Relationship, "TRIAL_SPOUSE", "زوج/زوجة" + Tag, 1, ct);
        var child = await LookupAsync(db, LookupCategories.Relationship, "TRIAL_CHILD", "ابن/ابنة" + Tag, 2, ct);
        await ScaleAsync(db, grades, ct);
        var elements = await PayElementsAsync(db, ct);
        await TaxBracketsAsync(db, ct);
        var workflowId = await LeaveWorkflowAsync(db, ct);
        var leaveTypes = await LeaveTypesAsync(db, workflowId, ct);
        await EmployeesAsync(db, grades, appointment, contractAppt, spouse, child, elements, leaveTypes, ct);
    }

    // ---- reference data ----

    private static async Task<long> LookupAsync(AppDbContext db, string category, string code, string name, int order, CancellationToken ct)
    {
        var row = await db.Lookups.IgnoreQueryFilters().FirstOrDefaultAsync(l => l.Category == category && l.Code == code, ct);
        if (row is null)
        {
            row = new Lookup { Category = category, Code = code, Name = name, SortOrder = order };
            db.Lookups.Add(row);
            await db.SaveChangesAsync(ct);
        }
        return row.Id;
    }

    /// <summary>Five generated grades, lowest first. The real scale (Table 1) comes from the Authority.</summary>
    private static async Task<long[]> GradesAsync(AppDbContext db, CancellationToken ct)
    {
        var ids = new long[5];
        for (var i = 0; i < 5; i++)
            ids[i] = await LookupAsync(db, LookupCategories.Grade, $"TRIAL_G{i + 1}", $"الدرجة {i + 1}{Tag}", 100 + i, ct);
        return ids;
    }

    private static async Task ScaleAsync(AppDbContext db, long[] grades, CancellationToken ct)
    {
        if (await db.SalaryScaleRates.AnyAsync(r => grades.Contains(r.GradeId), ct)) return;
        decimal[] basic = [2400m, 2800m, 3300m, 3900m, 4600m];   // generated, not the official table
        for (var i = 0; i < grades.Length; i++)
            db.SalaryScaleRates.Add(new SalaryScaleRate { GradeId = grades[i], EffectiveFrom = From, BasicAmount = basic[i] });
        await db.SaveChangesAsync(ct);
    }

    public sealed record Elements(long Basic, long Specialty, long Admin, long Spouse, long Children, long Overtime);

    private static async Task<Elements> PayElementsAsync(AppDbContext db, CancellationToken ct)
    {
        // Code, name, kind, method, source, taxable, pre-tax, military, civil, contract, rate (null = per employee)
        (string Code, string Name, PayElementKind Kind, PayElementMethod Method, PayElementSource Source,
            bool Taxable, bool PreTax, bool Mil, bool Civ, bool Con, decimal? Rate)[] spec =
        [
            ("TRIAL_BASIC", "الراتب الأساسي", PayElementKind.Earning, PayElementMethod.Basic, PayElementSource.Manual, true, false, true, true, true, null),
            ("TRIAL_COL", "غلاء معيشة", PayElementKind.Earning, PayElementMethod.PercentOfBasic, PayElementSource.Manual, true, false, true, true, false, 16.52m),
            ("TRIAL_RISK", "علاوة مخاطرة (المعابر)", PayElementKind.Earning, PayElementMethod.PercentOfBasic, PayElementSource.Manual, true, false, true, false, false, 25m),
            ("TRIAL_ADMIN", "علاوة إدارية", PayElementKind.Earning, PayElementMethod.Fixed, PayElementSource.Manual, true, false, true, true, false, 0m),
            ("TRIAL_SPEC", "علاوة اختصاص", PayElementKind.Earning, PayElementMethod.Fixed, PayElementSource.Manual, true, false, true, true, false, 0m),
            ("TRIAL_SPOUSE", "علاوة اجتماعية — الزوج", PayElementKind.Earning, PayElementMethod.Fixed, PayElementSource.Manual, false, false, true, true, false, 0m),
            ("TRIAL_CHILDREN", "علاوة اجتماعية — الأبناء", PayElementKind.Earning, PayElementMethod.PerUnit, PayElementSource.Manual, false, false, true, true, false, 20m),
            ("TRIAL_OVERTIME", "عمل إضافي (ساعة)", PayElementKind.Earning, PayElementMethod.PerUnit, PayElementSource.Manual, true, false, true, true, true, 25m),
            ("TRIAL_NIGHT", "مناوبة ليلية", PayElementKind.Earning, PayElementMethod.PerUnit, PayElementSource.NightShifts, true, false, true, true, true, 40m),
            ("TRIAL_PENSION", "اشتراك التقاعد", PayElementKind.Deduction, PayElementMethod.PercentOfBasic, PayElementSource.Manual, false, true, true, true, false, 10m),
            ("TRIAL_ABSENCE", "خصم غياب (دقيقة)", PayElementKind.Deduction, PayElementMethod.PerUnit, PayElementSource.AbsenceMinutes, false, true, true, true, true, 0.25m),
            ("TRIAL_TAX", "ضريبة الدخل", PayElementKind.Deduction, PayElementMethod.Tax, PayElementSource.Manual, false, false, true, true, true, null),
        ];
        var existing = await db.PayElements.IgnoreQueryFilters().Where(e => e.Code.StartsWith("TRIAL_"))
            .ToDictionaryAsync(e => e.Code, ct);

        // An install with payroll already set up keeps its own basic, tax and pension: the engine allows
        // one active basic and one active tax element, and a second pension would deduct twice. The pack
        // reuses those and adds only what is missing.
        var own = await db.PayElements.Where(e => e.IsActive && !e.Code.StartsWith("TRIAL_")).ToListAsync(ct);
        var ownBasic = own.FirstOrDefault(e => e.Method == PayElementMethod.Basic);
        var ownTax = own.FirstOrDefault(e => e.Method == PayElementMethod.Tax);
        var ownPension = own.Any(e => e.Kind == PayElementKind.Deduction && e.IsPreTax && e.Method == PayElementMethod.PercentOfBasic);
        if (ownBasic is not null) existing.TryAdd("TRIAL_BASIC", ownBasic);
        if (ownTax is not null) existing.TryAdd("TRIAL_TAX", ownTax);

        var order = 900;
        foreach (var s in spec)
        {
            order++;
            if (existing.ContainsKey(s.Code)) continue;
            if (s.Code == "TRIAL_PENSION" && ownPension) continue;
            // Quantities read automatically (night shifts, absence) would be paid or deducted twice.
            if (s.Source != PayElementSource.Manual && own.Any(e => e.Source == s.Source)) continue;
            var e = new PayElement
            {
                Code = s.Code, Name = s.Name + Tag, Kind = s.Kind, Method = s.Method, Source = s.Source,
                IsTaxable = s.Taxable, IsPreTax = s.PreTax, AppliesToMilitary = s.Mil, AppliesToCivil = s.Civ,
                AppliesToContract = s.Con, SortOrder = order,
            };
            db.PayElements.Add(e);
            await db.SaveChangesAsync(ct);
            existing[s.Code] = e;
            if (s.Rate is { } rate)
                db.PayElementRates.Add(new PayElementRate { PayElementId = e.Id, EffectiveFrom = From, Value = rate });
        }
        await db.SaveChangesAsync(ct);
        return new Elements(existing["TRIAL_BASIC"].Id, existing["TRIAL_SPEC"].Id, existing["TRIAL_ADMIN"].Id,
            existing["TRIAL_SPOUSE"].Id, existing["TRIAL_CHILDREN"].Id, existing["TRIAL_OVERTIME"].Id);
    }

    /// <summary>
    /// Monthly brackets from the annual 5/10/15% at 75k/150k, with the 36k personal exemption folded in
    /// as a 0% first bracket (the engine has no exemption yet). Only on an install with no brackets at all:
    /// brackets are global, and trial ones must never mix with the Authority's.
    /// </summary>
    private static async Task TaxBracketsAsync(AppDbContext db, CancellationToken ct)
    {
        if (await db.TaxBrackets.AnyAsync(ct)) return;
        db.TaxBrackets.AddRange(
            new TaxBracket { EffectiveFrom = From, FromAmount = 0m, ToAmount = 3000m, Rate = 0m },
            new TaxBracket { EffectiveFrom = From, FromAmount = 3000m, ToAmount = 9250m, Rate = 5m },
            new TaxBracket { EffectiveFrom = From, FromAmount = 9250m, ToAmount = 15500m, Rate = 10m },
            new TaxBracket { EffectiveFrom = From, FromAmount = 15500m, ToAmount = null, Rate = 15m });
        await db.SaveChangesAsync(ct);
    }

    private const string LeavePathDescription = "المدير المباشر ثم المدير العام للإدارة العامة التي يتبعها الموظف، بالتسلسل (رد الهيئة).";

    /// <summary>
    /// The Authority's answer: the direct manager approves, then the general director signs, in that
    /// order. Both are worked out from the requester's place in the structure, so one path serves
    /// every unit; with no general directorate above, the second signature is the head of the authority.
    /// </summary>
    private static async Task<long?> LeaveWorkflowAsync(AppDbContext db, CancellationToken ct)
    {
        const WorkflowActionType decide = WorkflowActionType.Approve | WorkflowActionType.Reject
            | WorkflowActionType.Return | WorkflowActionType.Comment;

        var existing = await db.WorkflowDefinitions.Include(d => d.Stages).FirstOrDefaultAsync(d => d.Name == LeaveWorkflowName, ct);
        if (existing is not null)
        {
            await UpgradeFirstLeavePathAsync(db, existing, ct);
            return existing.Id;
        }

        var d = new WorkflowDefinition
        {
            Name = LeaveWorkflowName,
            Description = LeavePathDescription,
            TriggerModule = "HR",
            Stages =
            {
                new WorkflowStage { Name = "المدير المباشر", Order = 1, AssignmentType = DynamicAssignmentType.DepartmentHead, AllowedActions = decide },
                new WorkflowStage { Name = "المدير العام", Order = 2, IsFinal = true, AssignmentType = DynamicAssignmentType.GeneralDirector, AllowedActions = decide },
            },
        };
        db.WorkflowDefinitions.Add(d);
        await db.SaveChangesAsync(ct);
        return d.Id;
    }

    /// <summary>
    /// The first version of this path (seeded before the Authority answered) routed stage 1 to nobody
    /// (a static "direct manager" with no seat) and ended at the head of HR. It is brought to the
    /// current shape only while both stages are still exactly as seeded: an admin's edit is kept.
    /// </summary>
    private static async Task UpgradeFirstLeavePathAsync(AppDbContext db, WorkflowDefinition d, CancellationToken ct)
    {
        var stages = d.Stages.OrderBy(s => s.Order).ToList();
        if (stages.Count != 2) return;
        var (first, second) = (stages[0], stages[1]);
        var asSeeded = first.AssigneeType == StageAssigneeType.DirectManager && first.AssignmentType == DynamicAssignmentType.Static
            && first.EscalateToPositionId is null
            && second.AssigneeType == StageAssigneeType.Position && second.AssignmentType == DynamicAssignmentType.Static
            && second.Name == "الموارد البشرية";
        if (!asSeeded) return;

        first.AssigneeType = StageAssigneeType.Position;
        first.AssignmentType = DynamicAssignmentType.DepartmentHead;
        second.Name = "المدير العام";
        second.AssignmentType = DynamicAssignmentType.GeneralDirector;
        second.AssigneePositionId = null;
        d.Description = LeavePathDescription;
        await db.SaveChangesAsync(ct);
    }

    public sealed record LeaveTypes(long AnnualCivil, long AnnualContract, long Casual);

    private static async Task<LeaveTypes> LeaveTypesAsync(AppDbContext db, long? workflowId, CancellationToken ct)
    {
        // Code, name, kind, unit, deducts, working days, entitlement, carry, mil, civ, con
        (string Code, string Name, LeaveKind Kind, LeaveUnit Unit, bool Deducts, bool Working, decimal Ent, decimal? Carry,
            bool Mil, bool Civ, bool Con)[] spec =
        [
            ("TRIAL_ANNUAL", "إجازة سنوية", LeaveKind.Leave, LeaveUnit.Days, true, true, 30m, 30m, true, true, false),
            ("TRIAL_ANNUAL_C", "إجازة سنوية (عقد)", LeaveKind.Leave, LeaveUnit.Days, true, true, 14m, 14m, false, false, true),
            ("TRIAL_CASUAL", "إجازة عارضة", LeaveKind.Leave, LeaveUnit.Days, true, true, 10m, 0m, true, true, true),
            ("TRIAL_SICK", "إجازة مرضية بتقرير", LeaveKind.Leave, LeaveUnit.Days, false, false, 0m, null, true, true, true),
            ("TRIAL_MATERNITY", "إجازة أمومة", LeaveKind.Leave, LeaveUnit.Days, false, false, 0m, null, true, true, true),
            ("TRIAL_HAJJ", "إجازة حج", LeaveKind.Leave, LeaveUnit.Days, false, false, 0m, null, true, true, true),
            ("TRIAL_UNPAID", "إجازة بلا راتب", LeaveKind.Leave, LeaveUnit.Days, false, false, 0m, null, true, true, true),
            ("TRIAL_DEPART", "مغادرة", LeaveKind.Departure, LeaveUnit.Hours, false, true, 0m, null, true, true, true),
            ("TRIAL_MISSION", "مهمة رسمية", LeaveKind.Mission, LeaveUnit.Days, false, true, 0m, null, true, true, true),
        ];
        var existing = await db.LeaveTypes.IgnoreQueryFilters().Where(t => t.Code.StartsWith("TRIAL_"))
            .ToDictionaryAsync(t => t.Code, ct);
        foreach (var s in spec.Where(s => !existing.ContainsKey(s.Code)))
        {
            var t = new LeaveType
            {
                Code = s.Code, Name = s.Name + Tag, Kind = s.Kind, Unit = s.Unit, DeductsBalance = s.Deducts,
                CountWorkingDaysOnly = s.Working, AnnualEntitlement = s.Ent, MaxCarryOver = s.Carry,
                MonthlyLimitHours = s.Kind == LeaveKind.Departure ? 7m : null,
                // Authority meeting 28/12: three hours at most for one departure.
                MaxHoursPerRequest = s.Kind == LeaveKind.Departure ? 3m : null,
                AppliesToMilitary = s.Mil, AppliesToCivil = s.Civ, AppliesToContract = s.Con, WorkflowDefinitionId = workflowId,
            };
            db.LeaveTypes.Add(t);
            existing[s.Code] = t;
        }
        await db.SaveChangesAsync(ct);
        return new LeaveTypes(existing["TRIAL_ANNUAL"].Id, existing["TRIAL_ANNUAL_C"].Id, existing["TRIAL_CASUAL"].Id);
    }

    // ---- generated employees ----

    private static async Task EmployeesAsync(AppDbContext db, long[] grades, long permanent, long contract, long spouse, long child,
        Elements el, LeaveTypes lt, CancellationToken ct)
    {
        if (await db.Employees.IgnoreQueryFilters().AnyAsync(e => e.EmployeeNumber.StartsWith("TR-"), ct)) return;
        // Codes are not unique across the tree (an imported structure has none): the first match wins.
        var units = (await db.OrgUnits.Where(u => u.Code != null).OrderBy(u => u.Id).Select(u => new { u.Code, u.Id }).ToListAsync(ct))
            .GroupBy(u => u.Code!).ToDictionary(g => g.Key, g => g.First().Id);
        if (!units.ContainsKey("IT") || !units.ContainsKey("HR")) return;
        long Unit(string code) => units.GetValueOrDefault(code, units["HR"]);
        var year = DateTime.UtcNow.Year;

        // Each one exercises a case: long service with family, a first-year hire, a military post at a
        // crossing, a contract salary, and an older head of section (the 35-day annual leave case).
        (string No, string Name, EmployeeCategory Cat, string UnitCode, int Grade, DateOnly Hired, DateOnly Born,
            decimal? ContractBasic, decimal Spec, decimal Admin, int Children, bool Married)[] people =
        [
            ("TR-001", "موظف تجريبي — مدني بأسرة", EmployeeCategory.Civil, "IT", 3, new(2015, 3, 1), new(1985, 6, 10), null, 200m, 0m, 2, true),
            ("TR-002", "موظفة تجريبية — سنة أولى", EmployeeCategory.Civil, "HR", 2, new(year, 2, 1), new(1999, 1, 20), null, 0m, 0m, 0, false),
            ("TR-003", "موظف تجريبي — عسكري بالمعبر", EmployeeCategory.Military, "ADM", 4, new(2010, 9, 1), new(1980, 11, 5), null, 0m, 0m, 3, true),
            ("TR-004", "موظفة تجريبية — عقد", EmployeeCategory.Contract, "FIN", 1, new(year - 2, 5, 1), new(1995, 4, 2), 2200m, 0m, 0m, 0, false),
            ("TR-005", "رئيس قسم تجريبي — فوق الخمسين", EmployeeCategory.Civil, "ARC", 5, new(2008, 1, 15), new(1972, 8, 30), null, 400m, 350m, 1, true),
        ];

        foreach (var p in people)
        {
            var e = new Employee
            {
                EmployeeNumber = p.No, FullName = p.Name, Category = p.Cat, OrgUnitId = Unit(p.UnitCode),
                JobTitle = p.Cat == EmployeeCategory.Contract ? "موظف عقد" + Tag : "موظف" + Tag, HireDate = p.Hired,
            };
            db.Employees.Add(e);
            await db.SaveChangesAsync(ct);

            db.EmployeeProfiles.Add(new EmployeeProfile
            {
                EmployeeId = e.Id, BirthDate = p.Born, GradeId = grades[p.Grade - 1],
                AppointmentTypeId = p.Cat == EmployeeCategory.Contract ? contract : permanent,
            });
            if (p.ContractBasic is { } cb) Own(db, e.Id, el.Basic, cb, p.Hired);
            if (p.Spec > 0) Own(db, e.Id, el.Specialty, p.Spec, p.Hired);
            if (p.Admin > 0) Own(db, e.Id, el.Admin, p.Admin, p.Hired);
            if (p.Married)
            {
                Own(db, e.Id, el.Spouse, 60m, p.Hired);
                db.EmployeeFamilyMembers.Add(new EmployeeFamilyMember { EmployeeId = e.Id, FullName = "زوج/زوجة" + Tag, RelationshipId = spouse });
            }
            for (var c = 1; c <= p.Children; c++)
                db.EmployeeFamilyMembers.Add(new EmployeeFamilyMember
                {
                    EmployeeId = e.Id, FullName = $"ابن/ابنة {c}{Tag}", RelationshipId = child, BirthDate = new DateOnly(2012 + c * 2, 3, 1),
                });

            // This year's grant, as "grant entitlement" would post it.
            var annual = p.Cat == EmployeeCategory.Contract ? (lt.AnnualContract, 14m) : (lt.AnnualCivil, 30m);
            db.LeaveBalanceMovements.Add(new LeaveBalanceMovement
            {
                EmployeeId = e.Id, LeaveTypeId = annual.Item1, Year = year, Quantity = annual.Item2,
                Kind = LeaveMovementKind.Entitlement, SourceType = "Grant", Note = "منح تجريبي",
            });
            db.LeaveBalanceMovements.Add(new LeaveBalanceMovement
            {
                EmployeeId = e.Id, LeaveTypeId = lt.Casual, Year = year, Quantity = 10m,
                Kind = LeaveMovementKind.Entitlement, SourceType = "Grant", Note = "منح تجريبي",
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private static void Own(AppDbContext db, long employeeId, long elementId, decimal amount, DateOnly from) =>
        db.EmployeePayElements.Add(new EmployeePayElement { EmployeeId = employeeId, PayElementId = elementId, Amount = amount, FromDate = from });
}
