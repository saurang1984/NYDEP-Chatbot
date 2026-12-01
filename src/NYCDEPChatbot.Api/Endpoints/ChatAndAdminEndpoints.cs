using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;
using NYCDEPChatbot.Api.Infrastructure;

namespace NYCDEPChatbot.Api.Endpoints;

public static class ChatEndpoints
{
    public const long MaxRequestBodyBytes = 16 * 1024;

    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/chat")
            .RequireRateLimiting(RateLimitingExtensions.ChatPolicy)
            .WithTags("Chat");

        group.MapPost("/", HandleChatAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxRequestBodyBytes));

        group.MapPost("/new", (IConversationStore store) => TypedResults.Ok(new NewConversationResponse(store.Create())));

        return app;
    }

    internal static async Task<Results<Ok<ChatResponse>, ValidationProblem>> HandleChatAsync(
        ChatRequest? request,
        IChatOrchestrator orchestrator,
        IOptions<ChatOptions> options,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var errors = ChatRequestValidator.Validate(request, options.Value);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var correlationId = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
        http.Response.Headers["X-Correlation-Id"] = correlationId;
        var response = await orchestrator.HandleAsync(request!, correlationId, cancellationToken);
        return TypedResults.Ok(response);
    }
}

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin")
            .RequireAuthorization(AuthenticationExtensions.AdminPolicy)
            .WithTags("Admin");

        group.MapGet("/ingestion/status", async (IIngestionCoordinator coordinator, CancellationToken ct) =>
            TypedResults.Ok(await coordinator.GetStatusAsync(ct)));

        group.MapPost("/ingestion/refresh", Results<Accepted<IngestionRunReport>, Conflict<ApiError>> (IIngestionCoordinator coordinator, ILoggerFactory loggers, HttpContext http) =>
        {
            var report = coordinator.TryStart("manual");
            if (report is null)
            {
                return TypedResults.Conflict(new ApiError("ingestion-running", "An ingestion run is already in progress."));
            }

            loggers.CreateLogger("Admin").LogInformation("Manual ingestion {RunId} triggered by {User}.", report.RunId, http.User.Identity?.Name ?? "unknown");
            return TypedResults.Accepted("/api/admin/ingestion/status", report);
        });

        group.MapPost("/agent/provision", async (IAgentProvisioner provisioner, CancellationToken ct) =>
            TypedResults.Ok(new { agentVersion = await provisioner.EnsureAgentAsync(ct) }));

        return app;
    }
}
