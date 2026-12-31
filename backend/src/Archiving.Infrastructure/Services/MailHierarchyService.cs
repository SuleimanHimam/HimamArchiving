using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.InternalMail;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// The structure as internal correspondence reads it: who heads which unit, and so who manages whom. A unit's manager is
/// whoever holds or acts in its manager seat, or the employee filed on that seat.
/// </summary>
internal sealed class MailStructure
{
    private sealed record Unit(long Id, long? ParentId, OrgUnitType Type);

    private readonly Dictionary<long, Unit> _units;
    private readonly Dictionary<long, HashSet<long>> _managers;   // unit → users who head it
    private readonly Dictionary<long, long?> _unitOf;             // user → their unit
    private readonly ILookup<long, long> _heads;                  // user → units they head

    private MailStructure(Dictionary<long, Unit> units, Dictionary<long, HashSet<long>> managers, Dictionary<long, long?> unitOf)
    {
        (_units, _managers, _unitOf) = (units, managers, unitOf);
        _heads = managers.SelectMany(m => m.Value.Select(u => (User: u, Unit: m.Key))).ToLookup(x => x.User, x => x.Unit);
    }

    public IEnumerable<long> Users => _unitOf.Keys;

    public static async Task<MailStructure> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var units = await db.OrgUnits.AsNoTracking().Where(u => u.IsActive)
            .Select(u => new { u.Id, u.ParentId, u.Type, u.ManagerPositionId }).ToListAsync(ct);
        var seats = units.Where(u => u.ManagerPositionId != null).Select(u => u.ManagerPositionId!.Value).Distinct().ToList();
        var holders = await db.Positions.AsNoTracking().Where(p => seats.Contains(p.Id))
            .Select(p => new { p.Id, p.CurrentOccupantUserId, p.ActingUserId }).ToListAsync(ct);
        var filed = await db.Employees.AsNoTracking()
            .Where(e => e.PositionId != null && seats.Contains(e.PositionId.Value) && e.UserId != null && e.Status == EmployeeStatus.Active)
            .Select(e => new { Seat = e.PositionId!.Value, User = e.UserId!.Value }).ToListAsync(ct);
        var users = await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.Id, u.OrgUnitId }).ToListAsync(ct);

        var bySeat = seats.ToDictionary(s => s, s =>
        {
            var set = filed.Where(f => f.Seat == s).Select(f => f.User).ToHashSet();
            if (holders.FirstOrDefault(h => h.Id == s) is { } h)
                foreach (var u in new[] { h.CurrentOccupantUserId, h.ActingUserId }.OfType<long>()) set.Add(u);
            return set;
        });
        return new MailStructure(
            units.ToDictionary(u => u.Id, u => new Unit(u.Id, u.ParentId, u.Type)),
            units.Where(u => u.ManagerPositionId is { } s && bySeat[s].Count > 0).ToDictionary(u => u.Id, u => bySeat[u.ManagerPositionId!.Value]),
            users.ToDictionary(u => u.Id, u => u.OrgUnitId));
    }

    public long? UnitOf(long user) => _unitOf.GetValueOrDefault(user);
    public IEnumerable<long> Heads(long user) => _heads[user];

    /// <summary>Who the user answers to: the head of their unit, or, for the head, of the unit above; up the tree until
    /// somebody other than the user holds the seat.</summary>
    public IReadOnlySet<long> DirectManagers(long user)
    {
        var headed = Heads(user).ToList();
        long? start = headed.Count > 0 ? _units.GetValueOrDefault(headed[0])?.ParentId : UnitOf(user);
        var seen = new HashSet<long>();
        for (var cur = start; cur is { } id && seen.Add(id) && _units.TryGetValue(id, out var unit); cur = unit.ParentId)
            if (_managers.TryGetValue(id, out var m) && m.Any(x => x != user)) return m.Where(x => x != user).ToHashSet();
        return new HashSet<long>();
    }

    /// <summary>Within the structure: the same unit, one's direct manager, anyone under a unit one heads, or two heads of the
    /// same level.</summary>
    public bool MayWrite(long sender, long recipient)
    {
        if (sender == recipient) return true;
        if (UnitOf(sender) is { } mine && mine == UnitOf(recipient)) return true;
        if (DirectManagers(sender).Contains(recipient) || DirectManagers(recipient).Contains(sender)) return true;
        // Down the tree a head reaches anyone under them; only upward is held to one step.
        if (UnitOf(recipient) is { } theirs && Heads(sender).Any(h => IsUnder(theirs, h))) return true;
        var myLevels = Heads(sender).Select(u => _units[u].Type).ToHashSet();
        return myLevels.Count > 0 && Heads(recipient).Any(u => myLevels.Contains(_units[u].Type));
    }

    private bool IsUnder(long unit, long top)
    {
        var seen = new HashSet<long>();
        for (long? cur = unit; cur is { } id && seen.Add(id) && _units.TryGetValue(id, out var u); cur = u.ParentId)
            if (id == top) return true;
        return false;
    }

    /// <summary>A whole unit: one's own, one headed, or a unit directly under one headed.</summary>
    public bool MayAddress(long sender, long unitId) =>
        UnitOf(sender) == unitId || Heads(sender).Any(h => h == unitId || _units.GetValueOrDefault(unitId)?.ParentId == h);
}

