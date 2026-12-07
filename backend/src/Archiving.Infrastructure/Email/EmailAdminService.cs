using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Email;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Archiving.Infrastructure.Email;

public sealed class EmailAdminService(
    AppDbContext db,
    ICurrentUser currentUser,
    IAuditWriter audit,
    IEmailTransport transport,
    IOptionsMonitor<EmailOptions> options,
    IConfiguration config,
    ILogger<EmailAdminService> log) : IEmailAdminService
{
    private const int MaxPageSize = 100;

    public async Task<EmailStatusDto> StatusAsync(CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        var muted = EmailTopics.Muted(await db.Institutions.OrderBy(i => i.Id).Select(i => i.EmailMutedTopics).FirstOrDefaultAsync(ct));
        return new EmailStatusDto(o.Mode.ToString(), o.Ready, o.Host, o.Port, o.From, EmailDispatcher.LinkTo(config, 1) is not null,
            EmailTopics.All.Select(k => new EmailTopicDto(k, !muted.Contains(k))).ToList());
    }

    public async Task<Result<EmailStatusDto>> SaveTopicsAsync(SaveEmailTopicsRequest r, CancellationToken ct = default)
    {
        if (r.Enabled is null || r.Enabled.Any(k => !EmailTopics.All.Contains(k))) return Result<EmailStatusDto>.Fail("نوع الإشعار غير معروف");
        var inst = await db.Institutions.OrderBy(i => i.Id).FirstOrDefaultAsync(ct);
        if (inst is null) return Result<EmailStatusDto>.Fail("المؤسسة غير معرّفة");
        var before = inst.EmailMutedTopics;
        var muted = string.Join(',', EmailTopics.All.Except(r.Enabled));
        inst.EmailMutedTopics = muted.Length == 0 ? null : muted;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("EmailTopicsUpdated", "Institution", inst.Id, inst.Name, before, inst.EmailMutedTopics, ct);
        return Result<EmailStatusDto>.Ok(await StatusAsync(ct));
    }

    public async Task<Result<string>> SendTestAsync(CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        if (o.Mode != EmailMode.Smtp) return Result<string>.Fail("الإرسال الفعلي غير مفعّل على هذا الخادم");
        if (!o.Ready) return Result<string>.Fail("إعدادات خادم البريد غير مكتملة");
        var me = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == currentUser.UserId, ct);
        if (me is null || EmailAddresses.Resolve(me.NotificationEmail, me.Email, o.Mode) is not { } to)
            return Result<string>.Fail("لا يوجد بريد إلكتروني صالح لحسابك");
        var inst = await db.Institutions.AsNoTracking().OrderBy(i => i.Id).FirstOrDefaultAsync(ct);
        try
        {
            await transport.SendAsync(EmailComposer.Compose(to, me.FullName, "رسالة تجريبية من النظام",
                "وصول هذه الرسالة يعني أن إعدادات البريد صحيحة.", null, inst?.Name ?? string.Empty, inst?.ColorPrimary), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Test e-mail failed");
            return Result<string>.Fail("تعذّر الإرسال. التفاصيل في سجل الخادم");
        }
        await audit.WriteAsync("EmailTested", "User", me.Id, me.FullName, ct: ct);
        return Result<string>.Ok(to);
    }

    public async Task<PagedResult<EmailLogItem>> LogAsync(EmailLogQuery q, CancellationToken ct = default)
    {
        var rows = Emails();
        if (Enum.TryParse<NotificationDeliveryState>(q.State, true, out var state) && Enum.IsDefined(state)) rows = rows.Where(d => d.State == state);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim();
            rows = rows.Where(d => (d.Address != null && d.Address.Contains(s)) || d.Notification.Title.Contains(s) || d.Notification.Recipient.FullName.Contains(s));
        }
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, MaxPageSize);
        return new PagedResult<EmailLogItem>
        {
            Page = page, PageSize = size, TotalCount = await rows.CountAsync(ct),
            Items = await Items(rows.OrderByDescending(d => d.Id).Skip((page - 1) * size).Take(size)).ToListAsync(ct),
        };
    }

    public async Task<Result<bool>> RetryAsync(long id, CancellationToken ct = default)
    {
        var d = await db.NotificationDeliveries.Include(x => x.Notification)
            .FirstOrDefaultAsync(x => x.Id == id && x.Channel == NotificationChannel.Email, ct);
        if (d is null) return Result<bool>.Fail("الرسالة غير موجودة");
        if (d.State is not (NotificationDeliveryState.Failed or NotificationDeliveryState.Skipped)) return Result<bool>.Fail("الرسالة لا تحتاج إعادة إرسال");
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == d.Notification.RecipientUserId && u.IsActive, ct);
        // Re-resolved: the usual reason to retry is that the address has just been corrected.
        if (user is null || EmailAddresses.Resolve(user.NotificationEmail, user.Email, options.CurrentValue.Mode) is not { } to)
            return Result<bool>.Fail("لا يوجد بريد إلكتروني صالح لصاحب الإشعار");
        d.Address = to;
        d.State = NotificationDeliveryState.Pending;
        d.Attempts = 0;
        d.NextAttemptAt = null;
        d.Error = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("EmailRetried", "NotificationDelivery", d.Id, ct: ct);
        return Result<bool>.Ok(true);
    }

    public async Task<PagedResult<UserEmailDto>> UsersAsync(string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var q = db.Users.AsNoTracking().Where(u => u.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(u => u.FullName.Contains(s) || u.Email.Contains(s) || (u.NotificationEmail != null && u.NotificationEmail.Contains(s)));
        }
        page = Math.Max(1, page);
        var size = Math.Clamp(pageSize, 1, MaxPageSize);
        return new PagedResult<UserEmailDto>
        {
            Page = page, PageSize = size, TotalCount = await q.CountAsync(ct),
            Items = await q.OrderBy(u => u.FullName).ThenBy(u => u.Id).Skip((page - 1) * size).Take(size)
                .Select(u => new UserEmailDto(u.Id, u.FullName, u.Email, u.NotificationEmail, u.EmailMuted)).ToListAsync(ct),
        };
    }

    public async Task<Result<UserEmailDto>> SaveUserAsync(long userId, SaveUserEmailRequest r, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return Result<UserEmailDto>.Fail("المستخدم غير موجود");
        string? address = null;
        if (!string.IsNullOrWhiteSpace(r.Email))
        {
            address = EmailAddresses.Clean(r.Email);
            if (address is null) return Result<UserEmailDto>.Fail("البريد الإلكتروني غير صالح");
            // One mailbox, one person: a shared address would show one employee another's requests.
            if (await db.Users.AnyAsync(u => u.Id != userId && (u.NotificationEmail == address || u.Email == address), ct))
                return Result<UserEmailDto>.Fail("البريد الإلكتروني مستخدم لحساب آخر");
        }
        var before = $"{user.NotificationEmail ?? "-"} muted={user.EmailMuted}";
        user.NotificationEmail = address;
        user.EmailMuted = r.Muted;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("EmailAddressUpdated", "User", user.Id, user.FullName, before, $"{address ?? "-"} muted={r.Muted}", ct);
        return Result<UserEmailDto>.Ok(new UserEmailDto(user.Id, user.FullName, user.Email, user.NotificationEmail, user.EmailMuted));
    }

    public async Task<MyEmailsDto> MineAsync(CancellationToken ct = default)
    {
        var mode = options.CurrentValue.Mode;
        var me = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == currentUser.UserId, ct);
        if (me is null) return new MyEmailsDto(mode.ToString(), null, false, []);
        var recent = await Items(Emails().Where(d => d.Notification.RecipientUserId == me.Id).OrderByDescending(d => d.Id).Take(20)).ToListAsync(ct);
        return new MyEmailsDto(mode.ToString(), EmailAddresses.Resolve(me.NotificationEmail, me.Email, mode), me.EmailMuted, recent);
    }

    private IQueryable<NotificationDelivery> Emails() =>
        db.NotificationDeliveries.AsNoTracking().Where(d => d.Channel == NotificationChannel.Email);

    private static IQueryable<EmailLogItem> Items(IQueryable<NotificationDelivery> q) => q.Select(d => new EmailLogItem(
        d.Id, d.CreatedAt, d.Notification.Recipient.FullName, d.Address, d.Notification.Title, d.State.ToString(), d.Error, d.SentAt, d.Attempts));
}
