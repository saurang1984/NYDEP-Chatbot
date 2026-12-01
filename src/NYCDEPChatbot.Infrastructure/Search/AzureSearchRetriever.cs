using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using F = NYCDEPChatbot.Infrastructure.Search.SearchChunkDocument.Fields;
using AppSearchOptions = NYCDEPChatbot.Core.Options.SearchOptions;

namespace NYCDEPChatbot.Infrastructure.Search;

/// <summary>
/// Hybrid retrieval: BM25 keyword + HNSW vector (same embedding model as ingestion), fused with RRF and
/// re-ranked by the semantic ranker when available. Only the single dedicated approved index is ever queried.
/// </summary>
public sealed class AzureSearchRetriever(
    SearchClient searchClient,
    IEmbeddingGenerator embeddings,
    IOptions<AppSearchOptions> options,
    ILogger<AzureSearchRetriever> logger) : IKnowledgeRetriever
{
    private readonly AppSearchOptions _options = options.Value;
    private volatile bool _semanticAvailable = options.Value.UseSemanticRanker;

    public async Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(string query, int top, CancellationToken cancellationToken)
    {
        var vector = (await embeddings.GenerateAsync([query], cancellationToken))[0];

        if (_semanticAvailable)
        {
            try
            {
                return await SearchAsync(query, vector, top, semantic: true, cancellationToken);
            }
            catch (RequestFailedException ex) when (ex.Status == 400 && ex.Message.Contains("semantic", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning(ex, "Semantic ranker unavailable on this search service; continuing with hybrid ranking only.");
                _semanticAvailable = false;
            }
        }

        return await SearchAsync(query, vector, top, semantic: false, cancellationToken);
    }

    private async Task<IReadOnlyList<RetrievedPassage>> SearchAsync(string query, ReadOnlyMemory<float> vector, int top, bool semantic, CancellationToken cancellationToken)
    {
        var options = new Azure.Search.Documents.SearchOptions
        {
            Size = top,
            QueryType = semantic ? SearchQueryType.Semantic : SearchQueryType.Simple,
            VectorSearch = new VectorSearchOptions
            {
                Queries =
                {
                    new VectorizedQuery(vector)
                    {
                        KNearestNeighborsCount = Math.Max(top * 5, 50),
                        Fields = { F.ContentVector },
                    },
                },
            },
        };

        foreach (var field in new[] { F.Id, F.Title, F.Content, F.SourceUrl, F.Section })
        {
            options.Select.Add(field);
        }

        if (semantic)
        {
            options.SemanticSearch = new SemanticSearchOptions
            {
                SemanticConfigurationName = _options.SemanticConfigurationName,
                ErrorMode = SemanticErrorMode.Partial,
            };
        }

        var response = await searchClient.SearchAsync<SearchChunkDocument>(query, options, cancellationToken);
        var passages = new List<RetrievedPassage>();
        await foreach (var result in response.Value.GetResultsAsync().WithCancellation(cancellationToken))
        {
            var d = result.Document;
            passages.Add(new RetrievedPassage(
                d.Id, d.Title, d.Content, d.SourceUrl, d.Section,
                result.Score ?? 0,
                result.SemanticSearch?.RerankerScore));

            if (passages.Count >= top)
            {
                break;
            }
        }

        return passages;
    }
}
