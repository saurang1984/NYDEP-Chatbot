using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Api.Infrastructure;

/// <summary>Returns a generic error with a correlation id; never leaks exception details to clients.</summary>
public sealed class SafeExceptionHandler(ILogger<SafeExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var correlationId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        if (exception is BadHttpRequestException bad)
        {
            httpContext.Response.StatusCode = bad.StatusCode;
            await httpContext.Response.WriteAsJsonAsync(new ApiError("bad-request", "The request could not be processed.", correlationId), cancellationToken);
            return true;
        }

        logger.LogError(exception, "Unhandled exception {CorrelationId}", correlationId);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(new ApiError("server-error", "An unexpected error occurred.", correlationId), cancellationToken);
        return true;
    }
}

/// <summary>Background start-up work: ensure the search index exists and the Foundry agent is provisioned.</summary>
public sealed class StartupInitializer(
    ISearchIndexManager indexManager,
    IAgentProvisioner agentProvisioner,
    IOptions<FoundryOptions> foundry,
    ILogger<StartupInitializer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await indexManager.EnsureIndexAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Unable to create or update the search index at startup.");
        }

        if (foundry.Value.ProvisionAgentOnStartup && foundry.Value.AnswerMode == AnswerMode.Agent)
        {
            try
            {
                await agentProvisioner.EnsureAgentAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Unable to provision the Foundry agent at startup.");
            }
        }
    }
}

/// <summary>Command-line maintenance commands: ingest | ensure-index | provision-agent.</summary>
public static class CliCommands
{
    private static readonly string[] Known = ["ingest", "ensure-index", "provision-agent"];

    public static string? Parse(string[] args) =>
        args.FirstOrDefault(a => Known.Contains(a, StringComparer.OrdinalIgnoreCase))?.ToLowerInvariant();

    public static async Task<int> RunAsync(WebApplication app, string command)
    {
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Cli");
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        try
        {
            switch (command)
            {
                case "ensure-index":
                    await sp.GetRequiredService<ISearchIndexManager>().EnsureIndexAsync(cts.Token);
                    logger.LogInformation("Index ensured.");
                    return 0;

                case "provision-agent":
                    var version = await sp.GetRequiredService<IAgentProvisioner>().EnsureAgentAsync(cts.Token);
                    logger.LogInformation("Agent ready (version {Version}).", version);
                    return 0;

                case "ingest":
                    var report = await sp.GetRequiredService<IIngestionCoordinator>().RunNowAsync("cli", cts.Token);
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }));
                    return report.State is IngestionState.Succeeded or IngestionState.CompletedWithErrors ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Command {Command} failed.", command);
            return 1;
        }

        return 2;
    }
}
