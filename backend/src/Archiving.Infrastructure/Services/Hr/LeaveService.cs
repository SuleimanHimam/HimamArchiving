using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// Leave, departures and missions (presentation slide 15): instant balance and overlap check, mandatory
/// substitute where the type says so, approval through the type's path, and on approval a balance
/// movement and leave cells in the roster. The balance is never edited: it is the sum of movements.
/// </summary>
public sealed class LeaveService(
    AppDbContext db,
    IAccessScope scope,
    ICurrentUser user,
    IAuditWriter audit,
    IApprovalService approvals,
    IWorkflowMailRouter? mail = null) : ILeaveService
{
    public const string RequestType = "hr.leave";
    private const string NotFound = "الطلب غير موجود";
    private const int MaxPageSize = 200;

    // ---- requests ----

    public async Task<PagedResult<LeaveRequestDto>> ListAsync(LeaveListQuery q, CancellationToken ct = default)
    {
        var query = await ScopedAsync(ct);
        if (q.EmployeeId is { } emp) query = query.Where(r => r.EmployeeId == emp);
        if (Enum.TryParse<LeaveRequestStatus>(q.Status, true, out var st)) query = query.Where(r => r.Status == st);
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, MaxPageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<LeaveRequestDto> { Items = await ToDtosAsync(db, rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<IReadOnlyList<LeaveRequestDto>> MineAsync(CancellationToken ct = default)
    {
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return [];
        var rows = await db.LeaveRequests.AsNoTracking().Include(r => r.LeaveType)
            .Where(r => r.EmployeeId == me.Id).OrderByDescending(r => r.Id).Take(100).ToListAsync(ct);
        return await ToDtosAsync(db, rows, ct);
    }

    public async Task<Result<LeaveCheckDto>> CheckAsync(SaveLeaveRequest r, long? excludeId, CancellationToken ct = default)
    {
        var type = await db.LeaveTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == r.LeaveTypeId && t.IsActive, ct);
        if (type is null) return Result<LeaveCheckDto>.Fail("نوع الإجازة غير موجود أو غير مفعّل");
        var (employee, error) = await EmployeeAsync(r.EmployeeId, ct, departure: type.Kind == LeaveKind.Departure);
        if (employee is null) return Result<LeaveCheckDto>.Fail(error!);
        return Result<LeaveCheckDto>.Ok(await EvaluateAsync(db, employee, type, r, excludeId, ct));
    }

    public async Task<Result<LeaveRequestDto>> CreateAsync(SaveLeaveRequest r, CancellationToken ct = default)
    {
        var type = await db.LeaveTypes.FirstOrDefaultAsync(t => t.Id == r.LeaveTypeId && t.IsActive, ct);
        if (type is null) return Result<LeaveRequestDto>.Fail("نوع الإجازة غير موجود أو غير مفعّل");
        var (employee, error) = await EmployeeAsync(r.EmployeeId, ct, departure: type.Kind == LeaveKind.Departure);
        if (employee is null) return Result<LeaveRequestDto>.Fail(error!);
        var check = await EvaluateAsync(db, employee, type, r, null, ct);
        if (check.Problems.Count > 0) return Result<LeaveRequestDto>.Fail(check.Problems[0]);

        var l = new LeaveRequest { EmployeeId = employee.Id, LeaveTypeId = type.Id, LeaveType = type };
        Apply(l, r, type, check.Quantity);
        db.LeaveRequests.Add(l);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Created", "LeaveRequest", l.Id, $"{type.Name}: {employee.FullName}", ct: ct);
        return Result<LeaveRequestDto>.Ok((await ToDtosAsync(db, [l], ct))[0]);
    }

    public async Task<Result<LeaveRequestDto>> UpdateAsync(long id, SaveLeaveRequest r, CancellationToken ct = default)
    {
        var l = await FindTrackedAsync(id, ct);
        if (l is null) return Result<LeaveRequestDto>.Fail(NotFound);
        if (l.Status is not (LeaveRequestStatus.Draft or LeaveRequestStatus.Returned))
            return Result<LeaveRequestDto>.Fail("لا يُعدَّل الطلب بعد تقديمه");
        if (!CoreGuards.IsCurrent(l.RowVersion, r.RowVersion)) return Result<LeaveRequestDto>.Fail(CoreGuards.Stale);
        var employee = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == l.EmployeeId, ct);
        var type = await db.LeaveTypes.FirstOrDefaultAsync(t => t.Id == r.LeaveTypeId && t.IsActive, ct);
        if (type is null) return Result<LeaveRequestDto>.Fail("نوع الإجازة غير موجود أو غير مفعّل");
        var check = await EvaluateAsync(db, employee, type, r with { EmployeeId = employee.Id }, id, ct);
        if (check.Problems.Count > 0) return Result<LeaveRequestDto>.Fail(check.Problems[0]);

        l.LeaveTypeId = type.Id;
        l.LeaveType = type;
        Apply(l, r, type, check.Quantity);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<LeaveRequestDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Updated", "LeaveRequest", l.Id, type.Name, ct: ct);
        return Result<LeaveRequestDto>.Ok((await ToDtosAsync(db, [l], ct))[0]);
    }

    // All of it inside the transaction: a retried one starts from a cleared change tracker, so the request is read again.
    public Task<Result<LeaveRequestDto>> SubmitAsync(long id, CancellationToken ct = default) =>
        db.InTransactionAsync(() => SubmitCoreAsync(id, ct), x => x.Succeeded, ct);

    private async Task<Result<LeaveRequestDto>> SubmitCoreAsync(long id, CancellationToken ct)
    {
        var l = await FindTrackedAsync(id, ct);
        if (l is null) return Result<LeaveRequestDto>.Fail(NotFound);
        if (l.Status is not (LeaveRequestStatus.Draft or LeaveRequestStatus.Returned))
            return Result<LeaveRequestDto>.Fail("الطلب مقدّم مسبقاً أو مغلق");
        if (!l.LeaveType.IsActive) return Result<LeaveRequestDto>.Fail("نوع الإجازة غير مفعّل");
        if (l.LeaveType.WorkflowDefinitionId is not { } workflowId)
            return Result<LeaveRequestDto>.Fail("لم يُحدَّد مسار اعتماد لهذا النوع. يحدده مدير النظام من إعدادات الإجازات");

        var employee = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == l.EmployeeId, ct);
        var check = await EvaluateAsync(db, employee, l.LeaveType, AsRequest(l), l.Id, ct);
        if (check.Problems.Count > 0) return Result<LeaveRequestDto>.Fail(check.Problems[0]);

        var title = $"{l.LeaveType.Name}: {employee.FullName} ({l.FromDate:yyyy-MM-dd} → {l.ToDate:yyyy-MM-dd})";
        var inMail = (await HrCommon.SettingsAsync(db, ct)).LeaveInMail;
        var submitted = await approvals.SubmitAsync(new SubmitApprovalRequest(RequestType, "HR", l.Id, title, workflowId, InCorrespondence: inMail), ct);
        if (!submitted.Succeeded) return Result<LeaveRequestDto>.Fail(submitted.Error!);
        l.Status = LeaveRequestStatus.Submitted;
        l.ApprovalRequestId = submitted.Value!.Id;
        l.DecisionNote = null;
        l.Quantity = check.Quantity;
        await db.SaveChangesAsync(ct);
        if (inMail && mail is not null) await mail.AttachFormsAsync(submitted.Value.Id, ct);
        await audit.WriteAsync("Submitted", "LeaveRequest", l.Id, title, ct: ct);
        return Result<LeaveRequestDto>.Ok((await ToDtosAsync(db, [l], ct))[0]);
    }

    public async Task<Result<LeaveRequestDto>> CancelAsync(long id, CancellationToken ct = default)
    {
        var l = await FindTrackedAsync(id, ct);
        if (l is null) return Result<LeaveRequestDto>.Fail(NotFound);
        if (l.Status is not (LeaveRequestStatus.Draft or LeaveRequestStatus.Returned))
            return Result<LeaveRequestDto>.Fail("لا يُلغى إلا طلب مسودة أو معاد");
        l.Status = LeaveRequestStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Cancelled", "LeaveRequest", l.Id, l.LeaveType.Name, ct: ct);
        return Result<LeaveRequestDto>.Ok((await ToDtosAsync(db, [l], ct))[0]);
    }

    public Task<Result<LeaveRequestDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            var l = await FindTrackedAsync(id, ct);
            if (l is null) return Result<LeaveRequestDto>.Fail(NotFound);
            if (l.Status != LeaveRequestStatus.Submitted || l.ApprovalRequestId is not { } requestId)
                return Result<LeaveRequestDto>.Fail("لا يُسحب إلا طلب بانتظار الاعتماد");
            if (await ApprovalService.WithdrawErrorAsync(db, scope, user, requestId, ct) is { } notYours) return Result<LeaveRequestDto>.Fail(notYours);
            var withdrawn = await approvals.WithdrawAsync(requestId, reason, ct);
            if (!withdrawn.Succeeded) return Result<LeaveRequestDto>.Fail(withdrawn.Error!);
            l.Status = LeaveRequestStatus.Cancelled;
            l.DecisionNote = CoreGuards.Clean(reason);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Withdrawn", "LeaveRequest", l.Id, l.LeaveType.Name, newValues: l.DecisionNote, ct: ct);
            return Result<LeaveRequestDto>.Ok((await ToDtosAsync(db, [l], ct))[0]);
        }, x => x.Succeeded, ct);

    public async Task<Result<ApprovalProgressDto>> ProgressAsync(long id, bool mineOnly, CancellationToken ct = default)
    {
        var l = await (await ReadableAsync(mineOnly, ct)).Where(r => r.Id == id).Select(r => new { r.ApprovalRequestId }).FirstOrDefaultAsync(ct);
        return l is null ? Result<ApprovalProgressDto>.Fail(NotFound) : Result<ApprovalProgressDto>.Ok(await TrailAsync(l.ApprovalRequestId, ct));
    }

    public async Task<Result<LeaveFormFile>> PrintAsync(long id, bool mineOnly, CancellationToken ct = default)
    {
        var l = await (await ReadableAsync(mineOnly, ct)).Include(r => r.LeaveType).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (l is null) return Result<LeaveFormFile>.Fail(NotFound);
        if (l.Status == LeaveRequestStatus.Draft) return Result<LeaveFormFile>.Fail("لا يُطبع الطلب قبل تقديمه");
        var by = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var file = await LeaveForms.RenderAsync(db, l, by, ct);
        await audit.WriteAsync("Printed", "LeaveRequest", l.Id, l.Number ?? l.LeaveType.Name, ct: ct);
        return Result<LeaveFormFile>.Ok(file);
    }

    /// <summary>Self-service reads the caller's own requests only; everyone else goes through the HR scope.</summary>
    private async Task<IQueryable<LeaveRequest>> ReadableAsync(bool mineOnly, CancellationToken ct)
    {
        if (!mineOnly) return await ScopedAsync(ct);
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;
        return db.LeaveRequests.AsNoTracking().Where(r => r.EmployeeId == me);
    }

    private async Task<ApprovalProgressDto> TrailAsync(long? approvalRequestId, CancellationToken ct) =>
        (approvalRequestId is { } rid ? await approvals.ProgressAsync(rid, ct) : null)
        ?? new ApprovalProgressDto("NotSubmitted", null, null, null, []);

    public async Task<Result<IReadOnlyList<SubstituteDto>>> SubstitutesAsync(CancellationToken ct = default)
    {
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return Result<IReadOnlyList<SubstituteDto>>.Fail("حسابك غير مرتبط بسجل موظف");
        var units = await UnitTree.WithUnitsBelowAsync(db, [me.OrgUnitId], ct);
        if (await db.OrgUnits.Where(u => u.Id == me.OrgUnitId).Select(u => u.ParentId).FirstOrDefaultAsync(ct) is { } above) units.Add(above);
        return Result<IReadOnlyList<SubstituteDto>>.Ok(await db.Employees.AsNoTracking()
            .Where(e => units.Contains(e.OrgUnitId) && e.Id != me.Id && e.Status == EmployeeStatus.Active)
            .OrderBy(e => e.FullName).Take(500).Select(e => new SubstituteDto(e.Id, e.EmployeeNumber, e.FullName)).ToListAsync(ct));
    }

    // ---- balances ----

    public async Task<Result<IReadOnlyList<LeaveBalanceDto>>> BalancesAsync(long? employeeId, int year, CancellationToken ct = default)
    {
        var (employee, error) = await EmployeeAsync(employeeId, ct, toRead: true);
        if (employee is null) return Result<IReadOnlyList<LeaveBalanceDto>>.Fail(error!);
        var types = (await db.LeaveTypes.AsNoTracking().Where(t => t.IsActive && t.DeductsBalance).OrderBy(t => t.Name).ToListAsync(ct))
            .Where(t => t.AppliesTo(employee.Category)).ToList();
        var moves = await db.LeaveBalanceMovements.AsNoTracking()
            .Where(m => m.EmployeeId == employee.Id && m.Year == year).ToListAsync(ct);
        var pending = await db.LeaveRequests.AsNoTracking()
            .Where(r => r.EmployeeId == employee.Id && r.Status == LeaveRequestStatus.Submitted && r.FromDate.Year == year)
            .GroupBy(r => r.LeaveTypeId).Select(g => new { g.Key, Qty = g.Sum(r => r.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        IReadOnlyList<LeaveBalanceDto> list = types.Select(t =>
        {
            var mine = moves.Where(m => m.LeaveTypeId == t.Id).ToList();
            // A correction is neither entitlement nor leave taken; a reversed leave was not taken after all.
            var adjusted = mine.Where(m => m.Kind == LeaveMovementKind.Adjustment).Sum(m => m.Quantity);
            var entitled = mine.Where(m => m.Quantity > 0 && m.Kind is not (LeaveMovementKind.Adjustment or LeaveMovementKind.Reversal)).Sum(m => m.Quantity);
            var balance = mine.Sum(m => m.Quantity);
            return new LeaveBalanceDto(t.Id, t.Name, t.Unit.ToString(), year, entitled, entitled + adjusted - balance,
                pending.GetValueOrDefault(t.Id), balance, adjusted);
        }).ToList();
        return Result<IReadOnlyList<LeaveBalanceDto>>.Ok(list);
    }

    public async Task<Result<IReadOnlyList<DepartureUsageDto>>> DeparturesAsync(long? employeeId, int year, int month, CancellationToken ct = default)
    {
        if (!ShiftService.ValidMonth(year, month)) return Result<IReadOnlyList<DepartureUsageDto>>.Fail("الشهر غير صالح");
        var (employee, error) = await EmployeeAsync(employeeId, ct, toRead: true);
        if (employee is null) return Result<IReadOnlyList<DepartureUsageDto>>.Fail(error!);
        return Result<IReadOnlyList<DepartureUsageDto>>.Ok(await AttendanceService.DepartureUsageAsync(db, employee, year, month, ct));
    }

    public async Task<Result<IReadOnlyList<LeaveMovementDto>>> MovementsAsync(long employeeId, int year, CancellationToken ct = default)
    {
        var (employee, error) = await EmployeeAsync(employeeId, ct, toRead: true);
        if (employee is null) return Result<IReadOnlyList<LeaveMovementDto>>.Fail(error!);
        var names = await db.LeaveTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        IReadOnlyList<LeaveMovementDto> rows = (await db.LeaveBalanceMovements.AsNoTracking()
                .Where(m => m.EmployeeId == employee.Id && m.Year == year).OrderBy(m => m.Id).ToListAsync(ct))
            .Select(m => new LeaveMovementDto(m.Id, m.LeaveTypeId, names.GetValueOrDefault(m.LeaveTypeId) ?? string.Empty, m.Year,
                m.Quantity, m.Kind.ToString(), m.SourceType, m.SourceId, m.Note, m.CreatedAt)).ToList();
        return Result<IReadOnlyList<LeaveMovementDto>>.Ok(rows);
    }

    public async Task<Result<LeaveMovementDto>> AdjustAsync(LeaveAdjustmentRequest r, CancellationToken ct = default)
    {
        var (employee, error) = await EmployeeAsync(r.EmployeeId, ct);
        if (employee is null) return Result<LeaveMovementDto>.Fail(error!);
        var type = await db.LeaveTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == r.LeaveTypeId, ct);
        if (type is null) return Result<LeaveMovementDto>.Fail("نوع الإجازة غير موجود");
        if (!Enum.TryParse<LeaveMovementKind>(r.Kind, true, out var kind) || kind is not (LeaveMovementKind.Opening or LeaveMovementKind.Adjustment))
            return Result<LeaveMovementDto>.Fail("نوع الحركة يجب أن يكون رصيداً افتتاحياً أو تسوية");
        var note = CoreGuards.Clean(r.Note);
        if (note.Length is 0 or > 1000) return Result<LeaveMovementDto>.Fail("سبب التسوية مطلوب ولا يتجاوز 1000 حرف");
        if (r.Quantity == 0 || Math.Abs(r.Quantity) > 1000) return Result<LeaveMovementDto>.Fail("الكمية غير صالحة");
        if (r.Year is < 2000 or > 2100) return Result<LeaveMovementDto>.Fail("السنة غير صالحة");
        if (kind == LeaveMovementKind.Opening && await db.LeaveBalanceMovements.AnyAsync(m =>
                m.EmployeeId == employee.Id && m.LeaveTypeId == type.Id && m.Year == r.Year && m.Kind == LeaveMovementKind.Opening, ct))
            return Result<LeaveMovementDto>.Fail("الرصيد الافتتاحي مسجّل لهذه السنة. استخدم التسوية للتصحيح");

        var m = new LeaveBalanceMovement
        {
            EmployeeId = employee.Id, LeaveTypeId = type.Id, Year = r.Year, Quantity = r.Quantity, Kind = kind,
            SourceType = "Manual", Note = note,
        };
        db.LeaveBalanceMovements.Add(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Adjusted", "LeaveBalance", employee.Id, type.Name, newValues: $"{kind} {r.Quantity} {r.Year}: {note}", ct: ct);
        return Result<LeaveMovementDto>.Ok(new LeaveMovementDto(m.Id, type.Id, type.Name, m.Year, m.Quantity, kind.ToString(),
            m.SourceType, null, m.Note, m.CreatedAt));
    }

    public async Task<Result<LeaveGrantResult>> GrantYearAsync(int year, CancellationToken ct = default)
    {
        if (year is < 2000 or > 2100) return Result<LeaveGrantResult>.Fail("السنة غير صالحة");
        var types = await db.LeaveTypes.AsNoTracking().Where(t => t.IsActive && t.DeductsBalance).ToListAsync(ct);
        var employees = await (await EmployeeService.ScopedQueryAsync(db, scope, ct))
            .Where(e => e.Status == EmployeeStatus.Active).ToListAsync(ct);
        var empIds = employees.Select(e => e.Id).ToList();
        var typeIds = types.Select(t => t.Id).ToList();
        var existing = await db.LeaveBalanceMovements.AsNoTracking()
            .Where(m => empIds.Contains(m.EmployeeId) && typeIds.Contains(m.LeaveTypeId) && (m.Year == year || m.Year == year - 1))
            .ToListAsync(ct);

        int granted = 0, carried = 0, skipped = 0;
        foreach (var e in employees)
        foreach (var t in types.Where(t => t.AppliesTo(e.Category)))
        {
            var mine = existing.Where(m => m.EmployeeId == e.Id && m.LeaveTypeId == t.Id).ToList();
            if (t.AnnualEntitlement > 0)
            {
                if (mine.Any(m => m.Year == year && m.Kind == LeaveMovementKind.Entitlement)) skipped++;
                else
                {
                    db.LeaveBalanceMovements.Add(Movement(e.Id, t.Id, year, t.AnnualEntitlement, LeaveMovementKind.Entitlement, "Grant", null,
                        $"استحقاق سنة {year}"));
                    granted++;
                }
            }

            // What is left of a year moves on, or lapses, once that year is over: opening the next one in December took the rest
            // of this one away from everybody (QA 93). Run again in January, it carries.
            if (year > HrCommon.TodayLocal().Year) continue;
            var last = mine.Where(m => m.Year == year - 1).ToList();
            if (last.Count == 0 || mine.Any(m => m.Year == year && m.Kind == LeaveMovementKind.CarryOver)) continue;
            var remaining = last.Sum(m => m.Quantity);
            if (remaining <= 0) continue;
            var carry = t.MaxCarryOver is { } cap ? Math.Min(remaining, cap) : remaining;
            if (carry > 0)
            {
                db.LeaveBalanceMovements.Add(Movement(e.Id, t.Id, year, carry, LeaveMovementKind.CarryOver, "Grant", null, $"مرحّل من {year - 1}"));
                carried++;
            }
            if (remaining - carry > 0)
                db.LeaveBalanceMovements.Add(Movement(e.Id, t.Id, year - 1, -(remaining - carry), LeaveMovementKind.Expiry, "Grant", null,
                    $"سقط عند الترحيل إلى {year}"));
            // A carry-over marker even when nothing carried, so a second run does not expire twice.
            if (carry == 0)
                db.LeaveBalanceMovements.Add(Movement(e.Id, t.Id, year, 0, LeaveMovementKind.CarryOver, "Grant", null, $"لا ترحيل من {year - 1}"));
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Granted", "LeaveBalance", year, $"استحقاق إجازات {year}",
            newValues: $"granted={granted}, carried={carried}, skipped={skipped}", ct: ct);
        return Result<LeaveGrantResult>.Ok(new LeaveGrantResult(granted, carried, skipped));
    }

    public Task<Result<LeaveRecountResult>> RecountYearAsync(int year, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            if (year is < 2000 or > 2100) return Result<LeaveRecountResult>.Fail("السنة غير صالحة");
            var employees = await (await EmployeeService.ScopedQueryAsync(db, scope, ct)).ToDictionaryAsync(e => e.Id, ct);
            var ids = employees.Keys.ToList();
            var leaves = await db.LeaveRequests.Include(l => l.LeaveType)
                .Where(l => ids.Contains(l.EmployeeId) && l.Status == LeaveRequestStatus.Approved && l.FromDate.Year == year
                    && l.LeaveType.CountWorkingDaysOnly && l.LeaveType.Kind != LeaveKind.Departure)
                .OrderBy(l => l.Id).ToListAsync(ct);

            int corrected = 0, skipped = 0;
            decimal returned = 0;
            foreach (var l in leaves)
            {
                // The leave replaced the employee's shifts on the roster, so which of its days were rest is no longer known.
                if (await HrCommon.WorksByRosterAsync(db, employees[l.EmployeeId], l.FromDate, l.ToDate, ct)) { skipped++; continue; }
                var (days, _) = await HrCommon.WorkingDaysAsync(db, employees[l.EmployeeId], l.FromDate, l.ToDate, ct);
                var less = l.Quantity - days;
                if (less <= 0) continue;
                if (l.LeaveType.DeductsBalance)
                {
                    db.LeaveBalanceMovements.Add(Movement(l.EmployeeId, l.LeaveTypeId, l.FromDate.Year, less, LeaveMovementKind.Reversal,
                        "LeaveRequest", l.Id, $"أيام عطلة داخل الإجازة {l.Number}"));
                    returned += less;
                }
                await audit.WriteAsync("Recounted", "LeaveRequest", l.Id, l.Number, $"{l.Quantity:0.##}", $"{days}", ct);
                l.Quantity = days;
                corrected++;
            }
            await db.SaveChangesAsync(ct);
            if (corrected > 0)
                await audit.WriteAsync("Recounted", "LeaveBalance", year, $"إعادة احتساب إجازات {year}",
                    newValues: $"corrected={corrected}, returned={returned:0.##}, skipped={skipped}", ct: ct);
            return Result<LeaveRecountResult>.Ok(new LeaveRecountResult(corrected, returned, skipped));
        }, x => x.Succeeded, ct);

    // ---- rules ----

    internal static LeaveBalanceMovement Movement(long employeeId, long typeId, int year, decimal qty, LeaveMovementKind kind,
        string sourceType, long? sourceId, string? note) => new()
    {
        EmployeeId = employeeId, LeaveTypeId = typeId, Year = year, Quantity = qty, Kind = kind,
        SourceType = sourceType, SourceId = sourceId, Note = note,
    };

    /// <summary>
    /// The instant check: quantity, category, dates, substitute and overlaps, then the balance after this
    /// request and every other pending one. Problems are in display order; the first blocks saving.
    /// </summary>
    internal static async Task<LeaveCheckDto> EvaluateAsync(AppDbContext db, Employee employee, LeaveType type,
        SaveLeaveRequest r, long? excludeId, CancellationToken ct)
    {
        var problems = new List<string>();
        decimal qty = 0;
        var allDays = false;
        if (employee.Status != EmployeeStatus.Active) problems.Add("الموظف ليس على رأس عمله");
        if (!type.AppliesTo(employee.Category)) problems.Add("هذا النوع لا ينطبق على فئة الموظف");
        if (r.FromDate == default || r.ToDate == default || r.ToDate < r.FromDate) problems.Add("تاريخ البداية والنهاية غير صالحين");
        else if (r.FromDate.Year != r.ToDate.Year) problems.Add($"الفترة تمتد على سنتين، والرصيد سنوي. قدّم طلباً حتى 31/12/{r.FromDate.Year} وآخر من 1/1/{r.ToDate.Year}");
        var reason = CoreGuards.Clean(r.Reason);
        if (reason.Length > 1000) problems.Add("السبب أطول من 1000 حرف");

        TimeOnly fromTime = default, toTime = default;
        if (type.Kind == LeaveKind.Departure)
        {
            if (r.FromDate != r.ToDate) problems.Add("المغادرة في يوم واحد");
            if (!HrCommon.TryTime(r.FromTime, out fromTime) || !HrCommon.TryTime(r.ToTime, out toTime) || toTime <= fromTime)
                problems.Add("وقت المغادرة غير صالح");
        }

        if (problems.Count == 0)
        {
            if (type.Kind == LeaveKind.Departure) qty = WorkCalendar.Hours(fromTime, toTime);
            else if (type.CountWorkingDaysOnly) (qty, allDays) = await HrCommon.WorkingDaysAsync(db, employee, r.FromDate, r.ToDate, ct);
            else qty = r.ToDate.DayNumber - r.FromDate.DayNumber + 1;
            if (qty <= 0) problems.Add("لا توجد أيام عمل في الفترة المختارة");
            if (type.MaxHoursPerRequest is { } most && qty > most) problems.Add($"المغادرة الواحدة {most:0.##} ساعات على الأكثر");
        }
        if (type.MinNoticeDays is { } notice && r.FromDate != default
            && r.FromDate.DayNumber - HrCommon.TodayLocal().DayNumber < notice)
            problems.Add($"يُقدَّم هذا الطلب قبل {notice} أيام من بدايته على الأقل");

        if (type.RequiresSubstitute && r.SubstituteEmployeeId is null) problems.Add("البديل مطلوب لهذا النوع");
        if (r.SubstituteEmployeeId is { } sub)
        {
            var s = await db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sub, ct);
            if (s is null || s.Status != EmployeeStatus.Active) problems.Add("البديل غير موجود أو ليس على رأس عمله");
            else if (s.Id == employee.Id) problems.Add("لا يكون الموظف بديلاً عن نفسه");
            else if (r.ToDate >= r.FromDate && await OverlapsAsync(db, s.Id, r.FromDate, r.ToDate, null, ct))
                problems.Add("البديل في إجازة خلال الفترة نفسها");
        }

        if (r.ToDate >= r.FromDate && r.FromDate != default)
        {
            var others = await db.LeaveRequests.AsNoTracking().Include(x => x.LeaveType)
                .Where(x => x.EmployeeId == employee.Id && x.Id != (excludeId ?? 0)
                    && (x.Status == LeaveRequestStatus.Submitted || x.Status == LeaveRequestStatus.Approved)
                    && x.FromDate <= r.ToDate && r.FromDate <= x.ToDate)
                .ToListAsync(ct);
            var clash = others.Any(x =>
                type.Kind != LeaveKind.Departure || x.LeaveType.Kind != LeaveKind.Departure
                || (x.FromTime < toTime && fromTime < x.ToTime));
            if (clash) problems.Add("يتداخل مع طلب آخر للموظف في الفترة نفسها");
        }

        decimal? balance = null, after = null;
        var sufficient = true;
        if (type.DeductsBalance && r.FromDate != default)
        {
            var year = r.FromDate.Year;
            var movements = await db.LeaveBalanceMovements.AsNoTracking()
                .Where(m => m.EmployeeId == employee.Id && m.LeaveTypeId == type.Id && m.Year == year).SumAsync(m => m.Quantity, ct);
            var pending = await db.LeaveRequests.AsNoTracking()
                .Where(x => x.EmployeeId == employee.Id && x.LeaveTypeId == type.Id && x.Id != (excludeId ?? 0)
                    && x.Status == LeaveRequestStatus.Submitted && x.FromDate.Year == year)
                .SumAsync(x => x.Quantity, ct);
            balance = movements - pending;
            after = balance - qty;
            sufficient = after >= 0;
            if (!sufficient) problems.Add("الرصيد لا يكفي");
        }
        return new LeaveCheckDto(qty, balance, after, sufficient, problems,
            qty > 0 && type.MonthlyLimitHours is not null ? await MonthAsync(db, employee, type, r.FromDate, excludeId, qty, ct,
                new LeaveRequest { FromDate = r.FromDate, ToDate = r.ToDate, FromTime = fromTime, ToTime = toTime }) : null, allDays,
            r.FromDate == default ? 0 : DaysLate(r.FromDate, HrCommon.TodayLocal()));
    }

    /// <summary>How long after its first day a request was made.</summary>
    internal static int DaysLate(DateOnly from, DateOnly asked) => Math.Max(0, asked.DayNumber - from.DayNumber);

    /// <summary>The month of <paramref name="day"/> for one departure type. <paramref name="adding"/> is a request not yet
    /// counted, <paramref name="asking"/> when it is for: it goes with the pending ones.</summary>
    internal static async Task<DepartureUsageDto?> MonthAsync(AppDbContext db, Employee employee, LeaveType type, DateOnly day, long? excludeId, decimal adding, CancellationToken ct, LeaveRequest asking) =>
        (await AttendanceService.DepartureUsageAsync(db, employee, day.Year, day.Month, ct, excludeId, asking)).FirstOrDefault(u => u.LeaveTypeId == type.Id) is { } usage
            ? usage with { Pending = usage.Pending + adding } : null;

    internal static Task<bool> OverlapsAsync(AppDbContext db, long employeeId, DateOnly from, DateOnly to, long? excludeId, CancellationToken ct) =>
        db.LeaveRequests.AsNoTracking().AnyAsync(x => x.EmployeeId == employeeId && x.Id != (excludeId ?? 0)
            && (x.Status == LeaveRequestStatus.Submitted || x.Status == LeaveRequestStatus.Approved)
            && x.LeaveType.Kind != LeaveKind.Departure && x.FromDate <= to && from <= x.ToDate, ct);

    internal static SaveLeaveRequest AsRequest(LeaveRequest l) => new(l.EmployeeId, l.LeaveTypeId, l.FromDate, l.ToDate,
        l.FromTime?.ToString("HH:mm"), l.ToTime?.ToString("HH:mm"), l.SubstituteEmployeeId, l.Reason);

    private static void Apply(LeaveRequest l, SaveLeaveRequest r, LeaveType type, decimal qty)
    {
        l.FromDate = r.FromDate;
        l.ToDate = r.ToDate;
        l.FromTime = type.Kind == LeaveKind.Departure && HrCommon.TryTime(r.FromTime, out var f) ? f : null;
        l.ToTime = type.Kind == LeaveKind.Departure && HrCommon.TryTime(r.ToTime, out var t) ? t : null;
        l.Quantity = qty;
        l.SubstituteEmployeeId = r.SubstituteEmployeeId;
        l.Reason = CoreGuards.Clean(r.Reason);
    }

    /// <summary>Null id = the caller's own employee record; otherwise one inside the caller's scope.</summary>
    /// <param name="departure">A departure: the employee's own manager may file it for them (authority meeting 28/12),
    /// without holding HrLeave.Create.</param>
    private async Task<(Employee?, string?)> EmployeeAsync(long? employeeId, CancellationToken ct, bool toRead = false, bool departure = false)
    {
        if (employeeId is null)
        {
            var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
            return me is null ? (null, "حسابك غير مرتبط بسجل موظف") : (me, null);
        }
        var me2 = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me2?.Id == employeeId) return (me2, null);
        // Requests for someone else are HR's job: self-service alone never reaches a colleague's record.
        if (!await scope.HasPermissionAsync(toRead ? "HrLeave.View" : "HrLeave.Create", ct))
        {
            if (!toRead && departure && await ManagesAsync(employeeId.Value, ct) is { } mine) return (mine, null);
            return (null, toRead ? "لا تملك صلاحية الاطلاع على إجازات موظف آخر" : "لا تملك صلاحية تقديم طلب عن موظف آخر");
        }
        var e = await (await EmployeeService.ScopedQueryAsync(db, scope, ct)).FirstOrDefaultAsync(x => x.Id == employeeId, ct);
        return e is null ? (null, "الموظف غير موجود") : (e, null);
    }

    /// <summary>The employee, when the caller heads their unit. Units below are left out: their requests sit outside
    /// the caller's HR scope, so the filed request could not then be submitted or read.</summary>
    private async Task<Employee?> ManagesAsync(long employeeId, CancellationToken ct)
    {
        var managed = await scope.ManagedOrgUnitIdsAsync(ct);
        if (managed.Count == 0) return null;
        return await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId && managed.Contains(e.OrgUnitId), ct);
    }

    /// <summary>Requests of employees in scope, plus the caller's own.</summary>
    private async Task<IQueryable<LeaveRequest>> ScopedAsync(CancellationToken ct)
    {
        var q = db.LeaveRequests.AsNoTracking().Include(r => r.LeaveType);
        if (await scope.IsSystemAdminAsync(ct)) return q;
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;
        var ids = (await EmployeeService.ScopedQueryAsync(db, scope, ct)).Select(e => e.Id);
        return q.Where(r => r.EmployeeId == me || ids.Contains(r.EmployeeId));
    }

    private async Task<LeaveRequest?> FindTrackedAsync(long id, CancellationToken ct)
    {
        if (!await (await ScopedAsync(ct)).AnyAsync(r => r.Id == id, ct)) return null;
        return await db.LeaveRequests.Include(r => r.LeaveType).FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    internal static async Task<IReadOnlyList<LeaveRequestDto>> ToDtosAsync(AppDbContext db, IReadOnlyList<LeaveRequest> rows, CancellationToken ct)
    {
        var names = await HrCommon.NamesAsync(db, rows.Select(r => r.EmployeeId)
            .Concat(rows.Where(r => r.SubstituteEmployeeId is not null).Select(r => r.SubstituteEmployeeId!.Value)), ct);
        // The REQ number identifies a submitted request until approval gives it its own HR-LV number.
        var requestIds = rows.Where(r => r.ApprovalRequestId is not null).Select(r => r.ApprovalRequestId!.Value).Distinct().ToList();
        var requests = requestIds.Count == 0 ? []
            : await db.ApprovalRequests.AsNoTracking().Where(a => requestIds.Contains(a.Id)).Select(a => new { a.Id, a.Number, a.RequesterUserId })
                .ToDictionaryAsync(a => a.Id, ct);
        return rows.Select(r => new LeaveRequestDto(r.Id, r.Number, r.EmployeeId, names.GetValueOrDefault(r.EmployeeId),
            r.LeaveTypeId, r.LeaveType?.Name ?? string.Empty, r.LeaveType?.Kind.ToString() ?? string.Empty,
            r.LeaveType?.Unit.ToString() ?? string.Empty, r.FromDate, r.ToDate, r.FromTime?.ToString("HH:mm"),
            r.ToTime?.ToString("HH:mm"), r.Quantity, r.SubstituteEmployeeId,
            r.SubstituteEmployeeId is { } s ? names.GetValueOrDefault(s) : null, r.Reason, r.Status.ToString(),
            r.ApprovalRequestId, r.DecidedAt, r.DecisionNote, r.CreatedAt, HrCommon.B64(r.RowVersion),
            r.ApprovalRequestId is { } rid ? requests.GetValueOrDefault(rid)?.Number : null,
            r.ApprovalRequestId is { } qid ? requests.GetValueOrDefault(qid)?.RequesterUserId : null)).ToList();
    }
}

