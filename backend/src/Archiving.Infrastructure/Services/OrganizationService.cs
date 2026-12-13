using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Organization;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

public sealed class OrganizationService(AppDbContext db, IAuditWriter audit, ICurrentUser currentUser) : IOrganizationService
{
    public async Task<IReadOnlyList<InstitutionDto>> ListInstitutionsAsync(CancellationToken ct = default) =>
        await db.Institutions.OrderBy(i => i.Name)
            .Select(i => new InstitutionDto(i.Id, i.Name, i.NameEn, i.Code, i.IsActive))
            .ToListAsync(ct);

    public async Task<Result<InstitutionDto>> CreateInstitutionAsync(CreateInstitutionRequest r, CancellationToken ct = default)
    {
        var e = new Institution { Name = r.Name, NameEn = r.NameEn, Code = r.Code };
        db.Institutions.Add(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Created", "Institution", e.Id, e.Name, ct: ct);
        return Result<InstitutionDto>.Ok(new InstitutionDto(e.Id, e.Name, e.NameEn, e.Code, e.IsActive));
    }

    public async Task<IReadOnlyList<OrgUnitDto>> ListOrgUnitsAsync(long? institutionId, CancellationToken ct = default)
    {
        var q = db.OrgUnits.AsQueryable();
        if (institutionId is { } id) q = q.Where(u => u.InstitutionId == id);
        return await q.OrderBy(u => u.SortOrder).ThenBy(u => u.Name)
            .Select(u => new OrgUnitDto(u.Id, u.InstitutionId, u.ParentId, u.Name, u.NameEn, u.Code,
                u.Type.ToString(), u.SortOrder, u.IsActive, u.ManagerPositionId, u.SiteId))
            .ToListAsync(ct);
    }

    public async Task<Result<OrgUnitDto>> CreateOrgUnitAsync(CreateOrgUnitRequest r, CancellationToken ct = default)
    {
        if (!await db.Institutions.AnyAsync(i => i.Id == r.InstitutionId, ct))
            return Result<OrgUnitDto>.Fail("المؤسسة غير موجودة");
        if (r.ParentId is { } pid && !await db.OrgUnits.AnyAsync(u => u.Id == pid, ct))
            return Result<OrgUnitDto>.Fail("الوحدة الأم غير موجودة");
        if (await ValidateUnitLinksAsync(null, r.ManagerPositionId, r.SiteId, ct) is { } linkError)
            return Result<OrgUnitDto>.Fail(linkError);

        var e = new OrgUnit
        {
            InstitutionId = r.InstitutionId, ParentId = r.ParentId, Name = r.Name,
            NameEn = r.NameEn, Code = r.Code, Type = r.Type, SortOrder = r.SortOrder,
            ManagerPositionId = r.ManagerPositionId, SiteId = r.SiteId,
        };
        db.OrgUnits.Add(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Created", "OrgUnit", e.Id, e.Name, ct: ct);
        return Result<OrgUnitDto>.Ok(new OrgUnitDto(e.Id, e.InstitutionId, e.ParentId, e.Name, e.NameEn, e.Code,
            e.Type.ToString(), e.SortOrder, e.IsActive, e.ManagerPositionId, e.SiteId));
    }

    public async Task<Result<OrgUnitDto>> UpdateOrgUnitAsync(long id, UpdateOrgUnitRequest r, CancellationToken ct = default)
    {
        var e = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (e is null) return Result<OrgUnitDto>.Fail("الوحدة التنظيمية غير موجودة");
        if (r.ParentId is { } pid)
        {
            if (pid == id) return Result<OrgUnitDto>.Fail("لا يمكن أن تكون الوحدة أباً لنفسها");
            if (!await db.OrgUnits.AnyAsync(u => u.Id == pid, ct))
                return Result<OrgUnitDto>.Fail("الوحدة الأم غير موجودة");
            if (await IsDescendantAsync(pid, id, ct))
                return Result<OrgUnitDto>.Fail("لا يمكن نقل الوحدة تحت إحدى وحداتها الفرعية");
        }
        if (await ValidateUnitLinksAsync(id, r.ManagerPositionId, r.SiteId, ct) is { } linkError)
            return Result<OrgUnitDto>.Fail(linkError);
        if (e.IsActive && !r.IsActive && await StaffedAsync(id, ct) is { } staffed)
            return Result<OrgUnitDto>.Fail(staffed);

        e.ManagerPositionId = r.ManagerPositionId;
        e.SiteId = r.SiteId;
        e.ParentId = r.ParentId;
        e.Name = r.Name;
        e.NameEn = r.NameEn;
        e.Code = r.Code;
        e.Type = r.Type;
        e.SortOrder = r.SortOrder;
        e.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Updated", "OrgUnit", e.Id, e.Name, ct: ct);
        return Result<OrgUnitDto>.Ok(new OrgUnitDto(e.Id, e.InstitutionId, e.ParentId, e.Name, e.NameEn, e.Code,
            e.Type.ToString(), e.SortOrder, e.IsActive, e.ManagerPositionId, e.SiteId));
    }

    /// <summary>A seat with someone on it cannot be disabled, so neither can the unit it is in, nor one above it (QA 9/12, note 5).</summary>
    private async Task<string?> StaffedAsync(long unitId, CancellationToken ct)
    {
        var units = await UnitTree.WithUnitsBelowAsync(db, [unitId], ct);
        var seats = await db.Positions.CountAsync(p => units.Contains(p.OrgUnitId) && (p.CurrentOccupantUserId != null || p.ActingUserId != null), ct);
        var employees = await db.Employees.CountAsync(x => units.Contains(x.OrgUnitId) && x.Status != EmployeeStatus.Terminated, ct);
        return seats == 0 && employees == 0 ? null
            : $"لا تُعطّل وحدة فيها، أو في الوحدات التابعة لها، موظفون أو مقاعد مشغولة (موظفون: {employees}، مقاعد مشغولة: {seats}). انقلهم أولاً بحركة نقل";
    }

    /// <summary>The manager seat must belong to this unit; the site must exist and be active.</summary>
    private async Task<string?> ValidateUnitLinksAsync(long? unitId, long? managerPositionId, long? siteId, CancellationToken ct)
    {
        if (managerPositionId is { } pos)
        {
            var seatUnit = await db.Positions.Where(p => p.Id == pos).Select(p => (long?)p.OrgUnitId).FirstOrDefaultAsync(ct);
            if (seatUnit is null) return "المقعد الوظيفي للمدير غير موجود";
            if (unitId is null || seatUnit != unitId) return "مقعد المدير يجب أن يكون من مقاعد الوحدة نفسها";
        }
        if (siteId is { } site && !await db.Sites.AnyAsync(s => s.Id == site && s.IsActive, ct))
            return "المعبر أو الموقع غير موجود أو غير مفعّل";
        return null;
    }

    /// <summary>True when <paramref name="candidate"/> sits somewhere below <paramref name="ancestor"/>.</summary>
    private async Task<bool> IsDescendantAsync(long candidate, long ancestor, CancellationToken ct)
    {
        var parents = await db.OrgUnits.Select(u => new { u.Id, u.ParentId }).ToDictionaryAsync(u => u.Id, u => u.ParentId, ct);
        var seen = new HashSet<long>();
        for (long? cur = candidate; cur is { } c && seen.Add(c); cur = parents.GetValueOrDefault(c))
            if (c == ancestor) return true;
        return false;
    }

    public async Task<Result<bool>> DeleteOrgUnitAsync(long id, CancellationToken ct = default)
    {
        var e = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (e is null) return Result<bool>.Fail("الوحدة التنظيمية غير موجودة");
        if (await db.OrgUnits.AnyAsync(u => u.ParentId == id, ct))
            return Result<bool>.Fail("لا يمكن حذف وحدة تحتوي على وحدات فرعية");
        if (await db.Positions.AnyAsync(p => p.OrgUnitId == id, ct))
            return Result<bool>.Fail("لا يمكن حذف وحدة تحتوي على مناصب/موظفين");
        if (await db.DocumentTypes.AnyAsync(t => t.OrgUnitId == id, ct))
            return Result<bool>.Fail("لا يمكن حذف دائرة تحتوي على أنواع وثائق");

        db.OrgUnits.Remove(e);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<bool>.Fail("لا يمكن حذف الوحدة لارتباطها بسجلات أخرى");
        }
        await audit.WriteAsync("Deleted", "OrgUnit", id, e.Name, ct: ct);
        return Result<bool>.Ok(true);
    }

    public async Task<IReadOnlyList<PositionDto>> ListPositionsAsync(long? orgUnitId, CancellationToken ct = default)
    {
        var q = db.Positions.Include(p => p.OrgUnit).Include(p => p.CurrentOccupant).AsQueryable();
        if (orgUnitId is { } id) q = q.Where(p => p.OrgUnitId == id);
        var seats = await q.OrderByDescending(p => p.Rank).ThenBy(p => p.Title)
            .Select(p => new PositionDto(p.Id, p.Title, p.Code, p.OrgUnitId, p.OrgUnit.Name, p.Rank,
                p.CurrentOccupantUserId, p.CurrentOccupant != null ? p.CurrentOccupant.FullName : null, p.IsActive,
                p.ActingUserId, p.ActingUser != null ? p.ActingUser.FullName : null, p.ActingUntil))
            .ToListAsync(ct);
        var people = await SeatOccupancy.EmployeeNamesAsync(db, seats.SelectMany(s => new[] { s.CurrentOccupantUserId, s.ActingUserId }), ct);
        string? Name(long? user, string? account) => user is { } u ? people.GetValueOrDefault(u, account!) : null;
        return seats.Select(s => s with
        {
            CurrentOccupantName = Name(s.CurrentOccupantUserId, s.CurrentOccupantName), ActingName = Name(s.ActingUserId, s.ActingName),
        }).ToList();
    }

    public async Task<Result<PositionDto>> CreatePositionAsync(CreatePositionRequest r, CancellationToken ct = default)
    {
        var unit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == r.OrgUnitId, ct);
        if (unit is null) return Result<PositionDto>.Fail("الوحدة التنظيمية غير موجودة");

        var e = new Position { Title = r.Title, Code = r.Code, OrgUnitId = r.OrgUnitId, Rank = r.Rank };
        db.Positions.Add(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Created", "Position", e.Id, e.Title, ct: ct);
        return Result<PositionDto>.Ok(new PositionDto(e.Id, e.Title, e.Code, e.OrgUnitId, unit.Name, e.Rank, null, null, e.IsActive));
    }

    public async Task<Result<PositionDto>> UpdatePositionAsync(long id, UpdatePositionRequest r, CancellationToken ct = default)
    {
        var e = await db.Positions.Include(p => p.CurrentOccupant).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (e is null) return Result<PositionDto>.Fail("المنصب غير موجود");
        var unit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == r.OrgUnitId, ct);
        if (unit is null) return Result<PositionDto>.Fail("الوحدة التنظيمية غير موجودة");
        // Switched off, it would keep its holder and the requests that reach them (QA, 8 December).
        if (e.IsActive && !r.IsActive && (e.CurrentOccupantUserId is not null
                || await db.Employees.AnyAsync(x => x.PositionId == id && x.Status != Archiving.Domain.Core.EmployeeStatus.Terminated, ct)))
            return Result<PositionDto>.Fail("المقعد مشغول. فرّغه أولاً بحركة نقل أو انتهاء خدمة لشاغله");

        e.Title = r.Title;
        e.Code = r.Code;
        e.OrgUnitId = r.OrgUnitId;
        e.Rank = r.Rank;
        e.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Updated", "Position", e.Id, e.Title, ct: ct);
        return Result<PositionDto>.Ok(new PositionDto(e.Id, e.Title, e.Code, e.OrgUnitId, unit.Name, e.Rank,
            e.CurrentOccupantUserId, e.CurrentOccupant != null ? e.CurrentOccupant.FullName : null, e.IsActive));
    }

