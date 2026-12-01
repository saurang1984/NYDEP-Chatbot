using Azure;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;
using F = NYCDEPChatbot.Infrastructure.Search.SearchChunkDocument.Fields;
using AppSearchOptions = NYCDEPChatbot.Core.Options.SearchOptions;

namespace NYCDEPChatbot.Infrastructure.Search;

/// <summary>Creates/updates the dedicated approved-content index (keyword + vector + semantic configuration).</summary>
public sealed class AzureSearchIndexManager(
    SearchIndexClient indexClient,
    IOptions<AppSearchOptions> searchOptions,
    IOptions<FoundryOptions> foundryOptions,
    ILogger<AzureSearchIndexManager> logger) : ISearchIndexManager
{
    private const string HnswConfigName = "nycdep-hnsw";
    private const string VectorizerName = "nycdep-aoai-vectorizer";

    private readonly AppSearchOptions _search = searchOptions.Value;
    private readonly FoundryOptions _foundry = foundryOptions.Value;
    private bool _ensured;

    public async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        if (_ensured)
        {
            return;
        }

        var index = BuildIndex();
        try
        {
            await indexClient.CreateOrUpdateIndexAsync(index, allowIndexDowntime: false, onlyIfUnchanged: false, cancellationToken);
            logger.LogInformation("Search index {Index} is up to date.", _search.IndexName);
        }
        catch (RequestFailedException ex) when (ex.Status == 400 && index.VectorSearch.Vectorizers.Count > 0)
        {
            // An integrated vectorizer requires the search service identity to have access to the Foundry resource.
            // Retrieval in this app never relies on it, so fall back to an index without the vectorizer.
            logger.LogWarning(ex, "Index update with integrated vectorizer failed; retrying without it.");
            index.VectorSearch.Vectorizers.Clear();
            foreach (var profile in index.VectorSearch.Profiles)
            {
                profile.VectorizerName = null;
            }

            await indexClient.CreateOrUpdateIndexAsync(index, allowIndexDowntime: false, onlyIfUnchanged: false, cancellationToken);
        }

        _ensured = true;
    }

    internal SearchIndex BuildIndex()
    {
        var index = new SearchIndex(_search.IndexName)
        {
            Fields =
            {
                new SimpleField(F.Id, SearchFieldDataType.String) { IsKey = true, IsFilterable = true },
                new SearchableField(F.Title) { AnalyzerName = LexicalAnalyzerName.EnMicrosoft },
                new SearchableField(F.Heading) { AnalyzerName = LexicalAnalyzerName.EnMicrosoft },
                new SearchableField(F.Content) { AnalyzerName = LexicalAnalyzerName.EnMicrosoft },
                new SimpleField(F.SourceUrl, SearchFieldDataType.String) { IsFilterable = true },
                new SimpleField(F.CanonicalUrl, SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
                new SearchableField(F.Section) { IsFilterable = true, IsFacetable = true },
                new SimpleField(F.ContentType, SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
                new SimpleField(F.LastCrawledUtc, SearchFieldDataType.DateTimeOffset) { IsFilterable = true, IsSortable = true },
                new SimpleField(F.ContentHash, SearchFieldDataType.String) { IsFilterable = true },
                new SimpleField(F.ChunkNumber, SearchFieldDataType.Int32) { IsFilterable = true, IsSortable = true },
                new VectorSearchField(F.ContentVector, _foundry.EmbeddingDimensions, _search.VectorProfileName) { IsHidden = true },
            },
            VectorSearch = new VectorSearch
            {
                Algorithms =
                {
                    new HnswAlgorithmConfiguration(HnswConfigName)
                    {
                        Parameters = new HnswParameters { Metric = VectorSearchAlgorithmMetric.Cosine },
                    },
                },
                Profiles = { new VectorSearchProfile(_search.VectorProfileName, HnswConfigName) },
            },
            SemanticSearch = new SemanticSearch
            {
                DefaultConfigurationName = _search.SemanticConfigurationName,
                Configurations =
                {
                    new SemanticConfiguration(_search.SemanticConfigurationName, new SemanticPrioritizedFields
                    {
                        TitleField = new SemanticField(F.Title),
                        ContentFields = { new SemanticField(F.Content) },
                        KeywordsFields = { new SemanticField(F.Section), new SemanticField(F.Heading) },
                    }),
                },
            },
        };

        // Integrated vectorizer (same embedding deployment as ingestion/query) so the index can also be used
        // directly by Foundry IQ / the portal for text-to-vector queries. Uses the search service's managed identity.
        var vectorizerUri = _search.VectorizerResourceUri;
        if (string.IsNullOrWhiteSpace(vectorizerUri) && Uri.TryCreate(_foundry.OpenAIEndpoint, UriKind.Absolute, out var openAi))
        {
            vectorizerUri = $"{openAi.Scheme}://{openAi.Host}";
        }

        if (!string.IsNullOrWhiteSpace(vectorizerUri))
        {
            index.VectorSearch.Vectorizers.Add(new AzureOpenAIVectorizer(VectorizerName)
            {
                Parameters = new AzureOpenAIVectorizerParameters
                {
                    ResourceUri = new Uri(vectorizerUri),
                    DeploymentName = _foundry.EmbeddingDeployment,
                    ModelName = new AzureOpenAIModelName(_foundry.EmbeddingModelName),
                },
            });
            index.VectorSearch.Profiles[0].VectorizerName = VectorizerName;
        }

        return index;
    }
}
