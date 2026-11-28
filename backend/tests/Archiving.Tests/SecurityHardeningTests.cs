using Archiving.Api.Common;
using Archiving.Api.Controllers;
using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Common;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Security;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace Archiving.Tests;

public sealed class SecurityHardeningTests
{
    // ── S15: the tracked placeholder signing key never runs outside Development ──

    [Theory]
    [InlineData("CHANGE_ME-set-a-long-random-secret-at-least-32-chars-in-appsettings.Development.json")]
    [InlineData("SET_BY_INSTALLER")]
    [InlineData("short-key")]
    [InlineData("")]
    public void Jwt_key_is_refused_in_production_when_placeholder_or_short(string key) =>
        Assert.NotNull(StartupGuards.JwtKeyProblem(new JwtOptions { Key = key }, isDevelopment: false));

    [Fact]
    public void Jwt_key_random_32_bytes_is_accepted_in_production() =>
        Assert.Null(StartupGuards.JwtKeyProblem(new JwtOptions { Key = Convert.ToBase64String(new byte[48]) }, isDevelopment: false));

    [Fact]
    public void Jwt_placeholder_is_tolerated_in_development_but_empty_is_not()
    {
        Assert.Null(StartupGuards.JwtKeyProblem(new JwtOptions { Key = "CHANGE_ME-dev" }, isDevelopment: true));
        Assert.NotNull(StartupGuards.JwtKeyProblem(new JwtOptions { Key = "" }, isDevelopment: true));
    }

    // ── S3: security headers on every response ──

    [Fact]
    public async Task Security_headers_are_set_and_hsts_only_outside_development()
    {
        var prod = await RunHeadersAsync(isDevelopment: false);
        Assert.Equal("nosniff", prod["X-Content-Type-Options"]);
        Assert.Equal("SAMEORIGIN", prod["X-Frame-Options"]);
        Assert.Contains("object-src 'none'", prod["Content-Security-Policy"].ToString());
        Assert.Contains("frame-ancestors 'self'", prod["Content-Security-Policy"].ToString());
        Assert.Contains("base-uri 'self'", prod["Content-Security-Policy"].ToString());
        Assert.True(prod.ContainsKey("Strict-Transport-Security"));

        var dev = await RunHeadersAsync(isDevelopment: true);
        Assert.False(dev.ContainsKey("Strict-Transport-Security"));
    }

    [Fact]
    public async Task A_stricter_policy_set_by_the_endpoint_is_not_overwritten()
    {
        var h = await RunHeadersAsync(false, ctx =>
        {
            StoredFileHeaders.Apply(ctx.Response, "text/html");
            return Task.CompletedTask;
        });
        Assert.StartsWith("sandbox", h["Content-Security-Policy"].ToString());
    }

    // ── S2: stored bytes never go out as something a browser executes ──

    [Theory]
    [InlineData("text/html")]
    [InlineData("image/svg+xml")]
    [InlineData("application/xhtml+xml")]
    [InlineData("text/javascript")]
    [InlineData("text/xml")]
    [InlineData(null)]
    public void Scriptable_types_are_served_as_octet_stream(string? claimed)
    {
        Assert.Equal("application/octet-stream", StoredFileHeaders.SafeContentType(claimed));
        Assert.False(StoredFileHeaders.IsPreviewable(claimed));
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/png")]
    [InlineData("IMAGE/JPEG; charset=binary")]
    public void Inert_previewable_types_keep_their_label(string claimed)
    {
        Assert.True(StoredFileHeaders.IsPreviewable(claimed));
        Assert.Equal(claimed.Split(';')[0].Trim().ToLowerInvariant(), StoredFileHeaders.SafeContentType(claimed));
    }

    [Fact]
    public void Office_documents_download_with_their_type_but_never_inline()
    {
        const string docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        Assert.Equal(docx, StoredFileHeaders.SafeContentType(docx));
        Assert.False(StoredFileHeaders.IsPreviewable(docx));
    }

    [Fact]
    public void Apply_sandboxes_the_response()
    {
        var ctx = new DefaultHttpContext();
        Assert.Equal("application/octet-stream", StoredFileHeaders.Apply(ctx.Response, "text/html"));
        Assert.StartsWith("sandbox", ctx.Response.Headers["Content-Security-Policy"].ToString());
        Assert.Equal("nosniff", ctx.Response.Headers["X-Content-Type-Options"]);
    }

    // ── S5: the audit chain cannot be re-sealed in production, and the refusal is recorded ──

    [Fact]
    public async Task Audit_reseal_is_refused_outside_development_and_audited()
    {
        var audit = new RecordingAudit();
        var controller = new AuditController(null!, null!, audit, null!, null!);

        var result = await controller.Reseal(new Env(isDevelopment: false), CancellationToken.None);

        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, status.StatusCode);
        Assert.Contains(audit.Actions, a => a == "ResealRefused");
    }

