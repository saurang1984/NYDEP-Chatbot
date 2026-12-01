using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Ingestion.Crawling;

namespace NYCDEPChatbot.Ingestion.Pipeline;

/// <summary>
/// Ensures only one ingestion run at a time (protection against excessive crawling), tracks status,
/// and runs manual/scheduled refreshes in the background, tied to application shutdown.
/// </summary>
public sealed class IngestionCoordinator(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    TimeProvider timeProvider,
    ILogger<IngestionCoordinator> logger) : IIngestionCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IngestionRunReport? _current;
    private IngestionRunReport? _lastCompleted;

    public DateTimeOffset? NextScheduledRunUtc { get; set; }

    public IngestionRunReport? TryStart(string trigger)
    {
        if (!_gate.Wait(0))
        {
            return null;
        }

        var report = new IngestionRunReport { Trigger = trigger, StartedUtc = timeProvider.GetUtcNow() };
        _current = report;
        _ = Task.Run(() => ExecuteAsync(report, lifetime.ApplicationStopping));
        return report;
    }

    public async Task<IngestionRunReport> RunNowAsync(string trigger, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        var report = new IngestionRunReport { Trigger = trigger, StartedUtc = timeProvider.GetUtcNow() };
        _current = report;
        await ExecuteAsync(report, cancellationToken);
        return report;
    }

    public async Task<IngestionStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        long? count = null;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var writer = scope.ServiceProvider.GetRequiredService<ISearchIndexWriter>();
            count = await writer.GetDocumentCountAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Unable to read index document count.");
        }

        var current = _current;
        return new IngestionStatus(current is not null, current, _lastCompleted, count, NextScheduledRunUtc);
    }

    private async Task ExecuteAsync(IngestionRunReport report, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var pipeline = scope.ServiceProvider.GetRequiredService<IIngestionPipeline>();
            await pipeline.RunAsync(report, cancellationToken);
            report.State = report.Failed > 0 ? IngestionState.CompletedWithErrors : IngestionState.Succeeded;
        }
        catch (OperationCanceledException)
        {
            report.State = IngestionState.Cancelled;
        }
        catch (CrawlAbortedException ex)
        {
            report.State = IngestionState.Failed;
            report.FailureReason = ex.Message;
            logger.LogError("Ingestion {RunId} aborted: {Reason}", report.RunId, ex.Message);
        }
        catch (Exception ex)
        {
            report.State = IngestionState.Failed;
            report.FailureReason = $"{ex.GetType().Name}: {ex.Message}";
            logger.LogError(ex, "Ingestion {RunId} failed.", report.RunId);
        }
        finally
        {
            report.CompletedUtc = timeProvider.GetUtcNow();
            _lastCompleted = report;
            _current = null;
            _gate.Release();
            logger.LogInformation(
                "Ingestion {RunId} finished: state={State} pages={Pages} docs={Docs} added={Added} updated={Updated} unchanged={Unchanged} deleted={Deleted} failed={Failed} skipped={Skipped} robots={Robots}",
                report.RunId, report.State, report.PagesFetched, report.DocumentsFetched, report.Added, report.Updated,
                report.Unchanged, report.SourcesDeleted, report.Failed, report.Skipped, report.BlockedByRobots);
        }
    }
}
