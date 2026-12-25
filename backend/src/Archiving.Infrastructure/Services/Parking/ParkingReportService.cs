using System.Globalization;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Parking;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>تقارير المبيت. The files carry no document or mobile number: a printed list of them would outlive every permission.</summary>
public sealed class ParkingReportService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, ISensitiveDataProtector protector) : IParkingReportService
{
    private const int MaxPageSize = 200, MaxRows = 5000, MaxDays = 366;
    private const string TooMany = "السجلات أكثر من 5000. اختر فترة أقصر أو معبراً واحداً";
    private const string DayFormat = "yyyy-MM-dd";

    public async Task<Result<PagedResult<ParkingRequestDto>>> RequestsAsync(ParkingReportQuery q, CancellationToken ct = default)
    {
        var (rows, _, _, error) = await PeriodAsync(q, ct);
        return error is not null ? Result<PagedResult<ParkingRequestDto>>.Fail(error)
            : Result<PagedResult<ParkingRequestDto>>.Ok(await PageAsync(OfStatus(rows, q.Status).OrderByDescending(p => p.Id), q, ct));
    }

    public async Task<PagedResult<ParkingRequestDto>> PresentAsync(ParkingReportQuery q, CancellationToken ct = default) =>
        await PageAsync((await PresentRowsAsync(q, ct)).OrderBy(p => p.ReceivedAt).ThenBy(p => p.Id), q, ct);

