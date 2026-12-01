using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Localization;
using NYCDEPChatbot.Core.Models;

namespace NYCDEPChatbot.Tests.TestDoubles;

/// <summary>Deterministic stand-in for the model-based analyzer.</summary>
public sealed class FakeQueryAnalyzer : IQueryAnalyzer
{
    public Func<string, IReadOnlyList<ConversationTurn>, QueryAnalysis>? Handler { get; set; }
    public Exception? Throw { get; set; }
    public List<(string Message, IReadOnlyList<ConversationTurn> History)> Calls { get; } = [];

    public Task<QueryAnalysis> AnalyzeAsync(string message, IReadOnlyList<ConversationTurn> history, CancellationToken cancellationToken)
    {
        Calls.Add((message, history));
        if (Throw is not null)
        {
            throw Throw;
        }

        return Task.FromResult(Handler?.Invoke(message, history) ?? InScope("en", message));
    }

    public static QueryAnalysis InScope(string language, string query, bool injection = false) => new()
    {
        DetectedLanguageCode = language,
        ResponseLanguageCode = language,
        ResponseLanguageName = LanguageInfo.DisplayName(language),
        Scope = QueryScope.InScope,
        SearchQuery = query,
        PromptInjectionDetected = injection,
    };

    public static QueryAnalysis OutOfScope(string language, bool injection = false) => new()
    {
        DetectedLanguageCode = language,
        ResponseLanguageCode = language,
        ResponseLanguageName = LanguageInfo.DisplayName(language),
        Scope = QueryScope.OutOfScope,
        SearchQuery = string.Empty,
        PromptInjectionDetected = injection,
    };
}

public sealed class FakeRetriever : IKnowledgeRetriever
{
    public List<RetrievedPassage> Passages { get; set; } = [];
    public Exception? Throw { get; set; }
    public List<string> Queries { get; } = [];

    public Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(string query, int top, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        if (Throw is not null)
        {
            throw Throw;
        }

        return Task.FromResult<IReadOnlyList<RetrievedPassage>>(Passages.Take(top).ToList());
    }

    public static RetrievedPassage Passage(string id, string title, string url, string content, double reranker = 2.5, double score = 0.03) =>
        new(id, title, content, url, "Water", score, reranker);
}

public sealed class FakeAnswerGenerator : IAnswerGenerator
{
    public Func<AnswerGenerationRequest, AnswerDraft>? Handler { get; set; }
    public Exception? Throw { get; set; }
    public List<AnswerGenerationRequest> Requests { get; } = [];

    public Task<AnswerDraft> GenerateAsync(AnswerGenerationRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (Throw is not null)
        {
            throw Throw;
        }

        return Task.FromResult(Handler?.Invoke(request)
            ?? new AnswerDraft(DraftStatus.Answered, $"[{request.ResponseLanguageCode}] Grounded answer.", [request.Sources[0].SourceId]));
    }
}

public sealed class FakeEmbeddingGenerator : IEmbeddingGenerator
{
    public int Calls { get; private set; }
    public int Inputs { get; private set; }

    public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken)
    {
        Calls++;
        Inputs += inputs.Count;
        return Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(inputs.Select(_ => new ReadOnlyMemory<float>(new float[8])).ToList());
    }
}

public sealed class FakeIndexManager : ISearchIndexManager
{
    public int Calls { get; private set; }

    public Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return Task.CompletedTask;
    }
}

/// <summary>In-memory approved index.</summary>
public sealed class FakeIndexWriter : ISearchIndexWriter
{
    public ConcurrentDictionary<string, ContentChunk> Chunks { get; } = new();
    public Exception? Throw { get; set; }
    public long? CountOverride { get; set; }

    public Task<IReadOnlyDictionary<string, IndexedSourceState>> GetIndexedSourcesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, IndexedSourceState> map = Chunks.Values
            .GroupBy(c => c.CanonicalUrl, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new IndexedSourceState(g.Key, g.First().ContentHash, g.Select(c => c.Id).ToList()), StringComparer.OrdinalIgnoreCase);
        return Task.FromResult(map);
    }

    public Task UpsertChunksAsync(IReadOnlyList<ContentChunk> chunks, CancellationToken cancellationToken)
    {
        foreach (var c in chunks)
        {
            Chunks[c.Id] = c;
        }

        return Task.CompletedTask;
    }

    public Task DeleteChunksAsync(IReadOnlyCollection<string> chunkIds, CancellationToken cancellationToken)
    {
        foreach (var id in chunkIds)
        {
            Chunks.TryRemove(id, out _);
        }

        return Task.CompletedTask;
    }

    public Task<long> GetDocumentCountAsync(CancellationToken cancellationToken) =>
        Throw is not null ? Task.FromException<long>(Throw) : Task.FromResult(CountOverride ?? Chunks.Count);
}

public sealed class FakeAgentProvisioner : IAgentProvisioner
{
    public int Calls { get; private set; }

    public Task<string> EnsureAgentAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult("1");
    }
}

public sealed class FakeAiHealthProbe : IAiServiceHealthProbe
{
    public Exception? Throw { get; set; }

    public Task<AiServiceHealth> CheckAsync(CancellationToken cancellationToken) =>
        Throw is not null ? Task.FromException<AiServiceHealth>(Throw) : Task.FromResult(new AiServiceHealth(true, "fake agent reachable"));
}

/// <summary>Crawler that yields a fixed set of resources and can simulate failures.</summary>
public sealed class FakeCrawler : IWebsiteCrawler
{
    public List<CrawledResource> Resources { get; set; } = [];
    public List<string> FailedUrls { get; set; } = [];
    public Exception? ThrowAfterYield { get; set; }
    public TaskCompletionSource? Gate { get; set; }

    public async IAsyncEnumerable<CrawledResource> CrawlAsync(IngestionRunReport report, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        foreach (var url in FailedUrls)
        {
            report.Failed++;
            report.FailedCanonicalUrls.Add(url);
        }

        foreach (var r in Resources)
        {
            report.PagesFetched++;
            yield return r;
        }

        if (ThrowAfterYield is not null)
        {
            throw ThrowAfterYield;
        }
    }

    public static CrawledResource Html(string url, string body, string title = "Test Page") => new()
    {
        RequestedUrl = new Uri(url),
        FinalUrl = new Uri(url),
        CanonicalUrl = url.ToLowerInvariant(),
        Kind = ContentKind.Html,
        Content = System.Text.Encoding.UTF8.GetBytes(
            $"<html><head><title>{title} - DEP</title></head><body><div class=\"main\"><div class=\"content-container\"><div class=\"span9\"><h1>{title}</h1>{body}</div></div></div></body></html>"),
        MediaType = "text/html",
    };
}
