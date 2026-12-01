using Archiving.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Archiving.Infrastructure.Cluster;

/// <summary>
/// Serialises the startup work that changes the schema or seeds data (migrations, RBAC seed,
/// letterhead mapping). Two application servers started together would otherwise both apply the same
/// migration and one of them would fail on "object already exists". The second node waits, then finds
/// nothing left to apply.
/// </summary>
public static class StartupLock
{
    public const string Resource = "archiving.startup.migrate";

    /// <summary>Holds the startup lock until disposed. A no-op on MySQL (single-node installs).</summary>
    public static async Task<IAsyncDisposable> AcquireAsync(IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        var cs = config.GetConnectionString("Default");
        if (cs is null || DatabaseProviders.Parse(config["Database:Provider"], cs) != DbProvider.SqlServer)
            return NoLock.Instance;

        var wait = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Cluster:StartupLockMinutes", 10)));
        logger.LogInformation("Waiting for the startup lock (up to {Wait})", wait);
        var conn = await SqlAppLock.TryAcquireAsync(cs, Resource, wait, ct).ConfigureAwait(false)
            ?? throw new TimeoutException(
                $"Another node held the startup lock for more than {wait}. Check the other application server's log.");
        logger.LogInformation("Startup lock taken");
        return conn;
    }

    private sealed class NoLock : IAsyncDisposable
    {
        public static readonly NoLock Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