public sealed class MailHierarchyService(AppDbContext db, ICurrentUser user, IAccessScope scope, IAuditWriter audit, IApprovalService approvals)
    : IMailHierarchyService
{
    public const string RequestType = "archive.mail-exception";
    private const int MaxDays = 365;
    private long Uid => user.UserId ?? 0;

    // ---- the rule, for InternalMailService ----

    internal static async Task<bool> EnforcedAsync(AppDbContext db, CancellationToken ct) =>
        await db.MailSettings.AsNoTracking().Where(s => s.Key == MailSettingKeys.EnforceHierarchy).Select(s => s.Value).FirstOrDefaultAsync(ct) != "false";

    internal static async Task<HashSet<long>> ExceptionTargetsAsync(AppDbContext db, long sender, CancellationToken ct)
    {
        var today = HrCommon.TodayLocal();
        return (await db.MailExceptions.AsNoTracking()
            .Where(x => x.RequesterUserId == sender && x.Status == MailExceptionStatus.Approved && x.ValidUntil >= today)
            .Select(x => x.TargetUserId).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>Why <paramref name="recipients"/> are out of the sender's reach, or null. Groups are not checked here: only
    /// their members address them.</summary>
    internal static async Task<string?> BlockedAsync(AppDbContext db, IAccessScope scope, long sender,
        IReadOnlyCollection<RecipientInputView> recipients, CancellationToken ct)
    {
        if (recipients.Count == 0 || !await EnforcedAsync(db, ct) || await scope.IsSystemAdminAsync(ct)) return null;
        var structure = await MailStructure.LoadAsync(db, ct);
        var excepted = await ExceptionTargetsAsync(db, sender, ct);
        foreach (var r in recipients)
        {
            var ok = r.IsUnit ? structure.MayAddress(sender, r.Id) : structure.MayWrite(sender, r.Id) || excepted.Contains(r.Id);
            if (!ok)
                return r.IsUnit
                    ? $"لا تُراسَل «{r.Name}» كلها مباشرة حسب الهيكلية. راسل مديرها أو مديرك المباشر"
                    : $"لا تُراسَل «{r.Name}» مباشرة حسب الهيكلية. راسل مديرك المباشر، أو اطلب استثناءً من شاشة المراسلة";
        }
        return null;
    }

    /// <summary>A recipient as the rule sees it.</summary>
    internal sealed record RecipientInputView(bool IsUnit, long Id, string Name);

    // ---- the caller ----

    public async Task<MailReachDto> ReachAsync(CancellationToken ct = default)
    {
        if (!await EnforcedAsync(db, ct) || await scope.IsSystemAdminAsync(ct)) return new MailReachDto(false, [], []);
        var s = await MailStructure.LoadAsync(db, ct);
        var excepted = await ExceptionTargetsAsync(db, Uid, ct);
        var people = s.Users.Where(u => u != Uid && (s.MayWrite(Uid, u) || excepted.Contains(u))).ToList();
        var units = await db.OrgUnits.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct);
        return new MailReachDto(true, people, units.Where(u => s.MayAddress(Uid, u)).ToList());
    }

    public async Task<IReadOnlyList<MailExceptionDto>> MineAsync(CancellationToken ct = default) =>
        await DtosAsync(await db.MailExceptions.AsNoTracking().Where(x => x.RequesterUserId == Uid).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct), ct);

    public Task<Result<MailExceptionDto>> RequestAsync(RequestMailExceptionRequest r, CancellationToken ct = default) =>
        // Saved and sent together: one saved but not sent would wait for nobody.
        db.InTransactionAsync(async () =>
        {
            static Result<MailExceptionDto> Fail(string e) => Result<MailExceptionDto>.Fail(e);
            var reason = CoreGuards.Clean(r.Reason);
            if (reason.Length is 0 or > 1000) return Fail("السبب مطلوب ولا يتجاوز 1000 حرف");
            var today = HrCommon.TodayLocal();
            if (r.ValidUntil < today) return Fail("تاريخ الانتهاء مضى");
            if (r.ValidUntil > today.AddDays(MaxDays)) return Fail($"الاستثناء لا يتجاوز {MaxDays} يوماً");
            if (r.TargetUserId == Uid) return Fail("لا يُطلب استثناء لمراسلة نفسك");
            var target = await db.Users.AsNoTracking().Where(u => u.Id == r.TargetUserId && u.IsActive).Select(u => u.FullName).FirstOrDefaultAsync(ct);
            if (target is null) return Fail("الموظف غير موجود أو حسابه غير مفعّل");
            if ((await MailStructure.LoadAsync(db, ct)).MayWrite(Uid, r.TargetUserId)) return Fail("تراسل هذا الموظف مباشرة، ولا حاجة لاستثناء");
            await db.LockAsync($"archive.mail-exception:{Uid}:{r.TargetUserId}", ct);   // pressed twice, it is one request
            if (await db.MailExceptions.AnyAsync(x => x.RequesterUserId == Uid && x.TargetUserId == r.TargetUserId
                    && (x.Status == MailExceptionStatus.Submitted || (x.Status == MailExceptionStatus.Approved && x.ValidUntil >= today)), ct))
                return Fail("لديك طلب أو استثناء قائم لهذا الموظف");
            if (await WorkflowIdAsync(ct) is not { } path)
                return Fail("لم يُحدَّد مسار اعتماد استثناءات المراسلة. يحدده مدير النظام من الإعدادات ← المراسلات حسب الهيكلية");

            var x = new MailException { RequesterUserId = Uid, TargetUserId = r.TargetUserId, Reason = reason, ValidUntil = r.ValidUntil };
            db.MailExceptions.Add(x);
            await db.SaveChangesAsync(ct);
            var me = await db.Users.Where(u => u.Id == Uid).Select(u => u.FullName).FirstOrDefaultAsync(ct);
            var sent = await approvals.SubmitAsync(new SubmitApprovalRequest(RequestType, "Archive", x.Id, $"استثناء مراسلة: {me} ← {target}", path), ct);
            if (!sent.Succeeded) return Fail(sent.Error!);
            x.ApprovalRequestId = sent.Value!.Id;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Submitted", "MailException", x.Id, target, newValues: reason, ct: ct);
            return Result<MailExceptionDto>.Ok((await DtosAsync([x], ct))[0]);
        }, x => x.Succeeded, ct);

    // ---- the administrator ----

    public async Task<MailHierarchySettingsDto> SettingsAsync(CancellationToken ct = default) =>
        new(await EnforcedAsync(db, ct), await WorkflowIdAsync(ct));

    public async Task<Result<MailHierarchySettingsDto>> SaveSettingsAsync(SaveMailHierarchySettingsRequest r, CancellationToken ct = default)
    {
        if (r.ExceptionWorkflowId is { } wf && !await db.WorkflowDefinitions.AnyAsync(w => w.Id == wf && w.IsActive, ct))
            return Result<MailHierarchySettingsDto>.Fail("مسار الموافقة غير موجود أو غير مفعّل");
        await SetAsync(MailSettingKeys.EnforceHierarchy, r.Enforced ? "true" : "false", ct);
        await SetAsync(MailSettingKeys.ExceptionWorkflow, r.ExceptionWorkflowId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Updated", "MailHierarchySettings", 0, null, newValues: CoreGuards.Json(r), ct: ct);
        return Result<MailHierarchySettingsDto>.Ok(await SettingsAsync(ct));
    }

    public async Task<IReadOnlyList<MailExceptionDto>> ActiveAsync(CancellationToken ct = default)
    {
        var today = HrCommon.TodayLocal();
        return await DtosAsync(await db.MailExceptions.AsNoTracking()
            .Where(x => x.Status == MailExceptionStatus.Approved && x.ValidUntil >= today).OrderBy(x => x.ValidUntil).Take(500).ToListAsync(ct), ct);
    }

    public async Task<Result<MailExceptionDto>> RevokeAsync(long id, RevokeMailExceptionRequest r, CancellationToken ct = default)
    {
        var reason = CoreGuards.Clean(r.Reason);
        if (reason.Length is 0 or > 1000) return Result<MailExceptionDto>.Fail("سبب الإلغاء مطلوب ولا يتجاوز 1000 حرف");
        var x = await db.MailExceptions.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null || x.Status != MailExceptionStatus.Approved) return Result<MailExceptionDto>.Fail("لا يُلغى إلا استثناء معتمد");
        x.Status = MailExceptionStatus.Revoked;
        x.DecisionNote = reason;
        x.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Revoked", "MailException", x.Id, newValues: reason, ct: ct);
        return Result<MailExceptionDto>.Ok((await DtosAsync([x], ct))[0]);
    }

    private async Task<long?> WorkflowIdAsync(CancellationToken ct) =>
        long.TryParse(await db.MailSettings.AsNoTracking().Where(s => s.Key == MailSettingKeys.ExceptionWorkflow).Select(s => s.Value).FirstOrDefaultAsync(ct),
            out var id) ? id : null;

    private async Task SetAsync(string key, string value, CancellationToken ct)
    {
        var row = await db.MailSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.MailSettings.Add(new MailSetting { Key = key, Value = value });
        else row.Value = value;
    }

    internal static async Task<IReadOnlyList<MailExceptionDto>> DtosAsync(AppDbContext db, IReadOnlyList<MailException> rows, CancellationToken ct)
    {
        var ids = rows.SelectMany(x => new[] { x.RequesterUserId, x.TargetUserId }).Distinct().ToList();
        var names = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var reqIds = rows.Select(x => x.ApprovalRequestId).OfType<long>().ToList();
        var numbers = await db.ApprovalRequests.AsNoTracking().Where(a => reqIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Number, ct);
        var today = HrCommon.TodayLocal();
        return rows.Select(x => new MailExceptionDto(x.Id, x.ApprovalRequestId is { } a ? numbers.GetValueOrDefault(a) : null,
            x.RequesterUserId, names.GetValueOrDefault(x.RequesterUserId), x.TargetUserId, names.GetValueOrDefault(x.TargetUserId),
            x.Reason, x.ValidUntil, x.Status.ToString(), x.Status == MailExceptionStatus.Approved && x.ValidUntil >= today,
            x.DecisionNote, x.CreatedAt)).ToList();
    }

    private Task<IReadOnlyList<MailExceptionDto>> DtosAsync(IReadOnlyList<MailException> rows, CancellationToken ct) => DtosAsync(db, rows, ct);
}

