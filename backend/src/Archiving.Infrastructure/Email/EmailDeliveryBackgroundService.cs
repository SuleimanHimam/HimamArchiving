using Archiving.Infrastructure.Cluster;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Archiving.Infrastructure.Email;

/// <summary>Runs <see cref="EmailDispatcher"/> every <c>Email:IntervalSeconds</c>, on one node at a time.</summary>
public sealed class EmailDeliveryBackgroundService(
    IServiceScopeFactory scopeFactory,
    IJobLease lease,
    IOptionsMonitor<EmailOptions> options,
    ILogger<EmailDeliveryBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.CurrentValue.IntervalSeconds)));
        while (true)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
                if (!await lease.HoldAsync("email-delivery", stoppingToken)) continue;
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "E-mail sweep failed"); }
        }
    }
}
