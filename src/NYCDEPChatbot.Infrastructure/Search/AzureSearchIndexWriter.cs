using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Logging;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using F = NYCDEPChatbot.Infrastructure.Search.SearchChunkDocument.Fields;

namespace NYCDEPChatbot.Infrastructure.Search;

public sealed class AzureSearchIndexWriter(SearchClient searchClient, ILogger<AzureSearchIndexWriter> logger) : ISearchIndexWriter
{
    private const int UploadBatchSize = 100;
    private const int DeleteBatchSize = 1000;

    public async Task<IReadOnlyDictionary<string, IndexedSourceState>> GetIndexedSourcesAsync(CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, (string Hash, List<string> Ids)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 1) Every indexed source and its chunk count (a single query with $top set never pages past $top).
            var facetOptions = new Azure.Search.Documents.SearchOptions { Size = 0 };
            facetOptions.Facets.Add($"{F.CanonicalUrl},count:{MaxSources}");
            var facets = await searchClient.SearchAsync<SearchChunkDocument>("*", facetOptions, cancellationToken);
            var sources = facets.Value.Facets.TryGetValue(F.CanonicalUrl, out var values)
                ? values.Select(v => (Url: v.Value?.ToString() ?? string.Empty, Count: v.Count ?? 0)).Where(s => s.Url.Length > 0).ToList()
                : [];

            // 2) Fetch ids + hashes in batches of whole sources, each batch <= 1000 chunks (no unstable skip paging).
            var batch = new List<string>();
            long batchCount = 0;
            foreach (var (url, count) in sources)
            {
                if (count > FetchBatchSize)
                {
                    await LoadLargeSourceAsync(url, map, cancellationToken);
                    continue;
                }

                if (batchCount + count > FetchBatchSize)
                {
                    await LoadBatchAsync(batch, batchCount, map, cancellationToken);
                    batch.Clear();
                    batchCount = 0;
                }

                batch.Add(url);
                batchCount += count;
            }

            if (batch.Count > 0)
            {
                await LoadBatchAsync(batch, batchCount, map, cancellationToken);
            }

            var loaded = map.Values.Sum(v => v.Ids.Count);
            var expected = sources.Sum(s => s.Count);
            if (loaded != expected)
            {
                logger.LogWarning("Index state load returned {Loaded} chunk ids but facets reported {Expected}.", loaded, expected);
            }
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            logger.LogInformation("Index does not exist yet; starting from an empty state.");
        }

        return map.ToDictionary(
            kv => kv.Key,
            kv => new IndexedSourceState(kv.Key, kv.Value.Hash, kv.Value.Ids),
            StringComparer.OrdinalIgnoreCase);
    }

    private const int FetchBatchSize = 1000;
    private const int MaxSources = 50000;

    private async Task LoadBatchAsync(List<string> urls, long expectedCount, Dictionary<string, (string Hash, List<string> Ids)> map, CancellationToken cancellationToken)
    {
        var filter = $"search.in({F.CanonicalUrl}, '{string.Join("|", urls.Select(u => u.Replace("'", "''")))}', '|')";
        var options = StateQuery(filter, (int)expectedCount, skip: 0);
        await AccumulateAsync(options, map, cancellationToken);
    }

    private async Task LoadLargeSourceAsync(string url, Dictionary<string, (string Hash, List<string> Ids)> map, CancellationToken cancellationToken)
    {
        // chunkNumber is unique within a source, so ordered skip paging is stable here.
        var filter = $"{F.CanonicalUrl} eq '{url.Replace("'", "''")}'";
        for (var skip = 0; ; skip += FetchBatchSize)
        {
            var options = StateQuery(filter, FetchBatchSize, skip);
            options.OrderBy.Add($"{F.ChunkNumber} asc");
            if (await AccumulateAsync(options, map, cancellationToken) < FetchBatchSize)
            {
                break;
            }
        }
    }

    private static Azure.Search.Documents.SearchOptions StateQuery(string filter, int size, int skip)
    {
        var options = new Azure.Search.Documents.SearchOptions { Filter = filter, Size = size, Skip = skip };
        options.Select.Add(F.Id);
        options.Select.Add(F.CanonicalUrl);
        options.Select.Add(F.ContentHash);
        return options;
    }

    private async Task<int> AccumulateAsync(Azure.Search.Documents.SearchOptions options, Dictionary<string, (string Hash, List<string> Ids)> map, CancellationToken cancellationToken)
    {
        var count = 0;
        var response = (await searchClient.SearchAsync<SearchChunkDocument>("*", options, cancellationToken)).Value;
        await foreach (var result in response.GetResultsAsync().WithCancellation(cancellationToken))
        {
            count++;
            var doc = result.Document;
            if (!map.TryGetValue(doc.CanonicalUrl, out var entry))
            {
                entry = (doc.ContentHash, []);
                map[doc.CanonicalUrl] = entry;
            }

            entry.Ids.Add(doc.Id);

            // Mixed hashes for a single URL mean a partially-applied update; force a refresh next time.
            if (entry.Hash != doc.ContentHash)
            {
                map[doc.CanonicalUrl] = (string.Empty, entry.Ids);
            }
        }

        return count;
    }

    public async Task UpsertChunksAsync(IReadOnlyList<ContentChunk> chunks, CancellationToken cancellationToken)
    {
        foreach (var batch in chunks.Chunk(UploadBatchSize))
        {
            var docs = batch.Select(c => new SearchChunkDocument
            {
                Id = c.Id,
                Title = c.Title,
                Heading = c.Heading,
                Content = c.Content,
                SourceUrl = c.SourceUrl,
                CanonicalUrl = c.CanonicalUrl,
                Section = c.Section,
                ContentType = c.ContentType,
                LastCrawledUtc = c.LastCrawledUtc,
                ContentHash = c.ContentHash,
                ChunkNumber = c.ChunkNumber,
                ContentVector = c.ContentVector.IsEmpty ? null : c.ContentVector.ToArray(),
            }).ToList();

            var response = await searchClient.MergeOrUploadDocumentsAsync(docs, new IndexDocumentsOptions { ThrowOnAnyError = true }, cancellationToken);
            logger.LogDebug("Uploaded {Count} chunks.", response.Value.Results.Count);
        }
    }

    public async Task DeleteChunksAsync(IReadOnlyCollection<string> chunkIds, CancellationToken cancellationToken)
    {
        foreach (var batch in chunkIds.Chunk(DeleteBatchSize))
        {
            await searchClient.DeleteDocumentsAsync(F.Id, batch, new IndexDocumentsOptions { ThrowOnAnyError = false }, cancellationToken);
        }
    }

    public async Task<long> GetDocumentCountAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await searchClient.GetDocumentCountAsync(cancellationToken)).Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return 0;
        }
    }
}