    // ── S12: concurrent stock checks on the same item/warehouse are serialised ──

    /// <summary>
    /// Needs a real SQL Server (application locks do not exist in the in-memory store). Runs when
    /// ARCHIVING_TEST_SQLSERVER holds a connection string; any database works, nothing is created.
    /// Without it the test returns early, so a green run here proves the lock only when it was set.
    /// </summary>
    [Fact]
    public async Task Stock_lock_blocks_a_second_transaction_until_the_first_ends()
    {
        var cs = Environment.GetEnvironmentVariable("ARCHIVING_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(cs)) return;

        await using var a = SqlServerContext(cs);
        await using var b = SqlServerContext(cs);
        var item = Random.Shared.NextInt64(1_000_000, long.MaxValue);

        await using (var txA = await a.Database.BeginTransactionAsync())
        {
            await SupplyCommon.LockStockAsync(a, item, 1, CancellationToken.None);

            await using var txB = await b.Database.BeginTransactionAsync();
            // Held by A: B gives up after its short timeout with the user-facing message.
            var ex = await Assert.ThrowsAsync<DomainException>(() =>
                SupplyCommon.LockStockAsync(b, item, 1, CancellationToken.None, timeoutMs: 300));
            Assert.Contains("مشغول", ex.Message);
            // A different warehouse is a different lock.
            await SupplyCommon.LockStockAsync(b, item, 2, CancellationToken.None, timeoutMs: 300);
            await txB.RollbackAsync();

            await txA.CommitAsync();
        }

        // Released with A's transaction: B now gets it.
        await using var txB2 = await b.Database.BeginTransactionAsync();
        await SupplyCommon.LockStockAsync(b, item, 1, CancellationToken.None, timeoutMs: 300);
        await txB2.RollbackAsync();
    }

    [Fact]
    public async Task Stock_lock_outside_a_transaction_is_a_programming_error_on_sql_server()
    {
        var cs = Environment.GetEnvironmentVariable("ARCHIVING_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(cs)) return;
        await using var db = SqlServerContext(cs);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SupplyCommon.LockStockAsync(db, 1, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Stock_lock_is_a_no_op_on_the_in_memory_store()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await SupplyCommon.LockStockAsync(db, 1, 1, CancellationToken.None);
    }

    // ── helpers ──

    private static AppDbContext SqlServerContext(string cs) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(cs).Options);

    private static async Task<IHeaderDictionary> RunHeadersAsync(bool isDevelopment, Func<HttpContext, Task>? endpoint = null)
    {
        var ctx = new DefaultHttpContext();
        var feature = new StartingResponseFeature();
        ctx.Features.Set<IHttpResponseFeature>(feature);
        var mw = new SecurityHeadersMiddleware(endpoint is null ? _ => Task.CompletedTask : c => endpoint(c), new Env(isDevelopment));
        await mw.InvokeAsync(ctx);
        await feature.FireAsync();
        return feature.Headers;
    }

    private sealed class StartingResponseFeature : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Cb, object State)> _starting = [];
        public override void OnStarting(Func<object, Task> callback, object state) => _starting.Add((callback, state));
        public async Task FireAsync() { foreach (var (cb, s) in _starting) await cb(s); }
    }

    private sealed class RecordingAudit : IAuditWriter
    {
        public List<string> Actions { get; } = [];
        public Task WriteAsync(string action, string entityType, long entityId, string? entityTitle = null,
            string? oldValues = null, string? newValues = null, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }

    private sealed class Env(bool isDevelopment) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = isDevelopment ? "Development" : "Production";
        public string ApplicationName { get; set; } = "Archiving.Tests";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
