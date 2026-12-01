using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NYCDEPChatbot.Core.Abstractions;

namespace NYCDEPChatbot.Api.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";

        app.MapHealthChecks("/api/health", new HealthCheckOptions
        {
            // Degraded (e.g. empty index) still returns 200 so platform probes do not recycle the app during initial ingestion.
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
            ResponseWriter = async (context, report) =>
            {
                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, new
                {
                    status = report.Status.ToString(),
                    version,
                    timestampUtc = DateTimeOffset.UtcNow,
                    checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString(), description = e.Value.Description }),
                }, JsonSerializerOptions.Web);
            },
        }).DisableRateLimiting();

        // Liveness/readiness for the container platform: process is up and serving HTTP.
        // Dependencies are deliberately excluded so a brief Search/Foundry outage never restarts the app.
        app.MapHealthChecks("/api/health/live", new HealthCheckOptions { Predicate = _ => false }).DisableRateLimiting();

        return app;
    }
}

/// <summary>Reports whether the Foundry agent (AI answer path) is reachable. Never exposes exception details.</summary>
public sealed class AiServiceHealthCheck(IAiServiceHealthProbe probe, ILogger<AiServiceHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var result = await probe.CheckAsync(cts.Token);
            return result.IsHealthy ? HealthCheckResult.Healthy(result.Description) : HealthCheckResult.Unhealthy(result.Description);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Foundry health check failed.");
            return HealthCheckResult.Unhealthy("Foundry agent unreachable");
        }
    }
}

/// <summary>Reports whether the approved-content index is reachable and populated. Never exposes exception details.</summary>
public sealed class SearchIndexHealthCheck(ISearchIndexWriter indexWriter, ILogger<SearchIndexHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var count = await indexWriter.GetDocumentCountAsync(cts.Token);
            return count > 0
                ? HealthCheckResult.Healthy($"{count} indexed chunks")
                : HealthCheckResult.Degraded("Index is empty (initial ingestion pending)");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Search health check failed.");
            return HealthCheckResult.Unhealthy("Search index unreachable");
        }
    }
}
