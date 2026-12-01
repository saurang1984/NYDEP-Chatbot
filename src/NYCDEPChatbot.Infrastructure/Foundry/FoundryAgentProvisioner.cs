using System.ClientModel;
using Azure.AI.Projects;
using Azure.AI.Projects.Agents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;
using OpenAI.Responses;

namespace NYCDEPChatbot.Infrastructure.Foundry;

/// <summary>
/// Creates the Foundry prompt agent (DeclarativeAgentDefinition) or a new version of it when the model,
/// instructions, or output schema change. Idempotent: matches existing versions by a fingerprint in metadata.
/// </summary>
public sealed class FoundryAgentProvisioner(
    AIProjectClient projectClient,
    IOptions<FoundryOptions> options,
    ILogger<FoundryAgentProvisioner> logger) : IAgentProvisioner
{
    private const string FingerprintKey = "instructions_fingerprint";
    private readonly FoundryOptions _options = options.Value;

    public async Task<string> EnsureAgentAsync(CancellationToken cancellationToken)
    {
        var admin = projectClient.AgentAdministrationClient;
        var fingerprint = AgentInstructions.Fingerprint(_options.ChatDeployment);

        try
        {
            await foreach (var version in admin.GetAgentVersionsAsync(_options.AgentName, cancellationToken: cancellationToken))
            {
                if (version.Metadata.TryGetValue(FingerprintKey, out var existing) && existing == fingerprint)
                {
                    logger.LogInformation("Foundry agent {Agent} version {Version} is current.", version.Name, version.Version);
                    return version.Version;
                }
            }
        }
        catch (ClientResultException ex) when (ex.Status == 404)
        {
            logger.LogInformation("Foundry agent {Agent} does not exist yet; creating it.", _options.AgentName);
        }

        var definition = new DeclarativeAgentDefinition(_options.ChatDeployment)
        {
            Instructions = AgentInstructions.Text,
            Temperature = _options.Temperature,
            TextOptions = new ResponseTextOptions
            {
                TextFormat = ResponseTextFormat.CreateJsonSchemaFormat(
                    AgentInstructions.ResponseSchemaName,
                    BinaryData.FromString(AgentInstructions.ResponseJsonSchema),
                    "Grounded NYC DEP answer with cited source ids",
                    jsonSchemaIsStrict: true),
            },
        };

        var creation = new ProjectsAgentVersionCreationOptions(definition)
        {
            Description = "NYC DEP AI Assistant - answers only from approved NYC DEP website content supplied by the backend.",
        };
        creation.Metadata[FingerprintKey] = fingerprint;

        var created = await admin.CreateAgentVersionAsync(_options.AgentName, creation, foundryFeatures: null, cancellationToken);
        logger.LogInformation("Created Foundry agent {Agent} version {Version}.", created.Value.Name, created.Value.Version);
        return created.Value.Version;
    }
}