    public async Task<Result<ParkingSummaryDto>> SummaryAsync(ParkingReportQuery q, CancellationToken ct = default)
    {
        var (query, from, to, error) = await PeriodAsync(q, ct);
        if (error is not null) return Result<ParkingSummaryDto>.Fail(error);
        var all = await query.Select(p => new { p.Status, p.ReceivedAt, p.LotId, p.ParkedByEmployeeId, p.VehicleTypeId }).ToListAsync(ct);
        var standing = all.Where(p => p.Status != ParkingStatus.Cancelled).ToList();   // a cancelled one was a mistake, not a car
        var lots = await ParkingCommon.LotNamesAsync(db, ct);
        var staff = await HrCommon.NamesAsync(db, standing.Select(p => p.ParkedByEmployeeId).Distinct(), ct);
        var types = await TypeNamesAsync(ct);
        var now = DateTime.UtcNow;
        // By identity, then named: two car parks or two employees may share a name.
        static List<ParkingTotalDto> By(IEnumerable<long> ids, Dictionary<long, string> names) =>
            ids.GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => new ParkingTotalDto(names.GetValueOrDefault(g.Key, "—"), g.Count())).ToList();
        string[] order = ["New", "Waiting", "Cancelled"];
        return Result<ParkingSummaryDto>.Ok(new ParkingSummaryDto(from, to, standing.Count,
            all.GroupBy(p => ParkingCommon.StatusOf(p.Status, p.ReceivedAt, now)).OrderBy(g => Array.IndexOf(order, g.Key)).Select(g => new ParkingTotalDto(g.Key, g.Count())).ToList(),
            By(standing.Select(p => p.LotId), lots), By(standing.Select(p => p.ParkedByEmployeeId), staff), By(standing.Select(p => p.VehicleTypeId), types),
            standing.GroupBy(p => DateOnly.FromDateTime(HrCommon.ToLocal(p.ReceivedAt))).OrderBy(g => g.Key)
                .Select(g => new ParkingTotalDto(g.Key.ToString(DayFormat, CultureInfo.InvariantCulture), g.Count())).ToList()));
    }

    public async Task<Result<PagedResult<ParkingMovementDto>>> MovementsAsync(ParkingReportQuery q, CancellationToken ct = default)
    {
        var (rows, _, _, error) = await MovementRowsAsync(q, ct);
        if (error is not null) return Result<PagedResult<ParkingMovementDto>>.Fail(error);
        var (page, size) = Paging(q);
        var total = await rows.CountAsync(ct);
        return Result<PagedResult<ParkingMovementDto>>.Ok(new PagedResult<ParkingMovementDto>
            { Items = await MovementsAsync(rows.OrderByDescending(e => e.Id).Skip((page - 1) * size).Take(size), ct), Page = page, PageSize = size, TotalCount = total });
    }

    public async Task<Result<ParkingFile>> FileAsync(string report, ParkingReportQuery q, CancellationToken ct = default)
    {
        var built = await SheetAsync(report, q, ct);
        if (!built.Succeeded) return Result<ParkingFile>.Fail(built.Error!);
        var (sheet, xlsx) = (built.Value!, string.Equals(q.Format, "xlsx", StringComparison.OrdinalIgnoreCase));
        var by = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var content = xlsx ? sheet.ToXlsx() : sheet.ToPdf(await OfficialHead.LoadAsync(db, ct), new PrintStamp(by, HrCommon.ToLocal(DateTime.UtcNow)));
        await audit.WriteAsync(xlsx ? "Exported" : "Printed", ParkingCommon.ReportEntity, 0, sheet.Title,
            newValues: string.Join("؛ ", sheet.Filters.Select(f => $"{f.Label}: {f.Value}")), ct: ct);
        return Result<ParkingFile>.Ok(new ParkingFile(content, xlsx ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf",
            $"parking-{report}-{HrCommon.TodayLocal():yyyy-MM-dd}.{(xlsx ? "xlsx" : "pdf")}"));
    }

    private async Task<Result<ReportSheet>> SheetAsync(string report, ParkingReportQuery q, CancellationToken ct)
    {
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        List<(string, string)> filters = [("المعبر", q.SiteId is { } s ? sites.GetValueOrDefault(s, "—") : "الكل")];
        Result<ReportSheet> Ok(string title, IReadOnlyList<(string, float)> columns, IEnumerable<IReadOnlyList<object?>> rows, string? summary = null) =>
            Result<ReportSheet>.Ok(new ReportSheet(title, filters, columns, rows.ToList(), summary));

        if (report == "present") return await CarsAsync("السيارات الموجودة الآن", (await PresentRowsAsync(q, ct)).OrderBy(p => p.ReceivedAt).ThenBy(p => p.Id));

        var (query, from, to, error) = await PeriodAsync(q, ct);
        if (error is not null) return Result<ReportSheet>.Fail(error);
        filters.AddRange([("من", OfficialPdf.Day(from)), ("إلى", OfficialPdf.Day(to))]);
        switch (report)
        {
            case "requests":
                if (q.Status is "New" or "Waiting" or "Cancelled") filters.Add(("الحالة", StatusName(q.Status)));
                return await CarsAsync("التقرير الشامل للمبيت", OfStatus(query, q.Status).OrderBy(p => p.Id));
            case "summary":
            {
                var sum = (await SummaryAsync(q, ct)).Value!;
                static IEnumerable<IReadOnlyList<object?>> Part(string title, IReadOnlyList<ParkingTotalDto> rows, Func<string, object?> name) =>
                    rows.Select(r => (IReadOnlyList<object?>)[title, name(r.Key), r.Count]);
                return Ok("ملخص المبيت", [("التصنيف", 2), ("البند", 3), ("عدد السيارات", 1.4f)],
                    [.. Part("الحالة", sum.ByStatus, StatusName), .. Part("الموقف", sum.ByLot, k => k), .. Part("موظف المصف", sum.ByParkedBy, k => k),
                     .. Part("نوع السيارة", sum.ByVehicleType, k => k), .. Part("اليوم", sum.ByDay, k => DateOnly.ParseExact(k, DayFormat, CultureInfo.InvariantCulture))],
                    $"عدد السيارات دون الطلبات الملغاة: {OfficialPdf.Number(sum.Count)}");
            }
            case "movements":
            {
                var rows = (await MovementRowsAsync(q, ct)).Rows;
                if (await rows.CountAsync(ct) > MaxRows) return Result<ReportSheet>.Fail(TooMany);
                return Ok("كشف حركات المبيت", [("الوقت", 1.6f), ("رقم الطلب", 1.8f), ("المعبر", 1.4f), ("السيارة", 1.2f), ("السائق", 2), ("الحركة", 1.3f), ("الموظف", 1.8f), ("السبب", 2.4f)],
                    (await MovementsAsync(rows.OrderBy(e => e.Id), ct)).Select(m => (IReadOnlyList<object?>)[Time(m.At), OfficialPdf.Ltr(m.RequestNumber), m.SiteName,
                        OfficialPdf.Ltr(m.PlateNumber), m.DriverName, KindName(m.Kind), m.ByName, m.Reason]));
            }
            default:
                return Result<ReportSheet>.Fail("التقرير غير موجود");
        }

        async Task<Result<ReportSheet>> CarsAsync(string title, IQueryable<ParkingRequest> cars)
        {
            var rows = await cars.Take(MaxRows + 1).ToListAsync(ct);
            if (rows.Count > MaxRows) return Result<ReportSheet>.Fail(TooMany);
            var (lots, types, now) = (await ParkingCommon.LotNamesAsync(db, ct), await TypeNamesAsync(ct), DateTime.UtcNow);
            var staff = await HrCommon.NamesAsync(db, rows.Select(p => p.ParkedByEmployeeId).Distinct(), ct);
            return Ok(title, [("رقم الطلب", 1.9f), ("وقت الاستلام", 1.7f), ("المعبر", 1.4f), ("الموقف", 1.5f), ("موظف المصف", 1.8f), ("السائق", 2), ("نوع السيارة", 1.2f),
                    ("السيارة", 1.2f), ("المفاتيح", 0.9f), ("الحالة", 1.1f)],
                rows.Select(p => (IReadOnlyList<object?>)[OfficialPdf.Ltr(p.Number), Time(p.ReceivedAt), sites.GetValueOrDefault(p.SiteId, "—"), lots.GetValueOrDefault(p.LotId, "—"),
                    staff.GetValueOrDefault(p.ParkedByEmployeeId, "—"), p.DriverName, types.GetValueOrDefault(p.VehicleTypeId, "—"), OfficialPdf.Ltr(p.PlateNumber),
                    OfficialPdf.Ltr(ParkingRules.KeyTag(p.Number)), StatusName(ParkingCommon.StatusOf(p, now))]),
                $"العدد: {OfficialPdf.Number(rows.Count)}");
        }
    }

    // ---- Rows ----

    private async Task<IQueryable<ParkingRequest>> VisibleAsync(ParkingReportQuery q, CancellationToken ct)
    {
        var (all, site) = await ParkingCommon.ReachAsync(db, scope, user, ct);
        var rows = db.ParkingRequests.AsNoTracking().Where(p => all || p.SiteId == site);
        return q.SiteId is { } asked ? rows.Where(p => p.SiteId == asked) : rows;
    }

    private async Task<IQueryable<ParkingRequest>> PresentRowsAsync(ParkingReportQuery q, CancellationToken ct) =>
        (await VisibleAsync(q, ct)).Where(p => p.Status == ParkingStatus.Parked);

    /// <summary>The requests received on the asked days: from the first of the month unless told otherwise.</summary>
    private async Task<(IQueryable<ParkingRequest> Rows, DateOnly From, DateOnly To, string? Error)> PeriodAsync(ParkingReportQuery q, CancellationToken ct)
    {
        var (from, to, error) = Period(q);
        var (start, until) = FinanceCommon.Bounds(from, to);
        return ((await VisibleAsync(q, ct)).Where(p => p.ReceivedAt >= start && p.ReceivedAt < until), from, to, error);
    }

    /// <summary>What was done on the asked days, also to cars that came before them.</summary>
    private async Task<(IQueryable<RequestEvent> Rows, DateOnly From, DateOnly To, string? Error)> MovementRowsAsync(ParkingReportQuery q, CancellationToken ct)
    {
        var (from, to, error) = Period(q);
        var (start, until) = FinanceCommon.Bounds(from, to);
        var requests = await VisibleAsync(q, ct);
        return (db.ParkingEvents.AsNoTracking().Where(e => e.CreatedAt >= start && e.CreatedAt < until && requests.Any(p => p.Id == e.RequestId)), from, to, error);
    }

    private static (DateOnly From, DateOnly To, string? Error) Period(ParkingReportQuery q)
    {
        var to = q.To ?? HrCommon.TodayLocal();
        var from = q.From ?? new DateOnly(to.Year, to.Month, 1);
        return (from, to, to < from ? "الفترة غير صالحة" : to.DayNumber - from.DayNumber >= MaxDays ? "الفترة سنة على الأكثر" : null);
    }

    private static IQueryable<ParkingRequest> OfStatus(IQueryable<ParkingRequest> rows, string? status)
    {
        var since = DateTime.UtcNow - ParkingRules.EditGrace;
        return status switch
        {
            "New" => rows.Where(p => p.Status == ParkingStatus.Parked && p.ReceivedAt > since),
            "Waiting" => rows.Where(p => p.Status == ParkingStatus.Parked && p.ReceivedAt <= since),
            "Cancelled" => rows.Where(p => p.Status == ParkingStatus.Cancelled),
            _ => rows,
        };
    }

    private async Task<IReadOnlyList<ParkingMovementDto>> MovementsAsync(IQueryable<RequestEvent> events, CancellationToken ct)
    {
        var rows = await events.Join(db.ParkingRequests.AsNoTracking(), e => e.RequestId, p => p.Id,
            (e, p) => new { e.Id, e.CreatedAt, e.CreatedBy, e.Kind, e.Reason, p.Number, p.SiteId, p.PlateNumber, p.DriverName }).ToListAsync(ct);
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        var users = await FinanceCommon.UserNamesAsync(db, rows.Select(r => r.CreatedBy), ct);
        return rows.Select(r => new ParkingMovementDto(r.Id, r.CreatedAt, r.Number, sites.GetValueOrDefault(r.SiteId, "—"), r.PlateNumber, r.DriverName, r.Kind.ToString(),
            r.CreatedBy is { } u ? users.GetValueOrDefault(u, "—") : "—", r.Reason)).ToList();
    }

    private async Task<PagedResult<ParkingRequestDto>> PageAsync(IOrderedQueryable<ParkingRequest> rows, ParkingReportQuery q, CancellationToken ct)
    {
        var (page, size) = Paging(q);
        var total = await rows.CountAsync(ct);
        var items = await rows.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<ParkingRequestDto> { Items = await ParkingCommon.ToDtosAsync(db, items, protector, _ => (false, false), ct), Page = page, PageSize = size, TotalCount = total };
    }

    private static (int Page, int Size) Paging(ParkingReportQuery q) => (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));

    private Task<Dictionary<long, string>> TypeNamesAsync(CancellationToken ct) =>
        db.VehicleTypes.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);

    private static string Time(DateTime utc) => OfficialPdf.Ltr(HrCommon.ToLocal(utc).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));

    private static string StatusName(string status) => status switch { "New" => "جديد", "Waiting" => "في الموقف", "Cancelled" => "ملغى", _ => status };

    private static string KindName(string kind) => Enum.Parse<RequestEventKind>(kind) switch
    {
        RequestEventKind.Received => "استلام",
        RequestEventKind.Edited => "تعديل",
        RequestEventKind.PhotoAdded => "إضافة صورة",
        RequestEventKind.PhotoRemoved => "حذف صورة",
        RequestEventKind.Cancelled => "إلغاء",
        _ => "طباعة الوصل",
    };
}
