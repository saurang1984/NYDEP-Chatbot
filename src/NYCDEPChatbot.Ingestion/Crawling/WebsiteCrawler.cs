using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;

namespace NYCDEPChatbot.Ingestion.Crawling;

public sealed class CrawlAbortedException(string message) : Exception(message);

/// <summary>
/// Polite breadth-first crawler restricted to the approved NYC DEP section.
/// Sequential requests with a configurable delay (or robots.txt Crawl-delay, whichever is larger),
/// retry/backoff via the resilience pipeline on the typed HttpClient, size limits, and page/document caps.
/// </summary>
public sealed class WebsiteCrawler(
    HttpClient httpClient,
    UrlPolicy urlPolicy,
    IOptions<CrawlerOptions> options,
    ILogger<WebsiteCrawler> logger,
    TimeProvider timeProvider) : IWebsiteCrawler
{
    private readonly CrawlerOptions _options = options.Value;

    public async IAsyncEnumerable<CrawledResource> CrawlAsync(
        IngestionRunReport report,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var start = urlPolicy.StartUri;
        var robots = _options.RespectRobotsTxt
            ? await LoadRobotsAsync(start, cancellationToken)
            : RobotsTxtRules.AllowAll;
        var delay = TimeSpan.FromMilliseconds(Math.Max(_options.RequestDelayMilliseconds, robots.CrawlDelay?.TotalMilliseconds ?? 0));

        var queue = new Queue<(Uri Url, int Depth, string? LinkText)>();
        var enqueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fetchedCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int pages = 0, documents = 0, consecutiveFailures = 0;
        var parser = new HtmlParser();

        Enqueue(start, 0, null);

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (url, depth, linkText) = queue.Dequeue();
            var classification = urlPolicy.Classify(url);

            if (classification == UrlClassification.Document)
            {
                if (!_options.IncludeDocuments || documents >= _options.MaxDocuments)
                {
                    report.Skipped++;
                    continue;
                }
            }
            else if (pages >= _options.MaxPages)
            {
                report.Skipped++;
                continue;
            }

            if (!robots.IsAllowed(url))
            {
                report.BlockedByRobots++;
                logger.LogInformation("Blocked by robots.txt: {Url}", url);
                continue;
            }

            await Task.Delay(delay, timeProvider, cancellationToken);

            FetchResult? result;
            try
            {
                result = await FetchAsync(url, classification, cancellationToken);
                consecutiveFailures = 0;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException && !cancellationToken.IsCancellationRequested)
            {
                consecutiveFailures++;
                report.Failed++;
                var canonicalFailed = urlPolicy.Canonicalize(url);
                if (canonicalFailed is not null)
                {
                    report.FailedCanonicalUrls.Add(canonicalFailed);
                }

                report.AddError($"Fetch failed: {url} ({ex.GetType().Name}: {ex.Message})");
                logger.LogWarning(ex, "Failed to fetch {Url}", url);

                if (consecutiveFailures >= _options.MaxConsecutiveFailures)
                {
                    throw new CrawlAbortedException($"Aborted after {consecutiveFailures} consecutive fetch failures (last: {url}).");
                }

                continue;
            }

            if (result is null)
            {
                report.Skipped++;
                continue;
            }

            if (!fetchedCanonical.Add(result.Resource.CanonicalUrl))
            {
                report.Duplicates++;
                continue;
            }

            if (result.Resource.Kind == ContentKind.Pdf)
            {
                documents++;
                report.DocumentsFetched++;
            }
            else
            {
                pages++;
                report.PagesFetched++;
                DiscoverLinks(result.Resource, depth);
            }

            yield return result.Resource with { Depth = depth, LinkText = linkText };
        }

        logger.LogInformation("Crawl finished: {Pages} pages, {Documents} documents, {Queued} URLs discovered.", pages, documents, enqueued.Count);

        void DiscoverLinks(CrawledResource page, int depth)
        {
            var html = Decode(page.Content, page.Charset);
            using var document = parser.ParseDocument(html);
            foreach (var anchor in document.QuerySelectorAll("a[href]"))
            {
                var href = anchor.GetAttribute("href");
                if (string.IsNullOrWhiteSpace(href) || href.StartsWith('#') ||
                    href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!Uri.TryCreate(page.FinalUrl, href.Trim(), out var target))
                {
                    continue;
                }

                var kind = urlPolicy.Classify(target);
                var text = anchor.TextContent.Trim();
                switch (kind)
                {
                    case UrlClassification.Page or UrlClassification.Redirect when depth + 1 <= _options.MaxDepth:
                        Enqueue(target, depth + 1, text);
                        break;
                    case UrlClassification.Document:
                        // Documents are leaf nodes; they are only accepted when linked from an approved page.
                        Enqueue(target, depth + 1, text);
                        break;
                }
            }
        }

        void Enqueue(Uri target, int depth, string? text)
        {
            var key = urlPolicy.Canonicalize(target);
            if (key is not null && enqueued.Add(key))
            {
                queue.Enqueue((new UriBuilder(target) { Fragment = string.Empty }.Uri, depth, string.IsNullOrWhiteSpace(text) ? null : text));
                report.UrlsDiscovered++;
            }
        }
    }

    private async Task<FetchResult?> FetchAsync(Uri url, UrlClassification classification, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden)
        {
            logger.LogInformation("Skipped {Url}: HTTP {Status}", url, (int)response.StatusCode);
            return null;
        }

        response.EnsureSuccessStatusCode();

        var finalUrl = response.RequestMessage?.RequestUri ?? url;
        var finalClass = urlPolicy.Classify(finalUrl);
        if (finalClass is UrlClassification.Disallowed or UrlClassification.Redirect)
        {
            logger.LogInformation("Skipped {Url}: redirected outside the approved section to {Final}", url, finalUrl);
            return null;
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var isPdf = mediaType == "application/pdf" || finalUrl.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        var isHtml = mediaType is "text/html" or "application/xhtml+xml";

        if (!isPdf && !isHtml)
        {
            logger.LogInformation("Skipped {Url}: unsupported content type {MediaType}", finalUrl, mediaType);
            return null;
        }

        if (isPdf && finalClass != UrlClassification.Document && finalClass != UrlClassification.Page)
        {
            return null;
        }

        var limit = isPdf ? _options.MaxDocumentBytes : _options.MaxHtmlBytes;
        if (response.Content.Headers.ContentLength > limit)
        {
            logger.LogInformation("Skipped {Url}: {Length} bytes exceeds limit {Limit}", finalUrl, response.Content.Headers.ContentLength, limit);
            return null;
        }

        var bytes = await ReadLimitedAsync(response.Content, limit, cancellationToken);
        if (bytes is null)
        {
            logger.LogInformation("Skipped {Url}: body exceeds limit {Limit}", finalUrl, limit);
            return null;
        }

        var canonical = urlPolicy.Canonicalize(finalUrl)!;
        return new FetchResult(new CrawledResource
        {
            RequestedUrl = url,
            FinalUrl = finalUrl,
            CanonicalUrl = canonical,
            Kind = isPdf ? ContentKind.Pdf : ContentKind.Html,
            Content = bytes,
            MediaType = mediaType,
            Charset = response.Content.Headers.ContentType?.CharSet,
            FetchedUtc = timeProvider.GetUtcNow(),
        });
    }

    private async Task<RobotsTxtRules> LoadRobotsAsync(Uri start, CancellationToken cancellationToken)
    {
        var robotsUri = new Uri(start, "/robots.txt");
        try
        {
            using var response = await httpClient.GetAsync(robotsUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("robots.txt returned HTTP {Status}; treating as allow-all.", (int)response.StatusCode);
                return RobotsTxtRules.AllowAll;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            return RobotsTxtRules.Parse(content, _options.UserAgent);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // If robots.txt cannot be read we stop rather than crawl without knowing the site's rules.
            throw new CrawlAbortedException($"Unable to read robots.txt: {ex.Message}");
        }
    }

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, long limit, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }

    internal static string Decode(byte[] content, string? charset)
    {
        try
        {
            var encoding = string.IsNullOrWhiteSpace(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"'));
            return encoding.GetString(content);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8.GetString(content);
        }
    }

    private sealed record FetchResult(CrawledResource Resource);
}
