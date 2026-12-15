using Archiving.Domain.Entities;

namespace Archiving.Infrastructure.Services;

/// <summary>Result of verifying the audit hash chain (ISO 15489 / 16363 tamper-evidence). <paramref name="Forks"/> are entries
/// written at the same moment as another: whole, and nothing is missing, so they do not break it.</summary>
public sealed record AuditChainResult(bool Intact, int Total, int Verified, long? FirstBrokenId, string? Detail, IReadOnlyList<long> Forks);

/// <summary>Pure verification of the audit hash chain: re-links and re-hashes every entry.
/// Operates on an in-memory list so it is trivially unit-testable.</summary>
public static class AuditChainVerifier
{
    /// <summary>How far apart two entries of the same moment may be. Before the chain was written under a lock (December 2026),
    /// two requests could read the same last entry and both follow it (QA 92: «broken at #442»).</summary>
    private static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(10);

    /// <param name="orderedById">Audit entries in ascending Id order.</param>
    public static AuditChainResult Verify(IReadOnlyList<AuditLog> orderedById)
    {
        string? previousHash = null;
        var verified = 0;
        var forks = new List<long>();
        var writtenAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);     // an entry, by its hash
        var followedAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);    // when an entry was last followed, by its hash

        foreach (var e in orderedById)
        {
            if (!string.Equals(AuditHash.Compute(e, e.PreviousHash), e.Hash, StringComparison.Ordinal))
                return Broken(e, "تعديل على محتوى السجل: قيمة التجزئة لا تطابق المحتوى");

            if (e.PreviousHash != previousHash)
            {
                // It names an entry that is there, only not the one just before it, and was written together with that one's
                // neighbours. An entry that was removed cannot be named by anything left.
                var together = e.PreviousHash is { } named && writtenAt.TryGetValue(named, out var at)
                    && (Near(at, e.CreatedAt) || (followedAt.TryGetValue(named, out var next) && Near(next, e.CreatedAt)));
                if (!together) return Broken(e, "كسر في تسلسل السجل: سجل حُذف أو أُقحم قبله");
                forks.Add(e.Id);
            }

            verified++;
            if (e.PreviousHash is { } prior) followedAt[prior] = e.CreatedAt;
            if (e.Hash is { } own) writtenAt[own] = e.CreatedAt;
            previousHash = e.Hash;
        }

        return new AuditChainResult(true, orderedById.Count, verified, null, null, forks);

        AuditChainResult Broken(AuditLog at, string detail) => new(false, orderedById.Count, verified, at.Id, detail, forks);
    }

    private static bool Near(DateTime a, DateTime b) => (a - b).Duration() <= SameMoment;
}
