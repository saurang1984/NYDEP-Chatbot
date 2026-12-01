namespace NYCDEPChatbot.Core.Models;

public enum ContentKind
{
    Html,
    Pdf,
}

/// <summary>A raw resource downloaded by the crawler.</summary>
public sealed record CrawledResource
{
    public required Uri RequestedUrl { get; init; }
    public required Uri FinalUrl { get; init; }
    public required string CanonicalUrl { get; init; }
    public required ContentKind Kind { get; init; }
    public required byte[] Content { get; init; }
    public string? MediaType { get; init; }
    public string? Charset { get; init; }
    public int Depth { get; init; }

    /// <summary>Anchor text of the link that led to this resource (useful as a PDF title).</summary>
    public string? LinkText { get; init; }

    public DateTimeOffset FetchedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record ExtractedSection(string? Heading, IReadOnlyList<string> Blocks);

/// <summary>Clean, boilerplate-free text extracted from a page or document.</summary>
public sealed class ExtractedDocument
{
    public required string CanonicalUrl { get; init; }
    public required string SourceUrl { get; init; }
    public required string Title { get; init; }
    public required ContentKind Kind { get; init; }
    public required string Section { get; init; }
    public IReadOnlyList<ExtractedSection> Sections { get; init; } = [];

    /// <summary>Absolute links discovered in the resource (HTML only).</summary>
    public IReadOnlyList<DiscoveredLink> Links { get; init; } = [];

    /// <summary>True when the server returned a "page not found" style page with a success code.</summary>
    public bool IsErrorPage { get; init; }

    public string FullText => string.Join("\n", Sections.SelectMany(s =>
        s.Heading is null ? s.Blocks : s.Blocks.Prepend(s.Heading)));
}

public sealed record DiscoveredLink(Uri Url, string? Text);

/// <summary>A chunk stored in the Azure AI Search index.</summary>
public sealed class ContentChunk
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Content { get; init; }
    public required string SourceUrl { get; init; }
    public required string CanonicalUrl { get; init; }
    public required string Section { get; init; }
    public required string ContentType { get; init; }
    public required DateTimeOffset LastCrawledUtc { get; init; }
    public required string ContentHash { get; init; }
    public required int ChunkNumber { get; init; }
    public string? Heading { get; init; }
    public ReadOnlyMemory<float> ContentVector { get; set; }
}

/// <summary>A passage returned by retrieval.</summary>
public sealed record RetrievedPassage(
    string Id,
    string Title,
    string Content,
    string SourceUrl,
    string? Section,
    double Score,
    double? RerankerScore);

/// <summary>Index state for one canonical URL, used for incremental updates.</summary>
public sealed record IndexedSourceState(string CanonicalUrl, string ContentHash, IReadOnlyList<string> ChunkIds);
