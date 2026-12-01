namespace Archiving.Api.Common;

/// <summary>
/// Whether this node should be taken out of the load balancer's pool. <c>/health</c> answers 503 while
/// draining, so the balancer stops sending new requests here while the ones in flight finish.
///
/// <para>Two triggers: the service is stopping (Windows service stop, update), or an operator created the
/// drain file (<c>Cluster:DrainFile</c>, default <c>drain.flag</c> beside the executable) ahead of a
/// rolling update. Deleting the file puts the node back.</para>
/// </summary>
public sealed class DrainState
{
    private readonly string _file;
    private volatile bool _stopping;

    public DrainState(IConfiguration config, IWebHostEnvironment env)
    {
        var file = config["Cluster:DrainFile"];
        _file = string.IsNullOrWhiteSpace(file) ? Path.Combine(env.ContentRootPath, "drain.flag")
            : Path.IsPathRooted(file) ? file : Path.Combine(env.ContentRootPath, file);
    }

    public bool IsDraining => _stopping || File.Exists(_file);

    public void MarkStopping() => _stopping = true;

    /// <summary>
    /// On stop: report draining, then hold the shutdown for <c>Cluster:DrainSeconds</c> (default 10) so
    /// the balancer's health check sees the 503 before Kestrel stops accepting connections. In-flight
    /// requests then get the host's shutdown timeout to complete.
    /// </summary>
    public static void Register(WebApplication app)
    {
        var drain = app.Services.GetRequiredService<DrainState>();
        var seconds = Math.Clamp(app.Configuration.GetValue("Cluster:DrainSeconds", 10), 0, 60);
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Drain");
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            drain.MarkStopping();
            if (seconds == 0) return;
            log.LogInformation("Stopping: reporting unhealthy for {Seconds}s before closing connections", seconds);
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
        });
    }
}