/// <summary>
/// Approved leave: number, balance movement and roster cells in the approval transaction. Throwing
/// <see cref="DomainException"/> rolls the approval back — e.g. when the balance no longer covers it.
/// </summary>
public sealed class LeaveEffectHandler(AppDbContext db, INumberingService numbering, IAuditWriter audit) : IApprovalEffect
{
    public const string Numbering = "LeaveRequest";
    public string RequestType => LeaveService.RequestType;

    public async Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var l = await LoadAsync(request, ct);
        if (l.Status != LeaveRequestStatus.Submitted) throw new DomainException("الطلب ليس بانتظار الاعتماد");
        var employee = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == l.EmployeeId, ct);
        var check = await LeaveService.EvaluateAsync(db, employee, l.LeaveType, LeaveService.AsRequest(l), l.Id, ct);
        if (check.Problems.Count > 0) throw new DomainException(check.Problems[0]);

        l.Number = await numbering.GenerateNumberAsync(Numbering, ct: ct)
            ?? throw new DomainException("قالب ترقيم الإجازات غير معرّف");
        l.Status = LeaveRequestStatus.Approved;
        l.DecidedAt = DateTime.UtcNow;
        l.Quantity = check.Quantity;
        if (l.LeaveType.DeductsBalance)
            db.LeaveBalanceMovements.Add(LeaveService.Movement(l.EmployeeId, l.LeaveTypeId, l.FromDate.Year, -l.Quantity,
                LeaveMovementKind.Taken, "LeaveRequest", l.Id, l.Number));

        // Whole-day leave and missions turn the roster cells into leave (slide 14).
        if (l.LeaveType.Kind != LeaveKind.Departure)
        {
            var cells = await db.ShiftAssignments.Where(a => a.EmployeeId == l.EmployeeId && a.Date >= l.FromDate && a.Date <= l.ToDate)
                .ToDictionaryAsync(a => a.Date, ct);
            var away = await Secondments.LoadAsync(db, l.FromDate, l.ToDate, ct);
            for (var d = l.FromDate; d <= l.ToDate; d = d.AddDays(1))
            {
                if (!cells.TryGetValue(d, out var cell))
                    db.ShiftAssignments.Add(cell = new ShiftAssignment { EmployeeId = l.EmployeeId, Date = d, SiteId = away.SiteOn(employee, d) });
                // A day of rest inside the leave stays one: it was not counted.
                else if (l.LeaveType.CountWorkingDaysOnly && cell.Kind == RosterCellKind.Rest) continue;
                cell.Kind = RosterCellKind.Leave;
                cell.ShiftTypeId = null;
                cell.LeaveRequestId = l.Id;
            }
        }
        // Approved after the day was over: what was out without a request no longer is.
        else if (l.FromTime is { } from && l.FromDate < HrCommon.TodayLocal())
        {
            await db.SaveChangesAsync(ct);
            await AttendanceService.RematchAsync(db, l.EmployeeId, HrCommon.ToUtc(l.FromDate.ToDateTime(from)), ct);
        }
        // The requester is told by the approval engine; the employee only when someone else filed it.
        if (employee.UserId is { } uid && uid != request.RequesterUserId)
            HrCommon.Notify(db, uid, "اعتُمد طلبك", $"{l.LeaveType.Name} {l.Number}", "LeaveRequest", l.Id);
        // HR is not a stage of the path, so this is how it learns of the leave.
        foreach (var hr in await HrCommon.WatchersAsync(db, [employee.OrgUnitId], "HrLeave.Edit", ct))
            if (hr != employee.UserId && hr != request.RequesterUserId)
                HrCommon.Notify(db, hr, $"إجازة معتمدة {l.Number}", $"{employee.FullName}: {l.LeaveType.Name}، {l.FromDate:yyyy-MM-dd} إلى {l.ToDate:yyyy-MM-dd}.",
                    Email.EmailTopics.LeaveNotice, l.Id);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Approved", "LeaveRequest", l.Id, l.Number, newValues: $"{l.Quantity}", ct: ct);
    }

    public async Task<ApprovalDescription> DescribeAsync(ApprovalRequest request, CancellationToken ct)
    {
        var l = await LoadAsync(request, ct);
        var e = await db.Employees.AsNoTracking().FirstAsync(x => x.Id == l.EmployeeId, ct);
        var unit = await db.OrgUnits.Where(u => u.Id == e.OrgUnitId).Select(u => u.Name).FirstOrDefaultAsync(ct);
        var substitute = l.SubstituteEmployeeId is { } s ? await db.Employees.Where(x => x.Id == s).Select(x => x.FullName).FirstOrDefaultAsync(ct) : null;
        var balance = !l.LeaveType.DeductsBalance ? (decimal?)null
            : await db.LeaveBalanceMovements.Where(m => m.EmployeeId == l.EmployeeId && m.LeaveTypeId == l.LeaveTypeId && m.Year == l.FromDate.Year).SumAsync(m => m.Quantity, ct);
        // With this request, whether still waiting or already approved.
        var month = l.LeaveType is { Kind: LeaveKind.Departure, MonthlyLimitHours: not null }
            ? await LeaveService.MonthAsync(db, await db.Employees.AsNoTracking().FirstAsync(x => x.Id == l.EmployeeId, ct), l.LeaveType, l.FromDate, l.Id, l.Quantity, ct, l) : null;
        var late = LeaveService.DaysLate(l.FromDate, DateOnly.FromDateTime(HrCommon.ToLocal(request.CreatedAt)));
        return new ApprovalDescription(ApprovalDescription.Facts(
            ("employee", e.FullName), ("orgUnit", unit), ("leaveType", l.LeaveType.Name),
            ("from", $"{l.FromDate:yyyy-MM-dd}"), ("to", $"{l.ToDate:yyyy-MM-dd}"),
            ("time", l.FromTime is { } f && l.ToTime is { } t ? $"{f:HH:mm} – {t:HH:mm}" : null), ("daysLate", late > 0 ? $"{late}" : null),
            (l.LeaveType.Unit == LeaveUnit.Hours ? "hours" : "days", $"{l.Quantity:0.##}"), ("balance", balance is { } b ? $"{b:0.##}" : null),
            ("monthDepartures", month is null ? null : $"{month.Used + month.Pending + month.Unasked:0.##} / {month.LimitHours:0.##}"),
            ("overMonthLimit", month is { Over: > 0 } ? $"{month.Over:0.##}" : null),
            ("substitute", substitute), ("reason", l.Reason)), [], []);
    }

    public async Task<string?> ResultNumberAsync(ApprovalRequest request, CancellationToken ct) =>
        (await db.LeaveRequests.FindAsync([request.SourceId], ct))?.Number;

    public async Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) =>
        await DecideAsync(request, LeaveRequestStatus.Rejected, reason, "رُفض طلبك", ct);

    public async Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) =>
        await DecideAsync(request, LeaveRequestStatus.Returned, reason, "أُعيد طلبك للتعديل", ct);

    private async Task DecideAsync(ApprovalRequest request, LeaveRequestStatus status, string reason, string title, CancellationToken ct)
    {
        var l = await LoadAsync(request, ct);
        l.Status = status;
        l.DecisionNote = reason;
        l.DecidedAt = DateTime.UtcNow;
        var uid = await db.Employees.Where(e => e.Id == l.EmployeeId).Select(e => e.UserId).FirstOrDefaultAsync(ct);
        if (uid is { } u && u != request.RequesterUserId)
            HrCommon.Notify(db, u, title, $"{l.LeaveType.Name}: {reason}", "LeaveRequest", l.Id);
        await audit.WriteAsync(status.ToString(), "LeaveRequest", l.Id, l.LeaveType.Name, newValues: reason, ct: ct);
    }

    private async Task<LeaveRequest> LoadAsync(ApprovalRequest request, CancellationToken ct) =>
        await db.LeaveRequests.Include(x => x.LeaveType).FirstOrDefaultAsync(x => x.Id == request.SourceId, ct)
        ?? throw new DomainException("طلب الإجازة غير موجود");
}
