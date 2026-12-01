using Azure.AI.Extensions.OpenAI;
using Azure.AI.Projects;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Responses;

namespace NYCDEPChatbot.Infrastructure.Foundry;

/// <summary>
/// Invokes the Foundry Agent Service prompt agent (by agent reference) through the project Responses API.
/// The agent has no tools; evidence is supplied by the backend from the approved index only.
/// Responses are not stored server-side (store=false) to avoid retaining user data.
/// </summary>
public sealed class FoundryAgentAnswerGenerator(AIProjectClient projectClient, IOptions<FoundryOptions> options) : IAnswerGenerator
{
    private readonly ProjectResponsesClient _responses = projectClient.ProjectOpenAIClient.GetProjectResponsesClientForAgent(
        new AgentReference(options.Value.AgentName, string.IsNullOrWhiteSpace(options.Value.AgentVersion) ? null : options.Value.AgentVersion),
        null);

    public async Task<AnswerDraft> GenerateAsync(AnswerGenerationRequest request, CancellationToken cancellationToken)
    {
        var createOptions = new CreateResponseOptions
        {
            StoredOutputEnabled = false,
        };
        createOptions.InputItems.Add(ResponseItem.CreateUserMessageItem(GroundingPrompt.Build(request)));

        var result = await _responses.CreateResponseAsync(createOptions, cancellationToken);
        return GroundingPrompt.Parse(result.Value.GetOutputText());
    }
}

/// <summary>
/// Stable (GA) fallback: Chat Completions against the same deployment with the same instructions and JSON schema.
/// Select with Foundry:AnswerMode = ChatCompletions.
/// </summary>
public sealed class ChatCompletionsAnswerGenerator(OpenAIClient client, IOptions<FoundryOptions> options) : IAnswerGenerator
{
    private readonly ChatClient _chat = client.GetChatClient(options.Value.ChatDeployment);
    private readonly float _temperature = options.Value.Temperature;

    public async Task<AnswerDraft> GenerateAsync(AnswerGenerationRequest request, CancellationToken cancellationToken)
    {
        var completion = await _chat.CompleteChatAsync(
            [new SystemChatMessage(AgentInstructions.Text), new UserChatMessage(GroundingPrompt.Build(request))],
            new ChatCompletionOptions
            {
                Temperature = _temperature,
                MaxOutputTokenCount = 1200,
                ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                    AgentInstructions.ResponseSchemaName,
                    BinaryData.FromString(AgentInstructions.ResponseJsonSchema),
                    jsonSchemaIsStrict: true),
            },
            cancellationToken);

        return GroundingPrompt.Parse(completion.Value.Content.FirstOrDefault()?.Text);
    }
}
