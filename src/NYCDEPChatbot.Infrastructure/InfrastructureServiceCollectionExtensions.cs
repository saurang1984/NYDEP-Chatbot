using System.ClientModel.Primitives;
using System.Text.Json;
using Azure.AI.Projects;
using Azure.Core;
using Azure.Core.Serialization;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Infrastructure.Foundry;
using NYCDEPChatbot.Infrastructure.Search;
using OpenAI;
using AppSearchOptions = NYCDEPChatbot.Core.Options.SearchOptions;

namespace NYCDEPChatbot.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    private const string CognitiveServicesScope = "https://cognitiveservices.azure.com/.default";

    public static IServiceCollection AddChatbotInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FoundryOptions>().Bind(configuration.GetSection(FoundryOptions.SectionName));
        services.AddOptions<AppSearchOptions>().Bind(configuration.GetSection(AppSearchOptions.SectionName));

        services.AddSingleton<TokenCredential>(sp => AzureCredentialFactory.Create(sp.GetRequiredService<IOptions<FoundryOptions>>().Value));

        // Azure AI Search (Entra ID / RBAC only).
        services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AppSearchOptions>>().Value;
            return new SearchIndexClient(RequireUri(o.Endpoint, "Search:Endpoint"), sp.GetRequiredService<TokenCredential>(), SearchClientOptionsFactory());
        });
        services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AppSearchOptions>>().Value;
            return new SearchClient(RequireUri(o.Endpoint, "Search:Endpoint"), o.IndexName, sp.GetRequiredService<TokenCredential>(), SearchClientOptionsFactory());
        });

        // Foundry resource OpenAI v1 endpoint (embeddings + classifier), keyless.
        services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<FoundryOptions>>().Value;
            var policy = new BearerTokenPolicy(sp.GetRequiredService<TokenCredential>(), CognitiveServicesScope);
            return new OpenAIClient(policy, new OpenAIClientOptions { Endpoint = RequireUri(o.OpenAIEndpoint, "Foundry:OpenAIEndpoint") });
        });

        // Foundry project (Agent Service).
        services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<FoundryOptions>>().Value;
            return new AIProjectClient(RequireUri(o.ProjectEndpoint, "Foundry:ProjectEndpoint"), sp.GetRequiredService<TokenCredential>());
        });

        services.AddSingleton<IEmbeddingGenerator, OpenAIEmbeddingGenerator>();
        services.AddSingleton<IQueryAnalyzer, OpenAIQueryAnalyzer>();
        services.AddSingleton<ISearchIndexManager, AzureSearchIndexManager>();
        services.AddSingleton<ISearchIndexWriter, AzureSearchIndexWriter>();
        services.AddSingleton<IKnowledgeRetriever, AzureSearchRetriever>();
        services.AddSingleton<IAgentProvisioner, FoundryAgentProvisioner>();
        services.AddSingleton<IAiServiceHealthProbe, FoundryHealthProbe>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<FoundryAgentAnswerGenerator>();
        services.AddSingleton<ChatCompletionsAnswerGenerator>();
        services.AddSingleton<IAnswerGenerator>(sp =>
            sp.GetRequiredService<IOptions<FoundryOptions>>().Value.AnswerMode == AnswerMode.ChatCompletions
                ? sp.GetRequiredService<ChatCompletionsAnswerGenerator>()
                : sp.GetRequiredService<FoundryAgentAnswerGenerator>());

        return services;
    }

    private static SearchClientOptions SearchClientOptionsFactory() => new()
    {
        Serializer = new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)),
    };

    private static Uri RequireUri(string? value, string setting) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? uri
            : throw new InvalidOperationException($"Configuration value '{setting}' is missing or not an absolute URI.");
}
