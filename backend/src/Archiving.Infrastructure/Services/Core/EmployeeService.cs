using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Domain.Core;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Core;

/// <summary>
/// The core employee register.
///
/// <para><b>Row scope.</b> A system administrator sees every employee. Anyone else sees the employees
/// of the units they belong to or manage. The platform's wider scope model (own unit / a named site /
/// the whole authority, per role) is not built yet; until it is, this is the narrow default — it can
/// under-show to an HR officer, and never over-shows.</para>
/// </summary>
public sealed class EmployeeService(AppDbContext db, IAuditWriter audit, IAccessScope scope) : IEmployeeService
{
    private const string NotFound = "الموظف غير موجود";
    private const int MaxPageSize = 200;

    public async Task<PagedResult<EmployeeDto>> ListAsync(EmployeeListQuery q, CancellationToken ct = default)
    {
        var query = await ScopedAsync(ct);

        if (q.OrgUnitId is { } unitId) query = query.Where(e => e.OrgUnitId == unitId);
        if (q.SiteId is { } siteId)
        {
            var today = Hr.HrCommon.TodayLocal();
            var visitors = (await Hr.Secondments.LoadAsync(db, today, today, ct)).To(siteId);
            query = query.Where(e => e.SiteId == siteId || visitors.Contains(e.Id));
        }
        if (q.WithoutSite) query = query.Where(e => e.SiteId == null && e.Status != EmployeeStatus.Terminated);
        if (Enum.TryParse<EmployeeCategory>(q.Category, ignoreCase: true, out var category))
            query = query.Where(e => e.Category == category);
        if (Enum.TryParse<EmployeeStatus>(q.Status, ignoreCase: true, out var status))
            query = query.Where(e => e.Status == status);
        if (CoreGuards.CleanOrNull(q.Search) is { } term)
            query = query.Where(e => e.FullName.Contains(term) || e.EmployeeNumber.Contains(term) || e.JobTitle.Contains(term));

        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(e => e.EmployeeNumber)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

        return new PagedResult<EmployeeDto>
        {
            Items = await ToDtosAsync(rows, ct), Page = page, PageSize = pageSize, TotalCount = total,
        };
    }

    public async Task<Result<EmployeeDto>> GetAsync(long id, CancellationToken ct = default)
    {
        // Out of scope and missing answer alike, so the endpoint cannot be used to probe for ids.
        var e = await (await ScopedAsync(ct)).FirstOrDefaultAsync(x => x.Id == id, ct);
        return e is null ? Result<EmployeeDto>.Fail(NotFound) : Result<EmployeeDto>.Ok((await ToDtosAsync([e], ct))[0]);
    }

    public async Task<Result<EmployeeDto>> CreateAsync(SaveEmployeeRequest r, CancellationToken ct = default)
    {
        var (fields, error) = await ValidateAsync(r, existingId: null, ct);
        if (fields is null) return Result<EmployeeDto>.Fail(error!);

        var e = new Employee();
        Apply(e, fields);
        db.Employees.Add(e);
        await SeatOccupancy.SyncAsync(db, e, null, null, ct);
        await db.SaveChangesAsync(ct);

        var dto = (await ToDtosAsync([e], ct))[0];
        await audit.WriteAsync("Created", "Employee", e.Id, e.FullName, newValues: CoreGuards.Json(dto), ct: ct);
        return Result<EmployeeDto>.Ok(dto);
    }

    public async Task<Result<EmployeeDto>> UpdateAsync(long id, SaveEmployeeRequest r, CancellationToken ct = default)
    {
        var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return Result<EmployeeDto>.Fail(NotFound);
        if (!CoreGuards.IsCurrent(e.RowVersion, r.RowVersion)) return Result<EmployeeDto>.Fail(CoreGuards.Stale);

        var (fields, error) = await ValidateAsync(r, existingId: id, ct);
        if (fields is null) return Result<EmployeeDto>.Fail(error!);

        var before = CoreGuards.Json((await ToDtosAsync([e], ct))[0]);
        var (oldSeat, oldUser) = (e.PositionId, e.UserId);
        Apply(e, fields);
        await SeatOccupancy.SyncAsync(db, e, oldSeat, oldUser, ct);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<EmployeeDto>.Fail(CoreGuards.Stale); }

