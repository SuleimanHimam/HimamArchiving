using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Domain.Finance;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Finance;

/// <summary>جدول التعرفة المؤرخ: prices are data with a start date, never code (operations sequence §11.3).</summary>
public sealed class TariffService(AppDbContext db, IAuditWriter audit) : ITariffService
{
    private const string NotFound = "التعرفة غير موجودة";
    private const string Used = "صدرت وصولات على هذه التعرفة فلا تُعدَّل. أضف تعرفة جديدة بتاريخ سريانها";

    public async Task<IReadOnlyList<TariffDto>> ListAsync(CancellationToken ct = default)
    {
        var rows = await db.Tariffs.AsNoTracking().OrderBy(t => t.Kind).ThenByDescending(t => t.FromDate).ToListAsync(ct);
        var used = (await db.Receipts.AsNoTracking().Select(r => r.TariffId).Distinct().ToListAsync(ct)).ToHashSet();
        var today = HrCommon.TodayLocal();
        return rows.Select(t => ToDto(t, Fees.InForce(rows, t.Kind, today)?.Id == t.Id, used.Contains(t.Id))).ToList();
    }

    public async Task<Result<TariffDto>> SaveAsync(long? id, SaveTariffRequest r, CancellationToken ct = default)
    {
        if (!Enum.TryParse<FeeKind>(r.Kind, true, out var kind) || !Enum.IsDefined(kind)) return Fail("نوع الرسم غير صالح");
        if (!Cash.IsValid(r.Amount) || r.Amount == 0) return Fail("المبلغ يجب أن يكون أكبر من صفر وبمنزلتين عشريتين على الأكثر");
        var (decision, note) = (CoreGuards.CleanOrNull(r.DecisionNumber), CoreGuards.CleanOrNull(r.Note));
        if (decision?.Length > 64) return Fail("رقم القرار أطول من 64 حرفاً");
        if (note?.Length > 500) return Fail("الملاحظة أطول من 500 حرف");

        var t = id is null ? new Tariff() : await db.Tariffs.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return Fail(NotFound);
        if (id is not null)
        {
            if (!CoreGuards.IsCurrent(t.RowVersion, r.RowVersion)) return Fail(CoreGuards.Stale);
            if (await IsUsedAsync(t.Id, ct)) return Fail(Used);
        }
        var others = await db.Tariffs.AsNoTracking().Where(x => x.Kind == kind && x.Id != t.Id).Select(x => x.FromDate).ToListAsync(ct);
        if (others.Contains(r.FromDate)) return Fail("توجد تعرفة لهذا الرسم بنفس تاريخ السريان");
        // The first price of a fee may start in the past (the system starts with prices already in force); after it, a
        // price is never changed behind people's backs.
        if (others.Count > 0 && r.FromDate < HrCommon.TodayLocal()) return Fail("تاريخ السريان لا يكون في الماضي");

        var before = id is null ? null : Json(t);
        (t.Kind, t.Amount, t.FromDate, t.DecisionNumber, t.DecisionDate, t.Note) = (kind, r.Amount, r.FromDate, decision, r.DecisionDate, note);
        if (id is null) db.Tariffs.Add(t);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Fail(CoreGuards.Stale); }
        await audit.WriteAsync(id is null ? "Created" : "Updated", FinanceCommon.TariffEntity, t.Id, kind.ToString(), before, Json(t), ct);
        return Result<TariffDto>.Ok((await ListAsync(ct)).First(x => x.Id == t.Id));
    }

    public async Task<Result<bool>> DeleteAsync(long id, CancellationToken ct = default)
    {
        var t = await db.Tariffs.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return Result<bool>.Fail(NotFound);
        if (await IsUsedAsync(id, ct)) return Result<bool>.Fail(Used);
        db.Tariffs.Remove(t);   // the interceptor turns this into a soft delete
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Deleted", FinanceCommon.TariffEntity, id, t.Kind.ToString(), Json(t), ct: ct);
        return Result<bool>.Ok(true);
    }

    private Task<bool> IsUsedAsync(long id, CancellationToken ct) => db.Receipts.AnyAsync(r => r.TariffId == id, ct);

    private static string Json(Tariff t) => CoreGuards.Json(new { t.Amount, t.FromDate, t.DecisionNumber, t.DecisionDate });

    private static Result<TariffDto> Fail(string error) => Result<TariffDto>.Fail(error);

    private static TariffDto ToDto(Tariff t, bool inForce, bool used) => new(t.Id, t.Kind.ToString(), Fees.StreamOf(t.Kind).ToString(),
        t.Amount, t.FromDate, t.DecisionNumber, t.DecisionDate, t.Note, inForce, used, HrCommon.B64(t.RowVersion));
}
