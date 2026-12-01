using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;

namespace NYCDEPChatbot.Core;

public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddChatbotCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<KnowledgeSourceOptions>().Bind(configuration.GetSection(KnowledgeSourceOptions.SectionName));
        services.AddOptions<ChatOptions>().Bind(configuration.GetSection(ChatOptions.SectionName));
        services.AddOptions<ChunkingOptions>().Bind(configuration.GetSection(ChunkingOptions.SectionName));

        services.AddSingleton<UrlPolicy>();
        services.AddSingleton<IScopeGuard, HeuristicScopeGuard>();
        services.AddSingleton<IEvidenceEvaluator, EvidenceEvaluator>();
        services.AddSingleton<ICitationValidator, CitationValidator>();
        services.AddSingleton<ITextChunker, ParagraphTextChunker>();
        services.AddSingleton<IConversationStore, InMemoryConversationStore>();
        services.AddScoped<IChatOrchestrator, ChatOrchestrator>();
        return services;
    }
}
