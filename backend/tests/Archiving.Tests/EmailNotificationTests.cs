using System.Reflection;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers;
using Archiving.Application.Features.Email;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Email;
using Archiving.Infrastructure.Persistence;
using MailKit.Security;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Archiving.Tests;

/// <summary>E-mail notifications: each message to its own recipient, only the topics that may leave, retried and logged.</summary>
public sealed class EmailNotificationTests
{
    private const long Employee = 5, Manager = 6, Admin = 7;

    private sealed class Outbox : IEmailTransport
    {
        public List<EmailMessage> Sent { get; } = [];
        public Exception? Fail { get; set; }
        public Task SendAsync(EmailMessage m, CancellationToken ct)
        {
            if (Fail is not null) throw Fail;
            Sent.Add(m);
            return Task.CompletedTask;
        }
    }

    private sealed class Fixed(EmailOptions value) : IOptionsMonitor<EmailOptions>
    {
        public EmailOptions CurrentValue => value;
        public EmailOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<EmailOptions, string?> listener) => null;
    }

    private sealed class Rig
    {
        public AppDbContext Db { get; }
        public Outbox Mail { get; } = new();
        public EmailOptions Options { get; }
        public MutableCurrentUser Me { get; } = new();
        private readonly IConfiguration _config;

        public Rig(EmailMode mode = EmailMode.Smtp)
        {
            Options = new EmailOptions { Mode = mode, Host = "mail.test", From = "system@test.ps", MaxAttempts = 2 };
            _config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://platform.test/" }).Build();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            Db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
            Db.Users.AddRange(
                new User { Id = Employee, FullName = "موظف تجريبي", Email = "employee@x.local", NotificationEmail = "employee@test.ps" },
                new User { Id = Manager, FullName = "مدير تجريبي", Email = "manager@x.local", NotificationEmail = "manager@test.ps" },
                new User { Id = Admin, FullName = "مدير نظام تجريبي", Email = "admin@x.local" });
            Db.SaveChanges();
        }

        public EmailDispatcher Dispatcher => new(Db, Mail, new Fixed(Options), _config, NullLogger<EmailDispatcher>.Instance);
        public EmailAdminService Service => new(Db, Me, new NoopAuditWriter(), Mail, new Fixed(Options), _config, NullLogger<EmailAdminService>.Instance);

        public long Notify(long user, string? entityType, string title = "عنوان", DateTime? at = null)
        {
            var n = new Notification { RecipientUserId = user, Title = title, Body = "نص", EntityType = entityType, EntityId = 1 };
            if (at is { } t) n.CreatedAt = t;
            Db.Notifications.Add(n);
            Db.SaveChanges();
            return n.Id;
        }

        public Task SweepAsync() => Dispatcher.SweepAsync(CancellationToken.None);
        public NotificationDelivery Delivery(long notificationId) => Db.NotificationDeliveries.Single(d => d.NotificationId == notificationId);
    }

    [Fact]
    public async Task Each_person_gets_their_own_message_and_nobody_elses()
    {
        var r = new Rig();
        r.Notify(Manager, "ApprovalRequest", "طلب بانتظارك");
        var mine = r.Notify(Employee, "approval:hr.leave", "اعتُمد طلبك");

        await r.SweepAsync();

        Assert.Equal(["manager@test.ps", "employee@test.ps"], r.Mail.Sent.Select(m => m.To));
        var toEmployee = r.Mail.Sent.Single(m => m.To == "employee@test.ps");
        Assert.Equal("اعتُمد طلبك", toEmployee.Subject);
        Assert.Contains($"https://platform.test/app/open/{mine}", toEmployee.Html);
        Assert.DoesNotContain("طلب بانتظارك", toEmployee.Html);
    }

    [Fact]
    public async Task A_message_is_sent_once()
    {
        var r = new Rig();
        r.Notify(Employee, "LeaveRequest");
        await r.SweepAsync();
        await r.SweepAsync();
        Assert.Single(r.Mail.Sent);
    }

    [Theory]
    [InlineData("InternalMail")]
    [InlineData("DiwanMail")]
    [InlineData("Document")]
    [InlineData("Destruction")]
    [InlineData(null)]
    public async Task Correspondence_and_documents_never_leave_by_email(string? entityType)
    {
        var r = new Rig();
        r.Notify(Employee, entityType);
        await r.SweepAsync();
        Assert.Empty(r.Mail.Sent);
        Assert.Empty(r.Db.NotificationDeliveries);
    }

    [Fact]
    public async Task An_old_notification_is_not_sent_when_mail_is_switched_on()
    {
        var r = new Rig();
        r.Notify(Employee, "LeaveRequest", at: DateTime.UtcNow.AddDays(-2));
        await r.SweepAsync();
        Assert.Empty(r.Mail.Sent);
    }

    [Fact]
    public async Task Test_mode_logs_the_message_and_hands_nothing_to_a_server()
    {
        var r = new Rig(EmailMode.Test);
        var id = r.Notify(Admin, "ApprovalRequest");   // a login that is no mailbox is fine: nothing leaves
        await r.SweepAsync();
        Assert.Empty(r.Mail.Sent);
        Assert.Equal(NotificationDeliveryState.Test, r.Delivery(id).State);
        Assert.Equal("admin@x.local", r.Delivery(id).Address);
    }

    [Fact]
    public async Task Off_queues_nothing()
    {
        var r = new Rig(EmailMode.Off);
        r.Notify(Employee, "LeaveRequest");
        await r.SweepAsync();
        Assert.Empty(r.Db.NotificationDeliveries);
    }

    [Fact]
    public async Task A_muted_topic_a_muted_person_and_a_missing_address_are_skipped_with_the_reason()
    {
        var r = new Rig();
        Assert.True((await r.Service.SaveTopicsAsync(new SaveEmailTopicsRequest([EmailTopics.Approvals, EmailTopics.Requests, EmailTopics.Hr]))).Succeeded);
        Assert.True((await r.Service.SaveUserAsync(Manager, new SaveUserEmailRequest("manager@test.ps", Muted: true))).Succeeded);
        var topic = r.Notify(Employee, "ShiftRoster");
        var person = r.Notify(Manager, "ApprovalRequest");
        var address = r.Notify(Admin, "ApprovalRequest");

        await r.SweepAsync();

        Assert.Empty(r.Mail.Sent);
        Assert.Equal(EmailDispatcher.TopicMuted, r.Delivery(topic).Error);
        Assert.Equal(EmailDispatcher.UserMuted, r.Delivery(person).Error);
        Assert.Equal(EmailDispatcher.NoAddress, r.Delivery(address).Error);
    }

    [Fact]
    public async Task A_failing_server_is_retried_later_then_given_up_on()
    {
        var r = new Rig();
        var id = r.Notify(Employee, "LeaveRequest");
        r.Mail.Fail = new TimeoutException("no answer");
        await r.SweepAsync();
        Assert.Equal(NotificationDeliveryState.Pending, r.Delivery(id).State);
        Assert.True(r.Delivery(id).NextAttemptAt > DateTime.UtcNow);

        await r.SweepAsync();   // not due yet
        Assert.Equal(1, r.Delivery(id).Attempts);

        await r.Dispatcher.SendAsync(DateTime.UtcNow.AddHours(1), CancellationToken.None);
        Assert.Equal(NotificationDeliveryState.Failed, r.Delivery(id).State);

        r.Mail.Fail = null;
        Assert.True((await r.Service.RetryAsync(r.Delivery(id).Id)).Succeeded);
        await r.SweepAsync();
        Assert.Equal(NotificationDeliveryState.Sent, r.Delivery(id).State);
    }

    [Fact]
    public async Task A_refused_recipient_is_not_retried_and_does_not_hold_up_the_others()
    {
        var r = new Rig();
        var id = r.Notify(Employee, "LeaveRequest");
        r.Mail.Fail = new EmailRejectedException("refused", new Exception("550"));
        await r.SweepAsync();
        Assert.Equal(NotificationDeliveryState.Failed, r.Delivery(id).State);
        Assert.Equal(1, r.Delivery(id).Attempts);
    }

    [Fact]
    public async Task One_mailbox_belongs_to_one_person()
    {
        var r = new Rig();
        Assert.Equal("البريد الإلكتروني مستخدم لحساب آخر", (await r.Service.SaveUserAsync(Admin, new SaveUserEmailRequest("EMPLOYEE@test.ps", false))).Error);
        Assert.Equal("البريد الإلكتروني مستخدم لحساب آخر", (await r.Service.SaveUserAsync(Admin, new SaveUserEmailRequest("manager@x.local", false))).Error);
        Assert.Equal("البريد الإلكتروني غير صالح", (await r.Service.SaveUserAsync(Admin, new SaveUserEmailRequest("not an address", false))).Error);
        Assert.True((await r.Service.SaveUserAsync(Admin, new SaveUserEmailRequest("admin@test.ps", false))).Succeeded);
    }

    [Fact]
    public async Task My_emails_are_only_mine()
    {
        var r = new Rig();
        r.Notify(Manager, "ApprovalRequest", "للمدير");
        r.Notify(Employee, "LeaveRequest", "للموظف");
        await r.SweepAsync();
        r.Me.UserId = Employee;
        var mine = await r.Service.MineAsync();
        Assert.Equal("للموظف", Assert.Single(mine.Recent).Subject);
        Assert.Equal("employee@test.ps", mine.Address);
    }

    [Fact]
    public void Text_from_the_database_is_encoded_and_cannot_add_a_header()
    {
        var m = EmailComposer.Compose("a@test.ps", "<b>اسم</b>", "عنوان\r\nBcc: x@evil.test", "<script>alert(1)</script>", null, "مؤسسة", "red;}");
        Assert.DoesNotContain('\r', m.Subject);
        Assert.DoesNotContain('\n', m.Subject);
        Assert.DoesNotContain("<script>", m.Html);
        Assert.DoesNotContain("<b>", m.Html);
        Assert.DoesNotContain("red;}", m.Html);
    }

    [Theory]
    [InlineData("a@test.ps", "a@test.ps")]
    [InlineData(" A@Test.PS ", "a@test.ps")]
    [InlineData("name <a@test.ps>", null)]
    [InlineData("a@test.ps\r\nBcc: b@test.ps", null)]
    [InlineData("a@localhost", null)]
    [InlineData("", null)]
    public void Only_a_plain_address_is_accepted(string input, string? expected) => Assert.Equal(expected, EmailAddresses.Clean(input));

    [Fact]
    public void Mail_is_always_encrypted_unless_the_relay_is_this_machine()
    {
        Assert.Equal(SecureSocketOptions.SslOnConnect, SmtpEmailTransport.SocketOptions(new EmailOptions { Host = "mail.test" }));
        Assert.Equal(SecureSocketOptions.None, SmtpEmailTransport.SocketOptions(new EmailOptions { Host = "127.0.0.1", Security = "None" }));
        Assert.Throws<InvalidOperationException>(() => SmtpEmailTransport.SocketOptions(new EmailOptions { Host = "mail.test", Security = "None" }));
    }

    [Fact]
    public void Every_email_endpoint_declares_a_known_permission_and_writes_are_not_view_only()
    {
        foreach (var action in typeof(EmailController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var attr = action.GetCustomAttribute<HasPermissionAttribute>();
            Assert.True(attr is not null, $"{action.Name} has no permission");
            var code = attr!.Policy![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, PermissionCatalog.AllCodes);
            if (action.GetCustomAttributes<HttpMethodAttribute>().Single().HttpMethods.Single() != "GET")
                Assert.False(code.EndsWith(".View"), $"{action.Name} is guarded only by a View permission");
        }
    }
}
