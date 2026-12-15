using Archiving.Domain.Entities;
using Archiving.Infrastructure.Services;
using Xunit;

namespace Archiving.Tests;

public class AuditChainTests
{
    private static AuditLog Sealed(long id, string action, string? previousHash)
    {
        var e = new AuditLog
        {
            Id = id,
            UserId = 1,
            Action = action,
            EntityType = "Document",
            EntityId = id,
            CreatedAt = new DateTime(2026, 1, 1, 0, 0, (int)id, DateTimeKind.Utc),
            PreviousHash = previousHash,
        };
        e.Hash = AuditHash.Compute(e, previousHash);
        return e;
    }

    private static List<AuditLog> ValidChain()
    {
        var e1 = Sealed(1, "Created", null);
        var e2 = Sealed(2, "Edited", e1.Hash);
        var e3 = Sealed(3, "Approved", e2.Hash);
        return [e1, e2, e3];
    }

    [Fact]
    public void Compute_is_deterministic()
    {
        var e = Sealed(1, "Created", null);
        Assert.Equal(e.Hash, AuditHash.Compute(e, e.PreviousHash));
    }

    [Fact]
    public void Compute_changes_when_content_changes()
    {
        var e = Sealed(1, "Created", null);
        var tampered = AuditHash.Compute(new AuditLog { Id = 1, UserId = 1, Action = "Deleted", EntityType = "Document", EntityId = 1, CreatedAt = e.CreatedAt }, null);
        Assert.NotEqual(e.Hash, tampered);
    }

    [Fact]
    public void Intact_chain_verifies()
    {
        var result = AuditChainVerifier.Verify(ValidChain());
        Assert.True(result.Intact);
        Assert.Equal(3, result.Total);
        Assert.Equal(3, result.Verified);
        Assert.Null(result.FirstBrokenId);
    }

    [Fact]
    public void Tampered_content_is_detected()
    {
        var chain = ValidChain();
        chain[1].Action = "Deleted"; // modify content after the entry was sealed

        var result = AuditChainVerifier.Verify(chain);
        Assert.False(result.Intact);
        Assert.Equal(2, result.FirstBrokenId);
    }

    /// <summary>QA 92: two requests that read the same last entry both followed it. Nothing was changed and nothing is missing.</summary>
    [Fact]
    public void Entries_written_at_the_same_moment_do_not_break_the_chain()
    {
        var e1 = Sealed(1, "Created", null);
        var e2 = Sealed(2, "Edited", e1.Hash);
        var e3 = Sealed(3, "Edited", e1.Hash);
        var e4 = Sealed(4, "Approved", e2.Hash);      // read before the third had been written
        var e5 = Sealed(5, "Approved", e4.Hash);
        var result = AuditChainVerifier.Verify([e1, e2, e3, e4, e5]);
        Assert.Equal((true, 5), (result.Intact, result.Verified));
        Assert.Equal([3, 4], result.Forks);

        // One of them removed or changed is still found.
        Assert.Equal(5, AuditChainVerifier.Verify([e1, e2, e3, e5]).FirstBrokenId);
        e3.NewValues = "x";
        Assert.Equal(3, AuditChainVerifier.Verify([e1, e2, e3, e4, e5]).FirstBrokenId);
    }

    /// <summary>An entry that points far back was not written together with what it skips.</summary>
    [Fact]
    public void An_entry_slipped_in_later_breaks_the_chain()
    {
        var e1 = Sealed(1, "Created", null);
        var e2 = Sealed(2, "Edited", e1.Hash);
        var late = Sealed(50, "Edited", e1.Hash);
        Assert.Equal(50, AuditChainVerifier.Verify([e1, e2, late]).FirstBrokenId);
    }

    [Fact]
    public void Broken_link_is_detected()
    {
        var chain = ValidChain();
        chain[2].PreviousHash = "DEADBEEF"; // break the link to the prior entry

        var result = AuditChainVerifier.Verify(chain);
        Assert.False(result.Intact);
        Assert.Equal(3, result.FirstBrokenId);
    }

    [Fact]
    public void Empty_log_is_intact()
    {
        var result = AuditChainVerifier.Verify([]);
        Assert.True(result.Intact);
        Assert.Equal(0, result.Total);
    }
}
