using System.Globalization;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Taxi;
using Archiving.Domain.Finance;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Taxi;

/// <summary>تقارير العمومي: the tickets, the comprehensive report and what went differently at the gate. The bank deposits are
/// the cash desk's own screen.</summary>
public sealed class PermitReportService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit,
    ISensitiveDataProtector protector) : IPermitReportService
{
    private const int MaxPageSize = 200, MaxRows = 5000, MaxDays = 366;
    private const string TooMany = "الأذونات في هذه الفترة أكثر من 5000. اختر فترة أقصر";
    private const string DayFormat = "yyyy-MM-dd";

    public async Task<Result<PagedResult<PermitDto>>> TicketsAsync(PermitReportQuery q, CancellationToken ct = default)
    {
        var (rows, _, _, error) = await PeriodAsync(q, ct);
        if (error is not null) return Result<PagedResult<PermitDto>>.Fail(error);
        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(p => p.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return Result<PagedResult<PermitDto>>.Ok(new PagedResult<PermitDto>
            { Items = await TaxiCommon.ToDtosAsync(db, items, protector, null, ct), Page = page, PageSize = size, TotalCount = total });
    }

    public async Task<Result<PermitSummaryDto>> SummaryAsync(PermitReportQuery q, CancellationToken ct = default)
    {
        var (query, from, to, error) = await PeriodAsync(q, ct);
        if (error is not null) return Result<PermitSummaryDto>.Fail(error);
        var all = await query.Select(p => new { p.Status, p.Kind, p.Movement, p.IssuedAt, p.Amount }).ToListAsync(ct);
        var standing = all.Where(p => p.Status != PermitStatus.Cancelled).ToList();   // the money of a cancelled one went back
        static List<PermitTotalDto> By<K>(IEnumerable<(K Key, decimal Amount)> rows, Func<K, string> name) where K : notnull =>
            rows.GroupBy(r => r.Key).OrderBy(g => g.Key).Select(g => new PermitTotalDto(name(g.Key), g.Count(), g.Sum(r => r.Amount))).ToList();
        return Result<PermitSummaryDto>.Ok(new PermitSummaryDto(from, to, standing.Count, standing.Sum(p => p.Amount),
            By(all.Select(p => (p.Status, p.Status == PermitStatus.Cancelled ? 0m : p.Amount)), k => k.ToString()),
            By(standing.Select(p => (p.Kind, p.Amount)), k => k.ToString()),
            By(standing.Select(p => (p.Movement, p.Amount)), k => k.ToString()),
            By(standing.Select(p => (DateOnly.FromDateTime(HrCommon.ToLocal(p.IssuedAt)), p.Amount)), k => k.ToString(DayFormat, CultureInfo.InvariantCulture)),
            await OwnLeftOutAsync(q, from, to, ct)));
    }

    public async Task<Result<IReadOnlyList<GateIssueDto>>> GateIssuesAsync(PermitReportQuery q, CancellationToken ct = default)
    {
        var (query, _, _, error) = await PeriodAsync(q, ct);
        if (error is not null) return Result<IReadOnlyList<GateIssueDto>>.Fail(error);
        var today = TaxiCommon.StartOfTodayUtc();
        query = query.Where(p => p.Status == PermitStatus.Cancelled || (p.Status == PermitStatus.Issued && p.IssuedAt < today)
            || (p.GatePassengerCount != null && p.GatePassengerCount != p.PassengerCount));
        if (await query.CountAsync(ct) > MaxRows) return Result<IReadOnlyList<GateIssueDto>>.Fail(TooMany);
        var rows = await TaxiCommon.ToDtosAsync(db, await query.OrderByDescending(p => p.Id).ToListAsync(ct), protector, null, ct);
        return Result<IReadOnlyList<GateIssueDto>>.Ok(rows.Select(p => new GateIssueDto(p.Status switch
        {
            nameof(PermitStatus.Cancelled) => "Cancelled",
            nameof(PermitStatus.Issued) => "NotLeft",
            _ => "Passengers",
        }, p)).ToList());
    }

    public async Task<Result<TaxiFile>> FileAsync(string report, PermitReportQuery q, CancellationToken ct = default)
    {
        var built = await SheetAsync(report, q, ct);
        if (!built.Succeeded) return Result<TaxiFile>.Fail(built.Error!);
        var (sheet, xlsx) = (built.Value!, string.Equals(q.Format, "xlsx", StringComparison.OrdinalIgnoreCase));
        var by = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var content = xlsx ? sheet.ToXlsx() : sheet.ToPdf(await OfficialHead.LoadAsync(db, ct), new PrintStamp(by, HrCommon.ToLocal(DateTime.UtcNow)));
        await audit.WriteAsync(xlsx ? "Exported" : "Printed", TaxiCommon.ReportEntity, 0, sheet.Title,
            newValues: string.Join("؛ ", sheet.Filters.Select(f => $"{f.Label}: {f.Value}")), ct: ct);
        return Result<TaxiFile>.Ok(new TaxiFile(content, xlsx ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf",
            $"taxi-{report}-{HrCommon.TodayLocal():yyyy-MM-dd}.{(xlsx ? "xlsx" : "pdf")}"));
    }

    private async Task<Result<ReportSheet>> SheetAsync(string report, PermitReportQuery q, CancellationToken ct)
    {
        var (query, from, to, error) = await PeriodAsync(q, ct);
        if (error is not null) return Result<ReportSheet>.Fail(error);
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        List<(string, string)> filters = [("المعبر", q.SiteId is { } s ? sites.GetValueOrDefault(s, "—") : "الكل"), ("من", OfficialPdf.Day(from)), ("إلى", OfficialPdf.Day(to))];
        if (await OwnLeftOutAsync(q, from, to, ct)) filters.Add(("ملاحظة", "لا يشمل الأذونات التي أصدرها طالب التقرير"));
        Result<ReportSheet> Ok(string title, IReadOnlyList<(string, float)> columns, IEnumerable<IReadOnlyList<object?>> rows, string? summary = null) =>
            Result<ReportSheet>.Ok(new ReportSheet(title, filters, columns, rows.ToList(), summary));

        switch (report)
        {
            case "tickets":
            {
                if (await query.CountAsync(ct) > MaxRows) return Result<ReportSheet>.Fail(TooMany);
                var rows = await query.OrderBy(p => p.Id).ToListAsync(ct);
                var standing = rows.Where(p => p.Status != PermitStatus.Cancelled).ToList();
                return Ok("تذاكر مغادرة العمومي",
                    [("رقم الوصل", 2.5f), ("التاريخ", 1.7f), ("المعبر", 1.5f), ("السائق", 2), ("البيرمت", 1.1f), ("السيارة", 1.2f), ("نوع المركبة", 1.9f), ("الحركة", 1.3f),
                     ("الركاب", 1), ("عند البوابة", 1), ("الرسوم (₪)", 1.1f), ("الحالة", 1.5f)],
                    rows.Select(p => (IReadOnlyList<object?>)[OfficialPdf.Ltr(p.Number ?? ""), Time(p.IssuedAt), sites.GetValueOrDefault(p.SiteId, "—"), p.DriverName,
                        OfficialPdf.Ltr(p.DriverPermitNumber), OfficialPdf.Ltr(p.PlateNumber), TaxiCommon.Name(p.Kind), TaxiCommon.Name(p.Movement), p.PassengerCount,
                        p.GatePassengerCount, p.Amount, TaxiCommon.Name(p.Status)]),
                    Total(standing.Count, standing.Sum(p => p.Amount)));
            }
            case "summary":
            {
                var sum = (await SummaryAsync(q, ct)).Value!;
                static IEnumerable<IReadOnlyList<object?>> Part(string title, IReadOnlyList<PermitTotalDto> rows, Func<string, object?> name) =>
                    rows.Select(r => (IReadOnlyList<object?>)[title, name(r.Key), r.Count, r.Amount]);
                return Ok("التقرير الشامل للعمومي", [("التصنيف", 2), ("البند", 3), ("عدد الأذونات", 1.4f), ("الرسوم (₪)", 1.4f)],
                    [.. Part("الحالة", sum.ByStatus, k => TaxiCommon.Name(Enum.Parse<PermitStatus>(k))),
                     .. Part("نوع المركبة", sum.ByKind, k => TaxiCommon.Name(Enum.Parse<FeeKind>(k))),
                     .. Part("نوع الحركة", sum.ByMovement, k => TaxiCommon.Name(Enum.Parse<TaxiMovement>(k))),
                     .. Part("اليوم", sum.ByDay, k => DateOnly.ParseExact(k, DayFormat, CultureInfo.InvariantCulture))],
                    Total(sum.Count, sum.Amount));
            }
            case "gate":
            {
                var issues = await GateIssuesAsync(q, ct);
                if (!issues.Succeeded) return Result<ReportSheet>.Fail(issues.Error!);
                return Ok("فروقات البوابة", [("الملاحظة", 1.8f), ("رقم الوصل", 2.1f), ("التاريخ", 1.5f), ("السائق", 2.2f), ("السيارة", 1.3f), ("الركاب", 1), ("عند البوابة", 1.1f), ("سبب الإلغاء", 3)],
                    issues.Value!.Select(i => (IReadOnlyList<object?>)[i.Issue switch { "Cancelled" => "ملغى", "NotLeft" => "لم تغادر", _ => "عدد ركاب مختلف" },
                        OfficialPdf.Ltr(i.Permit.Number), Time(i.Permit.IssuedAt), i.Permit.DriverName, OfficialPdf.Ltr(i.Permit.PlateNumber), i.Permit.PassengerCount,
                        i.Permit.GatePassengerCount, i.Permit.CancelReason]));
            }
            default:
                return Result<ReportSheet>.Fail("التقرير غير موجود");
        }
    }

    private static string Time(DateTime utc) => OfficialPdf.Ltr(HrCommon.ToLocal(utc).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));

    private static string Total(int count, decimal amount) =>
        $"عدد الأذونات دون الملغاة: {OfficialPdf.Number(count)}   ·   المجموع: {OfficialPdf.Number(amount)} ₪";

    /// <summary>The permits issued on the asked days: from the first of the month unless told otherwise.</summary>
    private async Task<(IQueryable<DeparturePermit> Rows, DateOnly From, DateOnly To, string? Error)> PeriodAsync(PermitReportQuery q, CancellationToken ct)
    {
        var to = q.To ?? HrCommon.TodayLocal();
        var from = q.From ?? new DateOnly(to.Year, to.Month, 1);
        var rows = InPeriod(await TaxiCommon.VisibleAsync(db, scope, user, ct), q, from, to);
        return (rows, from, to, to < from ? "الفترة غير صالحة" : to.DayNumber - from.DayNumber >= MaxDays ? "الفترة سنة على الأكثر" : null);
    }

    private static IQueryable<DeparturePermit> InPeriod(IQueryable<DeparturePermit> rows, PermitReportQuery q, DateOnly from, DateOnly to)
    {
        var (start, until) = FinanceCommon.Bounds(from, to);
        rows = rows.Where(p => p.IssuedAt >= start && p.IssuedAt < until);
        return q.SiteId is { } site ? rows.Where(p => p.SiteId == site) : rows;
    }

    /// <summary>The reader's own permits are never in the figures, and the report says so when there are any.</summary>
    private async Task<bool> OwnLeftOutAsync(PermitReportQuery q, DateOnly from, DateOnly to, CancellationToken ct) =>
        await HrCommon.CurrentEmployeeAsync(db, user, ct) is { } me
            && await InPeriod(db.DeparturePermits.AsNoTracking().Where(p => p.IssuedByEmployeeId == me.Id), q, from, to).AnyAsync(ct);
}