    public async Task<Result<bool>> DeletePositionAsync(long id, CancellationToken ct = default)
    {
        var e = await db.Positions.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (e is null) return Result<bool>.Fail("المنصب غير موجود");

        // Remove the seat's assignment history first (owned by the position), then the seat.
        var history = await db.PositionAssignments.Where(a => a.PositionId == id).ToListAsync(ct);
        db.PositionAssignments.RemoveRange(history);
        db.Positions.Remove(e);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<bool>.Fail("لا يمكن حذف المنصب لارتباطه بمعاملات (بريد/تفويض)");
        }
        await audit.WriteAsync("Deleted", "Position", id, e.Title, ct: ct);
        return Result<bool>.Ok(true);
    }

    public async Task<Result<PositionDto>> AssignOccupantAsync(long positionId, AssignOccupantRequest r, CancellationToken ct = default)
    {
        var pos = await db.Positions.Include(p => p.OrgUnit).FirstOrDefaultAsync(p => p.Id == positionId, ct);
        if (pos is null) return Result<PositionDto>.Fail("المنصب غير موجود");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == r.UserId, ct);
        if (user is null) return Result<PositionDto>.Fail("المستخدم غير موجود");
        // An employee's seat follows the employee (hire, transfer, file): set here it would drift from HR.
        // Direct assignment stays for accounts that are not employees (seeded and service accounts).
        if (await db.Employees.AnyAsync(e => e.UserId == r.UserId, ct))
            return Result<PositionDto>.Fail("هذا الحساب لموظف: يُعيَّن مقعده من ملف الموظف أو بحركة إدارية");
        // One holder per seat: an employee's seat is emptied by an action, never handed over here (QA 9/12, note 6).
        var holder = pos.CurrentOccupantUserId;
        if (await db.Employees.AnyAsync(e => e.Status != EmployeeStatus.Terminated
                && (e.PositionId == positionId || (holder != null && e.UserId == holder)), ct))
            return Result<PositionDto>.Fail($"المقعد «{pos.Title}» مشغول بموظف. فرّغه أولاً بحركة نقل أو انتهاء خدمة لشاغله");

        // Close the previous current assignment, open a new one (position-based hand-over).
        var open = await db.PositionAssignments.Where(a => a.PositionId == positionId && a.IsCurrent).ToListAsync(ct);
        foreach (var a in open) { a.IsCurrent = false; a.EndDate = DateTime.UtcNow; }

        var previousOccupant = pos.CurrentOccupantUserId;
        db.PositionAssignments.Add(new PositionAssignment { PositionId = positionId, UserId = r.UserId, IsCurrent = true });
        pos.CurrentOccupantUserId = r.UserId;
        ActingAppointments.End(db, pos);
        pos.AddDomainEvent(new Archiving.Domain.Events.PositionOccupantChangedEvent(pos.Id, previousOccupant, r.UserId)
        {
            TriggeredByUserId = currentUser.UserId?.ToString(),
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("OccupantAssigned", "Position", pos.Id, pos.Title, newValues: user.FullName, ct: ct);

        return Result<PositionDto>.Ok(new PositionDto(pos.Id, pos.Title, pos.Code, pos.OrgUnitId, pos.OrgUnit.Name,
            pos.Rank, user.Id, user.FullName, pos.IsActive));
    }

    public async Task<IReadOnlyList<UserLookupDto>> ListUsersAsync(CancellationToken ct = default) =>
        await db.Users.Where(u => u.IsActive).OrderBy(u => u.FullName)
            .Select(u => new UserLookupDto(u.Id, u.FullName, u.Email))
            .ToListAsync(ct);
}
