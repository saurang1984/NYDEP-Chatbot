using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Ingestion.Pipeline;

/// <summary>
/// Configurable scheduled refresh. Also performs the initial full ingestion when the index is empty.
/// Hosted inside the API (App Service with Always On), so no extra compute is needed for a demo.
/// </summary>
public sealed class ScheduledIngestionService(
    IIngestionCoordinator coordinator,
    IServiceScopeFactory scopeFactory,
    IOptions<IngestionOptions> options,
    TimeProvider timeProvider,
    ILogger<ScheduledIngestionService> logger) : BackgroundService
{
    private readonly IngestionOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.ScheduleEnabled && !_options.RunOnStartupWhenIndexEmpty)
        {
            logger.LogInformation("Scheduled ingestion disabled.");
            return;
        }

        try
        {
            await Task.Delay(_options.StartupDelay, timeProvider, stoppingToken);

            if (_options.RunOnStartupWhenIndexEmpty && await IndexIsEmptyAsync(stoppingToken))
            {
                logger.LogInformation("Approved-content index is empty; starting initial full ingestion.");
                coordinator.TryStart("initial");
            }

            if (!_options.ScheduleEnabled)
            {
                return;
            }

            using var timer = new PeriodicTimer(_options.ScheduleInterval, timeProvider);
            coordinator.NextScheduledRunUtc = timeProvider.GetUtcNow() + _options.ScheduleInterval;
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                coordinator.NextScheduledRunUtc = timeProvider.GetUtcNow() + _options.ScheduleInterval;
                if (coordinator.TryStart("scheduled") is null)
                {
                    logger.LogInformation("Scheduled ingestion skipped: a run is already in progress.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task<bool> IndexIsEmptyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var writer = scope.ServiceProvider.GetRequiredService<ISearchIndexWriter>();
            return await writer.GetDocumentCountAsync(cancellationToken) == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not determine index size; assuming the index needs initial ingestion.");
            return true;
        }
    }
}
