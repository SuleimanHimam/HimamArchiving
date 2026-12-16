using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Domain.Common;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Archiving.Infrastructure.Services;

/// <summary>What the HR calendar brings: approved actions on their effective date, and the notice of an incomplete roster.
/// Looks every <c>HrDaily:IntervalSeconds</c> (default 300), so a day's work is done minutes after midnight in Hebron.</summary>
public sealed class HrDailyBackgroundService(
    IServiceScopeFactory scopeFactory,
    Archiving.Infrastructure.Cluster.IJobLease lease,
    IConfiguration config,
    ILogger<HrDailyBackgroundService> logger) : BackgroundService
{
    private DateOnly? _rostersChecked;
    /// <summary>The reason last logged for each action that is stuck, so that every look does not log it again.</summary>
    private readonly Dictionary<long, string> _logged = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(10, config.GetValue<int?>("HrDaily:IntervalSeconds") ?? 300));
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                if (!await lease.HoldAsync("hr-daily", stoppingToken)) continue;
                var today = HrCommon.TodayLocal();
                await ExecuteDueActionsAsync(today, stoppingToken);
                await RemindAwayAsync(stoppingToken);
                // Each month is reported once, so looking again the same day would only read.
                if (_rostersChecked != today) { await CheckRostersAsync(today, stoppingToken); _rostersChecked = today; }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "HR daily sweep failed"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ExecuteDueActionsAsync(DateOnly today, CancellationToken ct)
    {
        List<long> due;
        using (var scope = scopeFactory.CreateScope())
            due = await DueActions.ListAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), today, ct);
        foreach (var id in due)
        {
            using var scope = scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var effect = sp.GetServices<IApprovalEffect>().OfType<PersonnelActionEffectHandler>().Single();
            var error = await DueActions.RunAsync(sp.GetRequiredService<AppDbContext>(), effect, sp.GetRequiredService<IAuditWriter>(), id, ct);
            if (error is null)
            {
                _logged.Remove(id);
                logger.LogInformation("Personnel action {Id} reached its effective date and was processed", id);
                continue;
            }
            if (_logged.TryGetValue(id, out var last) && last == error.Message) continue;
            _logged[id] = error.Message;
            if (error is DomainException) logger.LogWarning("Personnel action {Id} could not take effect: {Reason}", id, error.Message);
            else logger.LogError(error, "Personnel action {Id} could not take effect", id);
        }
    }

    private async Task RemindAwayAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        await DepartureReminder.NotifyAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), DateTime.UtcNow, ct);
    }

    private async Task CheckRostersAsync(DateOnly today, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var reported = await RosterGaps.NotifyAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), today, ct);
        if (reported > 0) logger.LogInformation("Reported {Count} incomplete shift roster(s)", reported);
    }
}