/// <summary>Approved → the exception starts. Rejected or returned → it never does, and the reason stays on it.</summary>
public sealed class MailExceptionEffectHandler(AppDbContext db, IAuditWriter audit) : IApprovalEffect
{
    public string RequestType => MailHierarchyService.RequestType;

    public async Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var x = await LoadAsync(request, ct);
        if (x.Status != MailExceptionStatus.Submitted) throw new DomainException("الطلب ليس بانتظار الاعتماد");
        if (x.ValidUntil < HrCommon.TodayLocal()) throw new DomainException("انتهت المدة المطلوبة قبل الاعتماد. ارفض الطلب");
        x.Status = MailExceptionStatus.Approved;
        x.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Approved", "MailException", x.Id, ct: ct);
    }

    public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) => CloseAsync(request, MailExceptionStatus.Rejected, reason, ct);
    public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) => CloseAsync(request, MailExceptionStatus.Returned, reason, ct);

    public async Task<ApprovalDescription> DescribeAsync(ApprovalRequest request, CancellationToken ct)
    {
        var x = await LoadAsync(request, ct);
        var people = await db.Users.AsNoTracking().Where(u => u.Id == x.RequesterUserId || u.Id == x.TargetUserId)
            .Select(u => new { u.Id, u.FullName, Unit = u.OrgUnit != null ? u.OrgUnit.Name : null }).ToListAsync(ct);
        string? Who(long id) => people.FirstOrDefault(p => p.Id == id) is { } p ? (p.Unit is null ? p.FullName : $"{p.FullName} ({p.Unit})") : null;
        return new ApprovalDescription(ApprovalDescription.Facts(("employee", Who(x.RequesterUserId)), ("recipient", Who(x.TargetUserId)),
            ("mailUntil", $"{x.ValidUntil:dd/MM/yyyy}"), ("reason", x.Reason)), [], []);
    }

    private async Task CloseAsync(ApprovalRequest request, MailExceptionStatus status, string reason, CancellationToken ct)
    {
        var x = await LoadAsync(request, ct);
        x.Status = status;
        x.DecisionNote = reason;
        x.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(status.ToString(), "MailException", x.Id, newValues: reason, ct: ct);
    }

    private async Task<MailException> LoadAsync(ApprovalRequest request, CancellationToken ct) =>
        await db.MailExceptions.FirstOrDefaultAsync(x => x.Id == request.SourceId, ct) ?? throw new DomainException("طلب استثناء المراسلة غير موجود");
}
