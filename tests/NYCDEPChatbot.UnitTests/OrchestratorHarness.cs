using Microsoft.Extensions.Logging.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;
using NYCDEPChatbot.Tests.TestDoubles;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace NYCDEPChatbot.UnitTests;

/// <summary>Builds a ChatOrchestrator with real guardrail services and fake external dependencies.</summary>
internal sealed class OrchestratorHarness
{
    public FakeQueryAnalyzer Analyzer { get; } = new();
    public FakeRetriever Retriever { get; } = new();
    public FakeAnswerGenerator Generator { get; } = new();
    public InMemoryConversationStore Conversations { get; }
    public UrlPolicy UrlPolicy { get; } = new(MsOptions.Create(new KnowledgeSourceOptions()));
    public ChatOptions ChatOptions { get; } = new();

    public OrchestratorHarness()
    {
        Conversations = new InMemoryConversationStore(MsOptions.Create(ChatOptions));
        Retriever.Passages =
        [
            FakeRetriever.Passage("c1", "Drinking Water", "https://www.nyc.gov/site/dep/water/drinking-water.page",
                "New York City drinking water is world-renowned for its quality. More than 1 billion gallons are delivered daily."),
            FakeRetriever.Passage("c2", "How to Pay", "https://www.nyc.gov/site/dep/pay-my-bills/how-to-pay.page",
                "You can pay your water bill online, by phone, by mail, or in person.", reranker: 2.1),
        ];
    }

    public ChatOrchestrator Build() => new(
        Analyzer,
        Retriever,
        new EvidenceEvaluator(MsOptions.Create(ChatOptions), UrlPolicy),
        Generator,
        new CitationValidator(UrlPolicy),
        new HeuristicScopeGuard(),
        Conversations,
        MsOptions.Create(ChatOptions),
        NullLogger<ChatOrchestrator>.Instance);

    public Task<ChatResponse> AskAsync(string message, string? conversationId = null, string? preferredLanguage = null) =>
        Build().HandleAsync(
            new ChatRequest { Message = message, ConversationId = conversationId, PreferredLanguage = preferredLanguage },
            "test-correlation",
            TestContext.Current.CancellationToken);
}
