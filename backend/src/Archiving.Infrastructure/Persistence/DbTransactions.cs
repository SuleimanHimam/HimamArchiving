using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Persistence;

/// <summary>
/// One explicit transaction around a unit of work that saves more than once (an approval and its effect,
/// a number and the record that carries it).
///
/// SQL Server runs with <c>EnableRetryOnFailure</c>, which refuses a user transaction unless it is opened
/// inside the execution strategy, so the body runs as the strategy's delegate. On a retry the change
/// tracker is cleared first, so the body starts from the database again rather than from half-applied
/// entities. Non-relational providers (the in-memory test store) have no transactions: the body runs as is.
/// A call made while a transaction is already open joins it. Audit entries written inside are added to the chain
/// just before the commit, and dropped with the work when it is undone.
/// </summary>
internal static class DbTransactions
{
    /// <summary>
    /// Holds <paramref name="resource"/> until the open transaction ends, so a number read and then written is not
    /// read by another request in between. Outside a transaction, or off SQL Server, it does nothing.
    /// </summary>
    public static async Task LockAsync(this AppDbContext db, string resource, CancellationToken ct)
    {
        if (!db.Database.IsRelational() || db.Database.CurrentTransaction is null
            || db.Database.ProviderName?.EndsWith("SqlServer", StringComparison.Ordinal) != true) return;
        await db.Database.ExecuteSqlAsync($"""
            DECLARE @held int;
            EXEC @held = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
            IF @held < 0 THROW 50001, 'The sequence is busy.', 1;
            """, ct);
    }

    public static async Task<T> InTransactionAsync<T>(this AppDbContext db, Func<Task<T>> body,
        Func<T, bool> commit, CancellationToken ct)
    {
        if (!db.Database.IsRelational() || db.Database.CurrentTransaction is not null)
            return await body();

        var attempt = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0) db.ChangeTracker.Clear();
            db.PendingAudit.Clear();
            db.HoldsAuditUntilCommit = true;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await body();
                if (commit(result))
                {
                    if (db.PendingAudit.Count > 0) await Services.AuditWriter.AppendAsync(db, db.PendingAudit, ct);
                    await tx.CommitAsync(ct);
                }
                else
                {
                    await tx.RollbackAsync(ct);
                    db.ChangeTracker.Clear();
                }
                return result;
            }
            catch
            {
                db.ChangeTracker.Clear();
                throw;
            }
            finally
            {
                db.HoldsAuditUntilCommit = false;
                db.PendingAudit.Clear();
            }
        });
    }
}
