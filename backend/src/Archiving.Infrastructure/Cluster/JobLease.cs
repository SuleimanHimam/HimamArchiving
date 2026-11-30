using Archiving.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Archiving.Infrastructure.Cluster;

/// <summary>
/// Which node runs a background job. With two application servers behind the load balancer every
/// hosted service starts on both; a sweep that sends notifications, delivers webhooks or disposes
/// records must run on one of them only.
/// </summary>
public interface IJobLease
{
    /// <summary>True when this node holds (or has just taken) the job's lease and should run the cycle.</summary>
    Task<bool> HoldAsync(string job, CancellationToken ct);
}

/// <summary>
/// Leadership per job through a session-owned <c>sp_getapplock</c>. The first node to ask holds the
/// lease for as long as its session lives; the other node skips every cycle. If the holder stops or
/// loses its connection, SQL Server drops the lock and the next tick on the other node takes over —
/// so a job never runs on two nodes at once and never stops running while one node is up.
///
/// <para>Deliberately on the database and not Redis: under the approved five-server layout Redis is a
/// single instance with no replica, and a lock that disappears with it turns into double execution.</para>
///
/// <para>On MySQL (single-node installs) there is no second node to coordinate, so every call is true.</para>
/// </summary>
public sealed class SqlJobLease : IJobLease, IAsyncDisposable
{
    private const string Prefix = "archiving.job:";
    private readonly string? _cs;
    private readonly ILogger<SqlJobLease> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, SqlConnection> _held = new(StringComparer.Ordinal);

    public SqlJobLease(IConfiguration config, ILogger<SqlJobLease> log)
    {
        _log = log;
        var cs = config.GetConnectionString("Default");
        if (cs is not null && DatabaseProviders.Parse(config["Database:Provider"], cs) == DbProvider.SqlServer)
            _cs = cs;
    }

    public async Task<bool> HoldAsync(string job, CancellationToken ct)
    {
        if (_cs is null) return true;
        var resource = Prefix + job;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_held.TryGetValue(job, out var conn))
            {
                try
                {
                    if (await SqlAppLock.StillHeldAsync(conn, resource, ct).ConfigureAwait(false)) return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Lease check failed for job {Job}", job);
                }
                _held.Remove(job);
                await conn.DisposeAsync().ConfigureAwait(false);
                _log.LogWarning("Lost the lease for job {Job}; another node may take it", job);
            }

            var granted = await SqlAppLock.TryAcquireAsync(_cs, resource, TimeSpan.Zero, ct).ConfigureAwait(false);
            if (granted is null) return false;
            _held[job] = granted;
            _log.LogInformation("This node now runs job {Job}", job);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Database unreachable: skip the cycle rather than risk running it on both nodes.
            _log.LogWarning(ex, "Could not take the lease for job {Job}; skipping this cycle", job);
            return false;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var conn in _held.Values) await conn.DisposeAsync().ConfigureAwait(false);
        _held.Clear();
        _gate.Dispose();
    }
}
