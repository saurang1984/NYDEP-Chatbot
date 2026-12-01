using Azure.AI.Projects;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Infrastructure.Foundry;

/// <summary>
/// Verifies the Foundry project is reachable with the app's identity and the prompt agent exists.
/// Uses a metadata call only (no tokens are consumed). Results are cached briefly to keep probes cheap.
/// </summary>
public sealed class FoundryHealthProbe(AIProjectClient projectClient, IOptions<FoundryOptions> options, TimeProvider timeProvider) : IAiServiceHealthProbe
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);
    private readonly FoundryOptions _options = options.Value;
    private (AiServiceHealth Result, DateTimeOffset At)? _cached;

    public async Task<AiServiceHealth> CheckAsync(CancellationToken cancellationToken)
    {
        if (_cached is { } cached && timeProvider.GetUtcNow() - cached.At < CacheDuration)
        {
            return cached.Result;
        }

        AiServiceHealth result;
        if (_options.AnswerMode != AnswerMode.Agent)
        {
            result = new AiServiceHealth(true, "Chat Completions mode (agent not used)");
        }
        else
        {
            var agent = await projectClient.AgentAdministrationClient.GetAgentAsync(_options.AgentName, cancellationToken);
            result = new AiServiceHealth(true, $"Foundry agent '{agent.Value.Name}' reachable");
        }

        _cached = (result, timeProvider.GetUtcNow());
        return result;
    }
}
