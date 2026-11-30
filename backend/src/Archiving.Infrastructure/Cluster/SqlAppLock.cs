using System.Data;
using Microsoft.Data.SqlClient;

namespace Archiving.Infrastructure.Cluster;

/// <summary>
/// SQL Server application locks owned by a dedicated, unpooled session.
///
/// <para>Session-owned rather than transaction-owned because the holder (a startup migration, a
/// background job's leadership) outlives any one transaction. Unpooled because a session lock lives
/// as long as the physical connection: returned to a pool, the connection — and the lock — would stay
/// open after the holder disposed it.</para>
/// </summary>
public static class SqlAppLock
{
    /// <summary>Opens an unpooled session and takes <paramref name="resource"/> exclusively.
    /// Returns the open session holding the lock, or <c>null</c> when it was not granted in time.
    /// Disposing the connection releases the lock.</summary>
    public static async Task<SqlConnection?> TryAcquireAsync(
        string connectionString, string resource, TimeSpan timeout, CancellationToken ct)
    {
        var conn = new SqlConnection(Unpooled(connectionString));
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "sp_getapplock";
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.CommandTimeout = (int)Math.Ceiling(timeout.TotalSeconds) + 30;
            cmd.Parameters.AddWithValue("@Resource", resource);
            cmd.Parameters.AddWithValue("@LockMode", "Exclusive");
            cmd.Parameters.AddWithValue("@LockOwner", "Session");
            cmd.Parameters.AddWithValue("@LockTimeout", (int)timeout.TotalMilliseconds);
            var rc = cmd.Parameters.Add("@rc", SqlDbType.Int);
            rc.Direction = ParameterDirection.ReturnValue;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            // 0 granted, 1 granted after waiting; negative is timeout/cancel/deadlock/error.
            if ((int)rc.Value >= 0) return conn;
            await conn.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>True while <paramref name="conn"/> is open and still holds <paramref name="resource"/>.</summary>
    public static async Task<bool> StillHeldAsync(SqlConnection conn, string resource, CancellationToken ct)
    {
        if (conn.State != ConnectionState.Open) return false;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT APPLOCK_MODE('public', @r, 'Session')";
        cmd.Parameters.AddWithValue("@r", resource);
        return (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) as string == "Exclusive";
    }

    private static string Unpooled(string cs) =>
        new SqlConnectionStringBuilder(cs) { Pooling = false, ApplicationName = "Archiving.Lock" }.ConnectionString;
}
