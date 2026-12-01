namespace NYCDEPChatbot.Core.Options;

/// <summary>Defines the only approved knowledge source. Shared by the crawler and citation validator.</summary>
public sealed class KnowledgeSourceOptions
{
    public const string SectionName = "KnowledgeSource";

    public string StartUrl { get; set; } = "https://www.nyc.gov/site/dep/index.page";

    /// <summary>Hosts considered the same site. Aliases are rewritten to <see cref="CanonicalHost"/>.</summary>
    public List<string> AllowedHosts { get; set; } = ["www.nyc.gov", "nyc.gov", "www1.nyc.gov"];

    public string CanonicalHost { get; set; } = "www.nyc.gov";

    /// <summary>Path prefixes for approved DEP HTML pages.</summary>
    public List<string> AllowedPagePathPrefixes { get; set; } = ["/site/dep/", "/html/dep/"];

    /// <summary>
    /// Document allowlist: downloadable documents outside the page prefixes that may be ingested
    /// only when linked from an approved DEP page.
    /// </summary>
    public List<string> AllowedDocumentPathPrefixes { get; set; } = ["/assets/dep/"];

    /// <summary>Short links that redirect into the approved section. The final URL is re-validated.</summary>
    public List<string> RedirectPathPrefixes { get; set; } = ["/dep/", "/assets/dep/redirects/"];

    /// <summary>Path substrings that are never crawled or cited (case-insensitive).</summary>
    public List<string> ExcludedPathPatterns { get; set; } = ["/site/dep/printer-friendly", "/html/misc/"];

    public List<string> AllowedDocumentExtensions { get; set; } = [".pdf"];
}

public sealed class ChatOptions
{
    public const string SectionName = "Chat";

    public int MaxMessageLength { get; set; } = 1000;
    public int MaxHistoryTurns { get; set; } = 6;
    public int MaxHistoryCharactersPerTurn { get; set; } = 1200;
    public TimeSpan ConversationIdleTimeout { get; set; } = TimeSpan.FromMinutes(30);
    public int MaxConversations { get; set; } = 5000;

    /// <summary>Number of passages requested from Azure AI Search.</summary>
    public int RetrievalTopK { get; set; } = 8;

    /// <summary>Maximum passages forwarded to the agent after evidence filtering.</summary>
    public int MaxPassagesForAnswer { get; set; } = 6;

    /// <summary>
    /// Minimum semantic reranker score (0-4). Passages below it are not considered evidence.
    /// Only applied when semantic ranking returned scores.
    /// </summary>
    public double MinRerankerScore { get; set; } = 1.2;

    /// <summary>Minimum hybrid (RRF) score when semantic ranking is unavailable.</summary>
    public double MinHybridScore { get; set; } = 0.0;

    /// <summary>When false (default) user messages are never written to logs.</summary>
    public bool LogUserMessages { get; set; }
}

public sealed class SearchOptions
{
    public const string SectionName = "Search";

    public string Endpoint { get; set; } = string.Empty;
    public string IndexName { get; set; } = "nycdep-content";
    public string SemanticConfigurationName { get; set; } = "nycdep-semantic";
    public bool UseSemanticRanker { get; set; } = true;
    public string VectorProfileName { get; set; } = "nycdep-vector-profile";

    /// <summary>Optional integrated vectorizer settings so portal / Foundry IQ queries can vectorize text.</summary>
    public string? VectorizerResourceUri { get; set; }
}

public enum AnswerMode
{
    /// <summary>Foundry Agent Service prompt agent invoked through the Responses API (default).</summary>
    Agent,

    /// <summary>Stable fallback: direct Chat Completions call to the same model deployment and instructions.</summary>
    ChatCompletions,
}

public sealed class FoundryOptions
{
    public const string SectionName = "Foundry";

    /// <summary>Foundry project endpoint, e.g. https://&lt;account&gt;.services.ai.azure.com/api/projects/&lt;project&gt;.</summary>
    public string ProjectEndpoint { get; set; } = string.Empty;

    /// <summary>Azure OpenAI v1 endpoint of the Foundry resource, e.g. https://&lt;account&gt;.openai.azure.com/openai/v1/.</summary>
    public string OpenAIEndpoint { get; set; } = string.Empty;

    public string ChatDeployment { get; set; } = "gpt-4.1-mini";
    public string EmbeddingDeployment { get; set; } = "text-embedding-3-small";
    public string EmbeddingModelName { get; set; } = "text-embedding-3-small";
    public int EmbeddingDimensions { get; set; } = 1536;

    public string AgentName { get; set; } = "nycdep-ai-assistant";

    /// <summary>Pinned agent version. Empty uses the latest version.</summary>
    public string? AgentVersion { get; set; }

    public AnswerMode AnswerMode { get; set; } = AnswerMode.Agent;

    /// <summary>When true the API creates/updates the prompt agent at startup if the instructions changed.</summary>
    public bool ProvisionAgentOnStartup { get; set; } = true;

    /// <summary>Client id of a user-assigned managed identity; empty uses the default credential chain.</summary>
    public string? ManagedIdentityClientId { get; set; }

    public float Temperature { get; set; } = 0.1f;
}

public sealed class CrawlerOptions
{
    public const string SectionName = "Crawler";

    public int MaxDepth { get; set; } = 4;
    public int MaxPages { get; set; } = 600;
    public int MaxDocuments { get; set; } = 150;
    public int RequestDelayMilliseconds { get; set; } = 750;
    public int RequestTimeoutSeconds { get; set; } = 30;
    public int MaxRetries { get; set; } = 3;
    public long MaxHtmlBytes { get; set; } = 3 * 1024 * 1024;
    public long MaxDocumentBytes { get; set; } = 15 * 1024 * 1024;
    public int MaxPdfPages { get; set; } = 80;
    public int MaxConsecutiveFailures { get; set; } = 25;
    public bool IncludeDocuments { get; set; } = true;
    public bool RespectRobotsTxt { get; set; } = true;
    public string UserAgent { get; set; } = "NYCDEP-AI-Assistant-Crawler/1.0 (informational demo; respects robots.txt)";
}

public sealed class ChunkingOptions
{
    public const string SectionName = "Chunking";

    public int TargetChunkCharacters { get; set; } = 1400;
    public int MaxChunkCharacters { get; set; } = 2000;
    public int OverlapCharacters { get; set; } = 200;
    public int MinChunkCharacters { get; set; } = 40;
}

public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    public bool ScheduleEnabled { get; set; } = true;
    public TimeSpan ScheduleInterval { get; set; } = TimeSpan.FromDays(7);
    public bool RunOnStartupWhenIndexEmpty { get; set; } = true;
    public TimeSpan StartupDelay { get; set; } = TimeSpan.FromSeconds(30);
    public int EmbeddingBatchSize { get; set; } = 16;

    /// <summary>
    /// Deletion safety: if a crawl sees fewer than this fraction of previously indexed sources,
    /// removal of unseen content is skipped to protect against partial outages.
    /// </summary>
    public double MinSeenRatioForDeletion { get; set; } = 0.6;
}
