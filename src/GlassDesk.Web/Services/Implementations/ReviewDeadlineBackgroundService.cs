using GlassDesk.Web.Services.Interfaces;

namespace GlassDesk.Web.Services.Implementations;

/// <summary>
/// Periodic hosted worker that safely closes expired 7-day citizen reviews
/// and flags overdue Acknowledgment/Resolution SLAs with idempotent escalation alerts.
/// </summary>
public class ReviewDeadlineBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ReviewDeadlineBackgroundService> _logger;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    public ReviewDeadlineBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<ReviewDeadlineBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunSweepAsync(stoppingToken);

        using var timer = new PeriodicTimer(PollInterval);
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunSweepAsync(stoppingToken);
        }
    }

    private async Task RunSweepAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var workflowService = scope.ServiceProvider.GetRequiredService<IComplaintWorkflowService>();
            var slaService = scope.ServiceProvider.GetRequiredService<ISlaService>();

            var closedCount = await workflowService.ProcessExpiredReviewsAsync(cancellationToken);
            if (closedCount > 0)
            {
                _logger.LogInformation(
                    "ReviewDeadlineBackgroundService automatically closed {Count} expired complaint review(s).",
                    closedCount);
            }

            var slaAlertsCount = await slaService.ProcessOverdueSlasAsync(cancellationToken);
            if (slaAlertsCount > 0)
            {
                _logger.LogInformation(
                    "ReviewDeadlineBackgroundService flagged {Count} newly overdue SLA period(s).",
                    slaAlertsCount);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal graceful shutdown
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while processing expired review deadlines or SLA overdue sweeps.");
        }
    }
}