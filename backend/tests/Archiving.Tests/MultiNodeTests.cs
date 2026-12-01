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

    // ── D: one keyring, two servers ──

    [Fact]
    public async Task A_key_wrapped_on_one_node_unwraps_on_the_other()
    {
        using var cert = NewCert();
        var path = Path.Combine(_dir, "keyring.dat");
        var app1 = new CertificateKeyringKekProvider(path, cert);
        var app2 = new CertificateKeyringKekProvider(path, cert);

        var kid = await app1.GetActiveKeyIdAsync();
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrapped = await app1.WrapAsync(kid, dek);

        Assert.Equal(dek, await app2.UnwrapAsync(kid, wrapped));
    }

    [Fact]
    public async Task A_rotation_on_one_node_is_seen_by_the_other()
    {
        using var cert = NewCert();
        var path = Path.Combine(_dir, "keyring.dat");
        var app1 = new CertificateKeyringKekProvider(path, cert);
        var app2 = new CertificateKeyringKekProvider(path, cert);
        await app2.GetActiveKeyIdAsync();                      // app2 caches kek-1

        var rotated = await app1.CreateKeyVersionAsync();
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrapped = await app1.WrapAsync(rotated, dek);

        Assert.Equal(dek, await app2.UnwrapAsync(rotated, wrapped));
    }

    [Fact]
    public async Task Two_nodes_bootstrapping_at_once_end_up_with_one_keyring()
    {
        using var cert = NewCert();
        var path = Path.Combine(_dir, "keyring.dat");
        var nodes = Enumerable.Range(0, 4).Select(_ => new CertificateKeyringKekProvider(path, cert)).ToArray();

        await Task.WhenAll(nodes.Select(n => n.GetActiveKeyIdAsync()));
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrapped = await nodes[0].WrapAsync("kek-1", dek);
        foreach (var n in nodes) Assert.Equal(dek, await n.UnwrapAsync("kek-1", wrapped));
    }

    [Fact]
    public async Task A_keyring_sealed_with_another_certificate_is_refused_clearly()
    {
        using var right = NewCert();
        using var wrong = NewCert();
        var path = Path.Combine(_dir, "keyring.dat");
        await new CertificateKeyringKekProvider(path, right).GetActiveKeyIdAsync();

        var ex = await Assert.ThrowsAsync<CryptographicException>(
            () => new CertificateKeyringKekProvider(path, wrong).GetActiveKeyIdAsync());
        Assert.Contains("different certificate", ex.Message);
    }

    [Fact]
    public void A_certificate_without_its_private_key_is_refused()
    {
        using var cert = NewCert();
        using var publicOnly = X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert));
        Assert.Throws<InvalidOperationException>(() => new CertificateKeyringKekProvider(Path.Combine(_dir, "k.dat"), publicOnly));
    }

    [Fact]
    public async Task Converting_a_dpapi_keyring_keeps_every_key_and_existing_documents_readable()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var cert = NewCert();
        var dpapi = new DpapiKeyringKekProvider(Options.Create(new KmsOptions { KeyringPath = Path.Combine(_dir, "old.dat") }));
        var kek1 = await dpapi.GetActiveKeyIdAsync();
        var kek2 = await dpapi.CreateKeyVersionAsync();
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrappedBefore = await dpapi.WrapAsync(kek1, dek);

        var shared = new CertificateKeyringKekProvider(Path.Combine(_dir, "shared.dat"), cert);
        await KeyringKekProvider.ConvertAsync(dpapi, shared);

        var reopened = new CertificateKeyringKekProvider(Path.Combine(_dir, "shared.dat"), cert);
        Assert.Equal(kek2, await reopened.GetActiveKeyIdAsync());
        Assert.Equal(dek, await reopened.UnwrapAsync(kek1, wrappedBefore));
        await Assert.ThrowsAsync<InvalidOperationException>(() => KeyringKekProvider.ConvertAsync(dpapi, shared));
    }

    // ── G: the real client address behind the balancer ──

    [Fact]
    public async Task Forwarded_for_is_honoured_only_from_the_configured_balancer()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownProxies:0"] = "10.254.1.10",
        }).Build();

        Assert.Equal("10.20.30.40", await ClientIpAsync(config, from: "10.254.1.10", forwardedFor: "10.20.30.40"));
        // Anyone else sending the header cannot choose the address the audit log records.
        Assert.Equal("10.99.0.5", await ClientIpAsync(config, from: "10.99.0.5", forwardedFor: "1.2.3.4"));
    }

    [Fact]
    public void Forwarded_headers_stay_off_until_a_balancer_is_configured()
    {
        Assert.False(ProxyHeaders.Configure(new ServiceCollection(), new ConfigurationBuilder().Build()));
        var bad = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "not-a-cidr",
        }).Build();
        Assert.Throws<InvalidOperationException>(() => ProxyHeaders.Configure(new ServiceCollection(), bad));
    }

    // ── J: draining ──

    [Fact]
    public void A_node_drains_when_stopping_or_when_the_drain_file_exists()
    {
        var env = new Env(_dir);
        var drain = new DrainState(new ConfigurationBuilder().Build(), env);
        Assert.False(drain.IsDraining);

        var flag = Path.Combine(_dir, "drain.flag");
        File.WriteAllText(flag, "");
        Assert.True(drain.IsDraining);
        File.Delete(flag);
        Assert.False(drain.IsDraining);

        drain.MarkStopping();
        Assert.True(drain.IsDraining);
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

    private static async Task<string?> ClientIpAsync(IConfiguration config, string from, string forwardedFor)
    {
        var services = new ServiceCollection();
        Assert.True(ProxyHeaders.Configure(services, config));
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>();

        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(from);
        ctx.Request.Headers["X-Forwarded-For"] = forwardedFor;
        string? seen = null;
        var mw = new ForwardedHeadersMiddleware(c => { seen = c.Connection.RemoteIpAddress?.ToString(); return Task.CompletedTask; },
            NullLoggerFactory.Instance, options);
        await mw.Invoke(ctx);
        return seen;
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
