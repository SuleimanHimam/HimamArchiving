using Archiving.Domain.Supply;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>«نشاطي الأخير» on the home page (QA report 64): one action once, named by its document number.</summary>
public sealed class ActivityFeedTests
{
    private static readonly DateTime At = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static ActivityFeed.Row Row(long id, string action, string type, long entity, string? title, int seconds, long user = 6) =>
        new(id, action, type, entity, title, At.AddSeconds(seconds), user, "مستخدم تجريبي");

    [Fact]
    public async Task Saving_and_submitting_a_document_is_one_entry_under_its_number()
    {
        await using var db = NewDb();
        db.SupplyDocuments.Add(new SupplyDocument { Id = 3, Type = DocumentType.DSP, Number = "SUP-DSP-2026-00003", Title = "إتلاف تجريبي" });
        await db.SaveChangesAsync();

        // The service's own row, the request filter's copy of it, and the filter's row for the later submit.
        var feed = await ActivityFeed.BuildAsync(db,
        [
            Row(12, "Create", "SupplyDocuments", 3, "إتلاف تجريبي", 60),
            Row(11, "Create", "SupplyDocuments", 3, "إتلاف تجريبي", 0),
            Row(10, "Created", "SupplyDocument", 3, "DSP: إتلاف تجريبي", 0),
        ], 8, default);

        var item = Assert.Single(feed);
        Assert.Equal(("Create", "SupplyDocument", "SUP-DSP-2026-00003", 3L, "DSP"), (item.Action, item.EntityType, item.EntityTitle, item.EntityId, item.Kind));
        Assert.Equal(At, item.CreatedAt);
    }

    [Fact]
    public async Task Different_people_records_and_actions_stay_apart_newest_first()
    {
        await using var db = NewDb();
        var feed = await ActivityFeed.BuildAsync(db,
        [
            Row(14, "Edit", "Documents", 1, "أ", 40),
            Row(13, "Create", "Documents", 1, "أ", 30, user: 7),
            Row(12, "Create", "Documents", 2, "ب", 20),
            Row(11, "Create", "Documents", 1, "أ", 10),
            Row(10, "Create", "Approvals", 0, null, 0),   // nothing to say about it
        ], 8, default);
        Assert.Equal([14, 13, 12, 11], feed.Select(i => i.Id));
        Assert.All(feed, i => Assert.Equal("Document", i.EntityType));
    }

    [Fact]
    public async Task A_step_on_somebody_elses_record_is_not_its_creation()
    {
        await using var db = NewDb();
        db.IssueRequests.Add(new IssueRequest { Id = 1, Number = "SR-2026-00001", Justification = "سبب", CreatedBy = 6 });
        db.WorkOrders.Add(new WorkOrder { Id = 1, Number = "WO-2026-00001", Description = "عطل", CreatedBy = 6 });
        await db.SaveChangesAsync();
        var feed = await ActivityFeed.BuildAsync(db,
        [
            Row(13, "Create", "SupplyRequests", 1, null, 60, user: 8),   // the keeper issues it
            Row(12, "Create", "SupplyMaintenance", 1, null, 1),          // another record that has the same id
            Row(11, "Create", "SupplyRequests", 1, null, 0),
            Row(10, "Created", "IssueRequest", 1, "موظف تجريبي", 0),
        ], 8, default);
        Assert.Equal([("Act", "SR-2026-00001"), ("Create", "WO-2026-00001"), ("Create", "SR-2026-00001")], feed.Select(i => (i.Action, i.EntityTitle)));
    }

    [Fact]
    public async Task A_copy_under_another_name_is_dropped_and_the_count_is_kept()
    {
        await using var db = NewDb();
        var rows = new List<ActivityFeed.Row> { Row(101, "Create", "Employees", 5, "موظف تجريبي", 100), Row(100, "Created", "Employee", 5, "موظف تجريبي", 100) };
        rows.AddRange(Enumerable.Range(1, 20).Select(i => Row(50 - i, "Download", "Documents", i, $"وثيقة {i}", -i)));
        var feed = await ActivityFeed.BuildAsync(db, rows, 8, default);
        Assert.Equal(8, feed.Count);
        Assert.Equal("Employee", feed[0].EntityType);
        Assert.Single(feed, i => i.EntityTitle == "موظف تجريبي");
    }
}
