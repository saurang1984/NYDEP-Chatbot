using NYCDEPChatbot.Core.Models;

namespace NYCDEPChatbot.Core.Abstractions;

/// <summary>Discovers and downloads approved NYC DEP pages and documents.</summary>
public interface IWebsiteCrawler
{
    IAsyncEnumerable<CrawledResource> CrawlAsync(IngestionRunReport report, CancellationToken cancellationToken);
}

/// <summary>Extracts meaningful text (no navigation/boilerplate) from a crawled resource.</summary>
public interface IContentExtractor
{
    bool CanExtract(ContentKind kind);
    ExtractedDocument Extract(CrawledResource resource);
}

/// <summary>Turns an extracted document into semantically meaningful passages.</summary>
public interface ITextChunker
{
    IReadOnlyList<ContentChunk> Chunk(ExtractedDocument document, string contentHash, DateTimeOffset crawledUtc);
}

public interface IEmbeddingGenerator
{
    Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken);
}

/// <summary>Creates and updates the dedicated approved-content search index.</summary>
public interface ISearchIndexManager
{
    Task EnsureIndexAsync(CancellationToken cancellationToken);
}

/// <summary>Writes chunks to the approved index and reports existing state for incremental updates.</summary>
public interface ISearchIndexWriter
{
    Task<IReadOnlyDictionary<string, IndexedSourceState>> GetIndexedSourcesAsync(CancellationToken cancellationToken);
    Task UpsertChunksAsync(IReadOnlyList<ContentChunk> chunks, CancellationToken cancellationToken);
    Task DeleteChunksAsync(IReadOnlyCollection<string> chunkIds, CancellationToken cancellationToken);
    Task<long> GetDocumentCountAsync(CancellationToken cancellationToken);
}

/// <summary>Hybrid (keyword + vector, semantically re-ranked) retrieval over the approved index only.</summary>
public interface IKnowledgeRetriever
{
    Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(string query, int top, CancellationToken cancellationToken);
}

/// <summary>Detects language, classifies topic scope, and rewrites the query before retrieval.</summary>
public interface IQueryAnalyzer
{
    Task<QueryAnalysis> AnalyzeAsync(string message, IReadOnlyList<ConversationTurn> history, CancellationToken cancellationToken);
}

/// <summary>Foundry agent integration: produces a grounded draft answer from supplied evidence.</summary>
public interface IAnswerGenerator
{
    Task<AnswerDraft> GenerateAsync(AnswerGenerationRequest request, CancellationToken cancellationToken);
}

/// <summary>Creates or updates the Foundry prompt agent definition.</summary>
public interface IAgentProvisioner
{
    Task<string> EnsureAgentAsync(CancellationToken cancellationToken);
}

/// <summary>Cheap, token-free reachability check of the Foundry answer path (used by health checks and uptime alerts).</summary>
public interface IAiServiceHealthProbe
{
    Task<AiServiceHealth> CheckAsync(CancellationToken cancellationToken);
}

public sealed record AiServiceHealth(bool IsHealthy, string Description);

public interface IEvidenceEvaluator
{
    EvidenceAssessment Evaluate(IReadOnlyList<RetrievedPassage> passages);
}

public sealed record EvidenceAssessment(bool IsSufficient, IReadOnlyList<RetrievedPassage> SupportingPassages, string Reason);

public interface ICitationValidator
{
    CitationValidationResult Validate(AnswerDraft draft, IReadOnlyList<SourcePassage> sources);
}

public sealed record CitationValidationResult(
    IReadOnlyList<Citation> Citations,
    string SanitizedAnswer,
    IReadOnlyList<string> RejectedSourceIds,
    int RemovedUrlCount);

/// <summary>Deterministic pre-classification layer that does not depend on the model.</summary>
public interface IScopeGuard
{
    ScopeSignals Inspect(string message);
}

public sealed record ScopeSignals(bool PromptInjectionSuspected, int DepKeywordHits, bool OutOfScopeKeywordHit);

public interface IConversationStore
{
    string Create();
    bool Exists(string conversationId);
    IReadOnlyList<ConversationTurn> GetHistory(string conversationId);
    void Append(string conversationId, ConversationTurn userTurn, ConversationTurn assistantTurn);
}

public interface IChatOrchestrator
{
    Task<ChatResponse> HandleAsync(ChatRequest request, string correlationId, CancellationToken cancellationToken);
}

public interface IIngestionPipeline
{
    Task RunAsync(IngestionRunReport report, CancellationToken cancellationToken);
}

public interface IIngestionCoordinator
{
    /// <summary>Starts a background run. Returns null when a run is already in progress.</summary>
    IngestionRunReport? TryStart(string trigger);

    Task<IngestionRunReport> RunNowAsync(string trigger, CancellationToken cancellationToken);

    Task<IngestionStatus> GetStatusAsync(CancellationToken cancellationToken);

    DateTimeOffset? NextScheduledRunUtc { get; set; }
}
