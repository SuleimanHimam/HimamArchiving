using Archiving.Api.Authorization;
using Archiving.Api.Common;
using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Archiving.Tests;

/// <summary>What reaches the audit journal (project standards §5.3), and that it stays one unbroken chain.</summary>
public class AuditJournalTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Theory]
    [InlineData("Approved", "LeaveRequest")]
    [InlineData("Rejected", "SupplyDocument")]
    [InlineData("Returned", "PersonnelAction")]
    [InlineData("Updated", "Employee")]
    [InlineData("PermissionsUpdated", "Role")]
    [InlineData("RolesUpdated", "User")]
    [InlineData("PasswordReset", "User")]
    [InlineData("Exported", "SupplyReport")]
    [InlineData("SensitiveRevealed", "Employee")]
    [InlineData("Viewed", "Payslip")]
    public async Task Every_act_is_journaled(string action, string entity)
    {
        using var db = NewDb();
        await new AuditWriter(db, new TestCurrentUser()).WriteAsync(action, entity, 1);
        Assert.Equal((action, entity), (await db.AuditLogs.Select(a => new { a.Action, a.EntityType }).SingleAsync()) is var e ? (e.Action, e.EntityType) : default);
    }

    [Theory]
    [InlineData("View", "Documents")]
    [InlineData("NoReplyReminder", "InternalMail")]
    [InlineData("Deleted", "Audit")]
    public async Task What_is_not_an_act_is_not(string action, string entity)
    {
        using var db = NewDb();
        var writer = new AuditWriter(db, new TestCurrentUser());
        await writer.WriteAsync(action, entity, 1);
        Assert.Empty(db.AuditLogs);
        Assert.Equal(0, writer.Written);
    }

    [Fact]
    public async Task The_entries_make_one_chain()
    {
        using var db = NewDb();
        var writer = new AuditWriter(db, new TestCurrentUser());
        foreach (var action in new[] { "Created", "Approved", "Exported" }) await writer.WriteAsync(action, "X", 1, "t", "a", "b");

        var r = AuditChainVerifier.Verify(await db.AuditLogs.OrderBy(a => a.Id).ToListAsync());
        Assert.True(r.Intact, r.Detail);
        Assert.Equal(3, r.Verified);
    }

    // ---- the request filter ----

    private sealed record Record(long Id, string DocumentNumber, string Title, string Confidentiality);
    private sealed record Mail(long Id, string MailNumber, string Subject, ConfidentialityLevel Classification);

    private static async Task<List<(string Action, string? Title)>> RequestAsync(string method, string permission, object body, Func<IAuditWriter, Task>? service = null)
    {
        using var db = NewDb();
        var writer = new AuditWriter(db, new TestCurrentUser());
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        var route = new RouteData();
        route.Values["id"] = "7";
        var descriptor = new ActionDescriptor
        {
            EndpointMetadata = [new HasPermissionAttribute(permission)],
            AttributeRouteInfo = new AttributeRouteInfo { Template = "api/x/{id:long}" },
        };
        var action = new ActionContext(http, route, descriptor);
        var context = new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object());

        await new AuditActionFilter(writer, db, NullLogger<AuditActionFilter>.Instance).OnActionExecutionAsync(context, async () =>
        {
            if (service is not null) await service(writer);
            return new ActionExecutedContext(action, [], new object()) { Result = new OkObjectResult(body) };
        });
        return (await db.AuditLogs.Select(a => new { a.Action, a.EntityTitle }).ToListAsync()).Select(a => (a.Action, a.EntityTitle)).ToList();
    }

    [Fact]
    public async Task A_request_the_service_recorded_gets_no_second_entry()
    {
        var entries = await RequestAsync("POST", "HrLeave.Edit", new { Id = 7 }, w => w.WriteAsync("Approved", "LeaveRequest", 7));
        Assert.Equal("Approved", Assert.Single(entries).Action);
        Assert.Equal("Create", Assert.Single(await RequestAsync("POST", "HrLeave.Edit", new { Id = 7 })).Action);
    }

    [Fact]
    public async Task Opening_a_classified_record_is_recorded_by_its_number()
    {
        Assert.Empty(await RequestAsync("GET", "Documents.View", new Record(7, "DOC-1", "عنوان", "Internal")));
        Assert.Equal(("Viewed", "DOC-2"), Assert.Single(await RequestAsync("GET", "Documents.View", new Record(7, "DOC-2", "عنوان سري", "Confidential"))));
        Assert.Equal(("Viewed", "INT-3"),
            Assert.Single(await RequestAsync("GET", "Correspondence.View", new Mail(7, "INT-3", "موضوع سري", ConfidentialityLevel.HighlyConfidential))));
    }
}
