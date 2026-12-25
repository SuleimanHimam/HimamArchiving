using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Core;
using Archiving.Domain.Parking;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>المواقف. A car park is made in the sites screen, as a place of its crossing; here it gets its capacity.</summary>
public sealed class ParkingLotService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit) : IParkingLotService
{
    public async Task<IReadOnlyList<LotSettingDto>> LotsAsync(CancellationToken ct = default)
    {
        var places = db.SiteLocations.AsNoTracking().Where(l => l.Kind == SiteLocationKind.Parking && l.IsActive);
        if (!await scope.IsSystemAdminAsync(ct) && !await scope.HasPermissionAsync("ParkingLots.Edit", ct) && !await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct))
        {
            var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
            var site = me is null ? null : await FinanceCommon.SiteTodayAsync(db, me, ct);
            places = places.Where(l => l.SiteId == site);
        }
        var rows = await places.OrderBy(l => l.Site.Name).ThenBy(l => l.Name).Select(l => new { l.Id, l.Name, l.SiteId, SiteName = l.Site.Name }).ToListAsync(ct);
        var lots = await db.ParkingLots.AsNoTracking().ToDictionaryAsync(l => l.SiteLocationId, ct);
        var present = await ParkingCommon.PresentByLotAsync(db, ct);
        return rows.Select(l =>
        {
            var lot = lots.GetValueOrDefault(l.Id);
            return new LotSettingDto(l.Id, l.Name, l.SiteId, l.SiteName, lot?.Capacity, lot is null ? 0 : present.GetValueOrDefault(lot.Id), lot?.IsVip ?? false);
        }).ToList();
    }

    public Task<Result<bool>> SaveLotAsync(long locationId, SaveLotRequest r, CancellationToken ct = default) => db.InTransactionAsync(async () =>
    {
        if (r.Capacity is < 1 or > ParkingRules.MaxCapacity) return Result<bool>.Fail("سعة الموقف رقم أكبر من صفر");
        var place = await db.SiteLocations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == locationId && l.Kind == SiteLocationKind.Parking, ct);
        if (place is null) return Result<bool>.Fail("الموقف غير موجود");
        await db.LockAsync($"parking.lot:{locationId}", ct);
        var lot = await db.ParkingLots.FirstOrDefaultAsync(l => l.SiteLocationId == locationId, ct);
        var before = lot is null ? null : CoreGuards.Json(new { lot.Capacity, lot.IsVip });
        if (lot is null) db.ParkingLots.Add(lot = new ParkingLot { SiteLocationId = locationId });
        (lot.Capacity, lot.IsVip) = (r.Capacity, r.IsVip);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(before is null ? "Created" : "Updated", ParkingCommon.LotEntity, lot.Id, place.Name, before, CoreGuards.Json(new { lot.Capacity, lot.IsVip }), ct);
        return Result<bool>.Ok(true);
    }, x => x.Succeeded, ct);

    public async Task<IReadOnlyList<VehicleTypeDto>> VehicleTypesAsync(CancellationToken ct = default) =>
        await db.VehicleTypes.AsNoTracking().OrderBy(t => t.Name).Select(t => new VehicleTypeDto(t.Id, t.Name, t.IsActive)).ToListAsync(ct);

    public Task<Result<VehicleTypeDto>> SaveVehicleTypeAsync(long? id, SaveVehicleTypeRequest r, CancellationToken ct = default) => db.InTransactionAsync(async () =>
    {
        var name = CoreGuards.Clean(r.Name);
        if (name.Length is 0 or > 100) return Result<VehicleTypeDto>.Fail("اسم النوع مطلوب، بطول 100 حرف على الأكثر");
        await db.LockAsync("parking.vehicle-types", ct);
        if (await db.VehicleTypes.AnyAsync(t => t.Name == name && t.Id != id, ct)) return Result<VehicleTypeDto>.Fail("هذا النوع موجود في القائمة");
        var type = id is null ? new VehicleType() : await db.VehicleTypes.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (type is null) return Result<VehicleTypeDto>.Fail("النوع غير موجود");
        var before = id is null ? null : CoreGuards.Json(new { type.Name, type.IsActive });
        (type.Name, type.IsActive) = (name, r.IsActive);
        if (id is null) db.VehicleTypes.Add(type);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(id is null ? "Created" : "Updated", ParkingCommon.VehicleTypeEntity, type.Id, type.Name, before, CoreGuards.Json(new { type.Name, type.IsActive }), ct);
        return Result<VehicleTypeDto>.Ok(new VehicleTypeDto(type.Id, type.Name, type.IsActive));
    }, x => x.Succeeded, ct);
}
