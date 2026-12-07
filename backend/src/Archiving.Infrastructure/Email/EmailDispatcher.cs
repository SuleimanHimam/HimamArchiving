using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Archiving.Infrastructure.Email;

/// <summary>
/// Turns in-app notifications into e-mail. It reads the notifications themselves, so every screen that
/// notifies somebody is covered without knowing about mail, and each message goes to that notification's own
/// recipient and nobody else. <see cref="NotificationDelivery"/> is the outbox: queued once, retried, kept as
/// the log.
/// </summary>
public sealed class EmailDispatcher(
    AppDbContext db,
    IEmailTransport transport,
    IOptionsMonitor<EmailOptions> options,
    IConfiguration config,
    ILogger<EmailDispatcher> log)
{
    // Skip reasons, shown by the client through its translations.
    public const string TopicMuted = "topic-muted", UserMuted = "user-muted", NoAddress = "no-address";

    private const int QueueBatch = 200, SendBatch = 50;
    /// <summary>How far back the queue looks, so switching mail on does not send last week's notifications.</summary>
    private static readonly TimeSpan Lookback = TimeSpan.FromHours(6);

    public async Task SweepAsync(CancellationToken ct)
    {
        if (options.CurrentValue.Mode == EmailMode.Off) return;
        await QueueAsync(DateTime.UtcNow, ct);
        await SendAsync(DateTime.UtcNow, ct);
    }

    internal async Task<int> QueueAsync(DateTime now, CancellationToken ct)
    {
        var mode = options.CurrentValue.Mode;
        var since = now - Lookback;
        var due = await db.Notifications.AsNoTracking()
            .Where(n => n.CreatedAt >= since && n.EntityType != null
                && (EmailTopics.EntityTypes.Contains(n.EntityType) || n.EntityType.StartsWith(ApprovalOutcomeHandler.NotificationEntityPrefix))
                && !db.NotificationDeliveries.Any(d => d.NotificationId == n.Id && d.Channel == NotificationChannel.Email))
            .OrderBy(n => n.Id).Take(QueueBatch)
            .Select(n => new { n.Id, n.EntityType, n.RecipientUserId }).ToListAsync(ct);
        if (due.Count == 0) return 0;

        var muted = EmailTopics.Muted(await db.Institutions.OrderBy(i => i.Id).Select(i => i.EmailMutedTopics).FirstOrDefaultAsync(ct));
        var ids = due.Select(n => n.RecipientUserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.IsActive)
            .Select(u => new { u.Id, u.NotificationEmail, u.Email, u.EmailMuted }).ToDictionaryAsync(u => u.Id, ct);

        foreach (var n in due)
        {
            var user = users.GetValueOrDefault(n.RecipientUserId);
            var address = user is null ? null : EmailAddresses.Resolve(user.NotificationEmail, user.Email, mode);
            var skip = muted.Contains(EmailTopics.Of(n.EntityType)!) ? TopicMuted
                : user?.EmailMuted == true ? UserMuted
                : address is null ? NoAddress : null;
            db.NotificationDeliveries.Add(new NotificationDelivery
            {
                NotificationId = n.Id, Channel = NotificationChannel.Email, Address = address, Error = skip,
                State = skip is null ? NotificationDeliveryState.Pending : NotificationDeliveryState.Skipped,
            });
        }
        await db.SaveChangesAsync(ct);
        return due.Count;
    }

    internal async Task SendAsync(DateTime now, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (!o.Ready) return;   // queued mail waits for the server to be configured
        var due = await db.NotificationDeliveries.Include(d => d.Notification)
            .Where(d => d.Channel == NotificationChannel.Email && d.State == NotificationDeliveryState.Pending
                && (d.NextAttemptAt == null || d.NextAttemptAt <= now))
            .OrderBy(d => d.Id).Take(SendBatch).ToListAsync(ct);
        if (due.Count == 0) return;

        var inst = await db.Institutions.AsNoTracking().OrderBy(i => i.Id).Select(i => new { i.Name, i.ColorPrimary }).FirstOrDefaultAsync(ct);
        var ids = due.Select(d => d.Notification.RecipientUserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        foreach (var d in due)
        {
            d.Attempts++;
            var serverDown = false;
            try
            {
                if (o.Mode == EmailMode.Test) d.State = NotificationDeliveryState.Test;
                else
                {
                    await transport.SendAsync(EmailComposer.Compose(d.Address!, names.GetValueOrDefault(d.Notification.RecipientUserId),
                        d.Notification.Title, d.Notification.Body, LinkTo(config, d.NotificationId), inst?.Name ?? string.Empty, inst?.ColorPrimary), ct);
                    d.State = NotificationDeliveryState.Sent;
                }
                d.Succeeded = true;
                d.SentAt = now;
                d.Error = null;
                d.NextAttemptAt = null;
            }
            catch (EmailRejectedException ex)
            {
                d.State = NotificationDeliveryState.Failed;
                d.Error = Short(ex.InnerException?.Message ?? ex.Message);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The id only: addresses and subjects stay out of the server log.
                log.LogWarning(ex, "E-mail delivery {DeliveryId} failed (attempt {Attempt})", d.Id, d.Attempts);
                d.Error = Short(ex.Message);
                if (d.Attempts >= Math.Max(1, o.MaxAttempts)) d.State = NotificationDeliveryState.Failed;
                else d.NextAttemptAt = now.AddMinutes(Math.Pow(2, d.Attempts));
                serverDown = true;
            }
            await db.SaveChangesAsync(ct);
            if (serverDown) break;   // the rest would wait out the same timeout; the next sweep tries again
        }
    }

    /// <summary>The page that opens a notification, or null when the system's public address is not configured:
    /// a background job has no request to read it from.</summary>
    internal static string? LinkTo(IConfiguration config, long notificationId)
    {
        var root = config["App:PublicBaseUrl"]?.Trim().TrimEnd('/');
        return Uri.TryCreate(root, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? $"{root}/app/open/{notificationId}" : null;
    }

    private static string Short(string v) => v.Length > 250 ? v[..250] : v;
}
