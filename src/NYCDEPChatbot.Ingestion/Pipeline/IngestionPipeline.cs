using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;

namespace NYCDEPChatbot.Ingestion.Pipeline;

/// <summary>
/// Crawl → extract → hash compare → chunk → embed → upsert, followed by safe removal of content that no longer exists.
/// Unchanged pages (same content hash) are not re-embedded. Pages that fail transiently keep their indexed content.
/// </summary>
public sealed class IngestionPipeline(
    IWebsiteCrawler crawler,
    IEnumerable<IContentExtractor> extractors,
    ITextChunker chunker,
    IEmbeddingGenerator embeddings,
    ISearchIndexManager indexManager,
    ISearchIndexWriter indexWriter,
    UrlPolicy urlPolicy,
    IOptions<IngestionOptions> options,
    ILogger<IngestionPipeline> logger) : IIngestionPipeline
{
    private static readonly ActivitySource Activity = new("NYCDEPChatbot.Ingestion");
    private readonly IngestionOptions _options = options.Value;

    public async Task RunAsync(IngestionRunReport report, CancellationToken cancellationToken)
    {
        using var activity = Activity.StartActivity("ingestion.run");
        await indexManager.EnsureIndexAsync(cancellationToken);

        var existing = await indexWriter.GetIndexedSourcesAsync(cancellationToken);
        logger.LogInformation("Ingestion {RunId} started ({Trigger}); {Count} sources currently indexed.", report.RunId, report.Trigger, existing.Count);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashesThisRun = new Dictionary<string, string>(StringComparer.Ordinal);
        var crawlCompleted = false;

        try
        {
            await foreach (var resource in crawler.CrawlAsync(report, cancellationToken))
            {
                try
                {
                    await ProcessAsync(resource);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    report.Failed++;
                    report.FailedCanonicalUrls.Add(resource.CanonicalUrl);
                    report.AddError($"Processing failed: {resource.CanonicalUrl} ({ex.GetType().Name}: {ex.Message})");
                    logger.LogWarning(ex, "Failed to process {Url}", resource.CanonicalUrl);
                }
            }

            crawlCompleted = true;
        }
        finally
        {
            if (crawlCompleted)
            {
                await RemoveObsoleteAsync(existing, seen, report, cancellationToken);
            }
        }

        async Task ProcessAsync(CrawledResource resource)
        {
            var extractor = extractors.FirstOrDefault(e => e.CanExtract(resource.Kind));
            if (extractor is null)
            {
                report.Skipped++;
                return;
            }

            var document = extractor.Extract(resource);

            // Defence in depth: never index anything that is not citable under the approved-source policy.
            if (!urlPolicy.IsCitable(document.SourceUrl))
            {
                report.Skipped++;
                logger.LogInformation("Skipped non-approved URL {Url}", document.SourceUrl);
                return;
            }

            if (document.IsErrorPage || document.Sections.Count == 0)
            {
                report.Skipped++;
                logger.LogInformation("Skipped {Url}: {Reason}", resource.CanonicalUrl, document.IsErrorPage ? "error page" : "no extractable text");
                return;
            }

            var hash = ContentHasher.Hash(document.Title + "\n" + document.FullText);
            if (hashesThisRun.TryGetValue(hash, out var duplicateOf))
            {
                report.Duplicates++;
                logger.LogInformation("Skipped {Url}: duplicate content of {Original}", resource.CanonicalUrl, duplicateOf);
                return;
            }

            hashesThisRun[hash] = resource.CanonicalUrl;
            seen.Add(resource.CanonicalUrl);

            existing.TryGetValue(resource.CanonicalUrl, out var previous);
            if (previous is not null && previous.ContentHash == hash)
            {
                report.Unchanged++;
                return;
            }

            var chunks = chunker.Chunk(document, hash, resource.FetchedUtc);
            if (chunks.Count == 0)
            {
                report.Skipped++;
                return;
            }

            for (var i = 0; i < chunks.Count; i += _options.EmbeddingBatchSize)
            {
                var batch = chunks.Skip(i).Take(_options.EmbeddingBatchSize).ToList();
                var vectors = await embeddings.GenerateAsync(batch.Select(c => c.Content).ToList(), cancellationToken);
                for (var j = 0; j < batch.Count; j++)
                {
                    batch[j].ContentVector = vectors[j];
                }
            }

            await indexWriter.UpsertChunksAsync(chunks, cancellationToken);
            report.ChunksUploaded += chunks.Count;

            if (previous is not null)
            {
                var stale = previous.ChunkIds.Except(chunks.Select(c => c.Id)).ToList();
                if (stale.Count > 0)
                {
                    await indexWriter.DeleteChunksAsync(stale, cancellationToken);
                    report.ChunksDeleted += stale.Count;
                }

                report.Updated++;
            }
            else
            {
                report.Added++;
            }
        }
    }

    private async Task RemoveObsoleteAsync(
        IReadOnlyDictionary<string, IndexedSourceState> existing,
        HashSet<string> seen,
        IngestionRunReport report,
        CancellationToken cancellationToken)
    {
        var failed = report.FailedCanonicalUrls.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var obsolete = existing.Values
            .Where(s => !seen.Contains(s.CanonicalUrl) && !failed.Contains(s.CanonicalUrl))
            .ToList();

        if (obsolete.Count == 0)
        {
            return;
        }

        var seenRatio = existing.Count == 0 ? 1 : existing.Keys.Count(seen.Contains) / (double)existing.Count;
        if (seenRatio < _options.MinSeenRatioForDeletion)
        {
            report.DeletionSkippedForSafety = true;
            logger.LogWarning(
                "Skipping removal of {Count} unseen sources: only {Ratio:P0} of indexed sources were seen in this crawl (threshold {Threshold:P0}).",
                obsolete.Count, seenRatio, _options.MinSeenRatioForDeletion);
            return;
        }

        var ids = obsolete.SelectMany(s => s.ChunkIds).ToList();
        await indexWriter.DeleteChunksAsync(ids, cancellationToken);
        report.SourcesDeleted += obsolete.Count;
        report.ChunksDeleted += ids.Count;
        logger.LogInformation("Removed {Sources} obsolete sources ({Chunks} chunks) from the index.", obsolete.Count, ids.Count);
    }
}
