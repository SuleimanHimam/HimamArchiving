using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Archiving.Api.Common;
using Archiving.Infrastructure.Cluster;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Security.KeyManagement;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// Two application servers on one database (P0 items B, C, D, G, J). Tests marked SQL need a real
/// SQL Server and run only when ARCHIVING_TEST_SQLSERVER holds a connection string; without it they
/// return early, so a green run proves them only when it was set.
/// </summary>
public sealed class MultiNodeTests : IDisposable
{
    private static readonly string? Sql = Environment.GetEnvironmentVariable("ARCHIVING_TEST_SQLSERVER");
    private readonly string _dir = Directory.CreateTempSubdirectory("archiving-multinode-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ } }

    // ── C: one node per background job ──

    [Fact]
    public async Task Job_lease_is_held_by_one_node_and_moves_when_it_goes_away()
    {
        if (string.IsNullOrWhiteSpace(Sql)) return;
        var job = "test-" + Guid.NewGuid().ToString("N");

        var nodeA = new SqlJobLease(Config(Sql), NullLogger<SqlJobLease>.Instance);
        await using var nodeB = new SqlJobLease(Config(Sql), NullLogger<SqlJobLease>.Instance);

        Assert.True(await nodeA.HoldAsync(job, default));
        Assert.True(await nodeA.HoldAsync(job, default));      // still the holder on the next tick
        Assert.False(await nodeB.HoldAsync(job, default));     // the other node skips
        Assert.True(await nodeB.HoldAsync("other-" + job, default)); // a different job is independent

        await nodeA.DisposeAsync();                            // node A stops
        Assert.True(await nodeB.HoldAsync(job, default));      // node B takes over on its next tick
    }

    [Fact]
    public async Task Job_lease_is_always_granted_without_sql_server()
    {
        var mysql = Config("server=localhost;port=3306;database=x;uid=u;pwd=p");
        await using var lease = new SqlJobLease(mysql, NullLogger<SqlJobLease>.Instance);
        Assert.True(await lease.HoldAsync("any", default));
    }

    // ── B: startup migrations, one node at a time ──

    [Fact]
    public async Task Startup_lock_makes_the_second_node_wait()
    {
        if (string.IsNullOrWhiteSpace(Sql)) return;
        var config = Config(Sql);
        var first = await StartupLock.AcquireAsync(config, NullLogger.Instance);

        var second = StartupLock.AcquireAsync(config, NullLogger.Instance);
        await Task.Delay(1500);
        Assert.False(second.IsCompleted);                      // blocked while the first migrates

        await first.DisposeAsync();
        await using var granted = await second.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Two_nodes_migrating_an_empty_database_at_once_both_succeed()
    {
        if (string.IsNullOrWhiteSpace(Sql)) return;
        var name = "archiving_race_" + Guid.NewGuid().ToString("N")[..8];
        var cs = new SqlConnectionStringBuilder(Sql) { InitialCatalog = name }.ConnectionString;
        await ExecMasterAsync($"CREATE DATABASE [{name}]");
        try
        {
            var config = Config(cs);
            async Task Node()
            {
                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                    .UseArchivingDatabase(DbProvider.SqlServer, cs).Options);
                await using var startupLock = await StartupLock.AcquireAsync(config, NullLogger.Instance);
                await db.Database.MigrateAsync();
            }

            await Task.WhenAll(Node(), Node());

            await using var check = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseArchivingDatabase(DbProvider.SqlServer, cs).Options);
            Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecMasterAsync($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
        }
    }

    // ── helpers ──

    private static IConfiguration Config(string cs) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = cs }).Build();

    private static async Task ExecMasterAsync(string sql)
    {
        var cs = new SqlConnectionStringBuilder(Sql) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 120;
        await cmd.ExecuteNonQueryAsync();
    }

    private static X509Certificate2 NewCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=archiving-keyring-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private sealed class Env(string root) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "Archiving.Tests";
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