        var dto = (await ToDtosAsync([e], ct))[0];
        await audit.WriteAsync("Updated", "Employee", e.Id, e.FullName, before, CoreGuards.Json(dto), ct);
        return Result<EmployeeDto>.Ok(dto);
    }

    public async Task<Result<bool>> DeleteAsync(long id, CancellationToken ct = default)
    {
        var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return Result<bool>.Fail(NotFound);

        // The seat is released first: a deleted employee must not keep receiving requests.
        var (seat, login) = (e.PositionId, e.UserId);
        e.PositionId = null;
        await SeatOccupancy.SyncAsync(db, e, seat, login, ct);
        db.Employees.Remove(e);   // soft delete via the interceptor; the row stays for the record
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Deleted", "Employee", id, e.FullName, ct: ct);
        return Result<bool>.Ok(true);
    }

    public async Task<Result<EmployeeDto>> SetSiteAsync(long id, SetEmployeeSiteRequest r, CancellationToken ct = default)
    {
        if (!await (await ScopedAsync(ct)).AnyAsync(x => x.Id == id, ct)) return Result<EmployeeDto>.Fail(NotFound);
        var e = await db.Employees.FirstAsync(x => x.Id == id, ct);
        if (!CoreGuards.IsCurrent(e.RowVersion, r.RowVersion)) return Result<EmployeeDto>.Fail(CoreGuards.Stale);
        if (e.SiteId is not null) return Result<EmployeeDto>.Fail("مكان العمل مسجّل، ويتغيّر عبر حركة نقل معتمدة");
        var site = await db.Sites.Where(s => s.Id == r.SiteId && s.IsActive).Select(s => s.Name).FirstOrDefaultAsync(ct);
        if (site is null) return Result<EmployeeDto>.Fail("مكان العمل غير موجود أو غير نشط");

        e.SiteId = r.SiteId;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<EmployeeDto>.Fail(CoreGuards.Stale); }

        await audit.WriteAsync("Updated", "Employee", e.Id, e.FullName, newValues: CoreGuards.Json(new { e.SiteId, Site = site }), ct: ct);
        return Result<EmployeeDto>.Ok((await ToDtosAsync([e], ct))[0]);
    }

    /// <summary>The categories in use at the authority (meeting 28/12): no military staff.</summary>
    private static readonly EmployeeCategory[] Correctable = [EmployeeCategory.Civil, EmployeeCategory.Contract, EmployeeCategory.DailyWage];

    public async Task<Result<EmployeeDto>> SetCategoryAsync(long id, SetEmployeeCategoryRequest r, CancellationToken ct = default)
    {
        if (!await (await ScopedAsync(ct)).AnyAsync(x => x.Id == id, ct)) return Result<EmployeeDto>.Fail(NotFound);
        if (!Enum.TryParse<EmployeeCategory>(r.Category, ignoreCase: true, out var category) || !Correctable.Contains(category))
            return Result<EmployeeDto>.Fail("الفئة غير صالحة. المقبول: مثبّت، عقد، مياومة");
        var reason = CoreGuards.Clean(r.Reason);
        if (reason.Length is 0 or > 500) return Result<EmployeeDto>.Fail("سبب التصحيح مطلوب ولا يتجاوز 500 حرف");
        var e = await db.Employees.FirstAsync(x => x.Id == id, ct);
        if (!CoreGuards.IsCurrent(e.RowVersion, r.RowVersion)) return Result<EmployeeDto>.Fail(CoreGuards.Stale);
        if (e.Category == category) return Result<EmployeeDto>.Fail("الفئة هي نفسها");

        var before = e.Category;
        e.Category = category;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<EmployeeDto>.Fail(CoreGuards.Stale); }

        await audit.WriteAsync("CategoryCorrected", "Employee", e.Id, e.FullName,
            CoreGuards.Json(new { Category = before.ToString() }), CoreGuards.Json(new { Category = category.ToString(), Reason = reason }), ct);
        return Result<EmployeeDto>.Ok((await ToDtosAsync([e], ct))[0]);
    }

    public async Task<Result<FillEmployeeSitesResult>> FillSitesAsync(FillEmployeeSitesRequest r, CancellationToken ct = default)
    {
        var ids = (r.EmployeeIds ?? []).Distinct().ToList();
        if (ids.Count == 0) return Result<FillEmployeeSitesResult>.Fail("اختر موظفاً واحداً على الأقل");
        if (ids.Count > MaxPageSize) return Result<FillEmployeeSitesResult>.Fail($"{MaxPageSize} موظف كحد أقصى في المرة الواحدة");
        var site = await db.Sites.Where(s => s.Id == r.SiteId && s.IsActive).Select(s => s.Name).FirstOrDefaultAsync(ct);
        if (site is null) return Result<FillEmployeeSitesResult>.Fail("مكان العمل غير موجود أو غير نشط");

        var reachable = await (await ScopedAsync(ct)).Where(e => ids.Contains(e.Id) && e.SiteId == null).Select(e => e.Id).ToListAsync(ct);
        try
        {
            return await db.InTransactionAsync(async () =>
            {
                var rows = await db.Employees.Where(e => reachable.Contains(e.Id) && e.SiteId == null).ToListAsync(ct);
                foreach (var e in rows) e.SiteId = r.SiteId;
                await db.SaveChangesAsync(ct);
                foreach (var e in rows)
                    await audit.WriteAsync("Updated", "Employee", e.Id, e.FullName, newValues: CoreGuards.Json(new { e.SiteId, Site = site }), ct: ct);
                return Result<FillEmployeeSitesResult>.Ok(new FillEmployeeSitesResult(rows.Count, ids.Count - rows.Count));
            }, x => x.Succeeded, ct);
        }
        catch (DbUpdateConcurrencyException) { return Result<FillEmployeeSitesResult>.Fail(CoreGuards.Stale); }
    }

    public async Task<Result<EmployeeDto>> LinkAccountAsync(long id, LinkEmployeeAccountRequest r, CancellationToken ct = default)
    {
        // Scoped like a read: an editor outside the employee's units gets "not found", not a link.
        if (!await (await ScopedAsync(ct)).AnyAsync(x => x.Id == id, ct)) return Result<EmployeeDto>.Fail(NotFound);
        var e = await db.Employees.FirstAsync(x => x.Id == id, ct);
        if (!CoreGuards.IsCurrent(e.RowVersion, r.RowVersion)) return Result<EmployeeDto>.Fail(CoreGuards.Stale);
        if (e.UserId == r.UserId) return Result<EmployeeDto>.Ok((await ToDtosAsync([e], ct))[0]);
        if (r.UserId is { } userId && await AccountProblemAsync(userId, id, ct) is { } problem)
            return Result<EmployeeDto>.Fail(problem);

        var before = e.UserId;
        e.UserId = r.UserId;
        // The seat follows the login: the new account holds it, an unlinked one releases it.
        await SeatOccupancy.SyncAsync(db, e, null, before, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<EmployeeDto>.Fail(CoreGuards.Stale); }

        // Who can act as this employee changed: always on the record, with both accounts.
        await audit.WriteAsync(r.UserId is null ? "AccountUnlinked" : "AccountLinked", "Employee", e.Id, e.FullName,
            before?.ToString(), r.UserId?.ToString(), ct);
        return Result<EmployeeDto>.Ok((await ToDtosAsync([e], ct))[0]);
    }

    public async Task<IReadOnlyList<LinkedAccountDto>> LinkedAccountsAsync(CancellationToken ct = default)
    {
        // Soft-deleted rows count, as in AccountProblemAsync: they still hold the account.
        var links = await db.Employees.IgnoreQueryFilters().AsNoTracking().Where(e => e.UserId != null)
            .Select(e => new { e.Id, UserId = e.UserId!.Value, e.FullName }).ToListAsync(ct);
        var visible = (await (await ScopedAsync(ct)).Where(e => e.UserId != null).Select(e => e.Id).ToListAsync(ct)).ToHashSet();
        return links.Select(l => new LinkedAccountDto(l.UserId, l.Id, visible.Contains(l.Id) ? l.FullName : null)).ToList();
    }

    /// <summary>An account links to one employee at most, and only an active one can be linked.
    /// Soft-deleted employees count: their row still holds the link, and the index is unique.</summary>
    private async Task<string?> AccountProblemAsync(long userId, long? employeeId, CancellationToken ct)
    {
        var active = await db.Users.Where(u => u.Id == userId).Select(u => (bool?)u.IsActive).FirstOrDefaultAsync(ct);
        if (active is null) return "المستخدم غير موجود";
        if (active == false) return "حساب المستخدم معطّل";
        var other = await db.Employees.IgnoreQueryFilters().Where(x => x.UserId == userId && x.Id != employeeId)
            .Select(x => x.FullName).FirstOrDefaultAsync(ct);
        return other is null ? null : $"الحساب مرتبط بموظف آخر: {other}";
    }

    // ---- internals ----

    private sealed record Fields(
        string Number, string Name, string? NameEn, EmployeeCategory Category, long OrgUnitId,
        long? PositionId, string JobTitle, long? SiteId, DateOnly? HireDate, long? UserId);

    private static void Apply(Employee e, Fields f)
    {
        e.EmployeeNumber = f.Number;
        e.FullName = f.Name;
        e.FullNameEn = f.NameEn;
        e.Category = f.Category;
        e.OrgUnitId = f.OrgUnitId;
        e.PositionId = f.PositionId;
        e.JobTitle = f.JobTitle;
        e.SiteId = f.SiteId;
        e.HireDate = f.HireDate;
        e.UserId = f.UserId;
    }

    private async Task<(Fields? Fields, string? Error)> ValidateAsync(SaveEmployeeRequest r, long? existingId, CancellationToken ct)
    {
        var number = CoreGuards.Clean(r.EmployeeNumber);
        var name = CoreGuards.Clean(r.FullName);
        var title = CoreGuards.Clean(r.JobTitle);

        if (number.Length is 0 or > 32) return (null, "الرقم الوظيفي مطلوب ولا يتجاوز 32 حرفاً");
        if (name.Length is 0 or > 200) return (null, "اسم الموظف مطلوب ولا يتجاوز 200 حرف");
        if (title.Length is 0 or > 150) return (null, "المسمى الوظيفي مطلوب ولا يتجاوز 150 حرفاً");
        if (CoreGuards.Clean(r.FullNameEn).Length > 200) return (null, "الاسم بالإنجليزية أطول من 200 حرف");
        if (!Enum.TryParse<EmployeeCategory>(r.Category, ignoreCase: true, out var category) || !Enum.IsDefined(category))
            return (null, "فئة الموظف غير صالحة");
        // Mandatory (management's decision on QA 33): length of service, and the leave it earns, count from it.
        if (r.HireDate is null) return (null, "تاريخ التعيين مطلوب");
        if (r.HireDate is { } hired && hired > DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)))
            return (null, "تاريخ التعيين لا يكون في المستقبل");

        // Includes soft-deleted rows: the unique index does, and a number is never reused.
        if (await db.Employees.IgnoreQueryFilters().AnyAsync(e => e.EmployeeNumber == number && e.Id != existingId, ct))
            return (null, "الرقم الوظيفي مستخدم");
        if (!await db.OrgUnits.AnyAsync(u => u.Id == r.OrgUnitId, ct))
            return (null, "الوحدة التنظيمية غير موجودة");
        if (r.PositionId is { } positionId)
        {
            var seatUnit = await db.Positions.Where(p => p.Id == positionId).Select(p => (long?)p.OrgUnitId).FirstOrDefaultAsync(ct);
            if (seatUnit is null) return (null, "المقعد الوظيفي غير موجود");
            if (seatUnit != r.OrgUnitId) return (null, "المقعد الوظيفي ليس من الوحدة المختارة");
            var current = existingId is { } eid ? await db.Employees.Where(x => x.Id == eid).Select(x => x.UserId).FirstOrDefaultAsync(ct) : null;
            if (await SeatOccupancy.TakenAsync(db, positionId, existingId, r.UserId ?? current, ct) is { } taken) return (null, taken);
        }
        // Attendance, the roster and the location punch go by it. Those registered before it was required are filled in from their file.
        if (r.SiteId is null && (existingId is null || await db.Employees.AnyAsync(e => e.Id == existingId && e.SiteId != null, ct)))
            return (null, "مكان العمل مطلوب");
        if (r.SiteId is { } siteId && !await db.Sites.AnyAsync(s => s.Id == siteId, ct))
            return (null, "مكان العمل غير موجود");
        if (r.UserId is { } userId && await AccountProblemAsync(userId, existingId, ct) is { } accountProblem)
            return (null, accountProblem);

        return (new Fields(number, name, CoreGuards.CleanOrNull(r.FullNameEn), category, r.OrgUnitId,
            r.PositionId, title, r.SiteId, r.HireDate, r.UserId), null);
    }

    private Task<IQueryable<Employee>> ScopedAsync(CancellationToken ct) => ScopedQueryAsync(db, scope, ct);

    /// <summary>The employees the caller may see. Shared with the HR services so every employee-facing
    /// endpoint applies the same row scope. HR staff (whoever files leave for others) reach the units under their own
    /// as well, the rest their own units only (QA 73).</summary>
    internal static async Task<IQueryable<Employee>> ScopedQueryAsync(AppDbContext db, IAccessScope scope, CancellationToken ct)
    {
        var query = db.Employees.AsNoTracking();
        return await ReachedUnitsAsync(db, scope, ct) is { } units ? query.Where(e => units.Contains(e.OrgUnitId)) : query;
    }

    /// <summary>The units whose employees the caller reaches; null = all of them.</summary>
    internal static async Task<IReadOnlyList<long>?> ReachedUnitsAsync(AppDbContext db, IAccessScope scope, CancellationToken ct)
    {
        if (await scope.IsSystemAdminAsync(ct)) return null;

        var units = (await scope.OrgUnitIdsAsync(ct)).Concat(await scope.ManagedOrgUnitIdsAsync(ct)).Distinct().ToList();
        if (units.Count > 0 && await scope.HasPermissionAsync("HrLeave.Create", ct)) units = await UnitTree.WithUnitsBelowAsync(db, units, ct);
        return units;
    }

    private Task<IReadOnlyList<EmployeeDto>> ToDtosAsync(IReadOnlyList<Employee> rows, CancellationToken ct) => DtosAsync(db, rows, ct);

    /// <summary>Employee rows as DTOs with unit, site and linked-account names. Shared with the HR file view.</summary>
    internal static async Task<IReadOnlyList<EmployeeDto>> DtosAsync(AppDbContext db, IReadOnlyList<Employee> rows, CancellationToken ct)
    {
        var unitIds = rows.Select(e => e.OrgUnitId).Distinct().ToList();
        var today = Hr.HrCommon.TodayLocal();
        var away = await Hr.Secondments.LoadAsync(db, today, today, ct);
        var stays = rows.ToDictionary(e => e.Id, e => away.On(e.Id, today));
        var siteIds = rows.Select(e => e.SiteId).Concat(stays.Values.Select(s => s?.SiteId)).OfType<long>().Distinct().ToList();
        var userIds = rows.Where(e => e.UserId is not null).Select(e => e.UserId!.Value).Distinct().ToList();

        var units = await db.OrgUnits.AsNoTracking().Where(u => unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        return rows.Select(e => new EmployeeDto(
            e.Id, e.EmployeeNumber, e.FullName, e.FullNameEn, e.Category.ToString(), e.Status.ToString(),
            e.OrgUnitId, units.GetValueOrDefault(e.OrgUnitId), e.PositionId, e.JobTitle,
            e.SiteId, e.SiteId is { } sid ? sites.GetValueOrDefault(sid) : null,
            e.HireDate, e.UserId, Convert.ToBase64String(e.RowVersion),
            e.UserId is { } uid ? users.GetValueOrDefault(uid) : null,
            stays[e.Id] is { } stay ? sites.GetValueOrDefault(stay.SiteId) : null, stays[e.Id]?.To)).ToList();
    }
}
