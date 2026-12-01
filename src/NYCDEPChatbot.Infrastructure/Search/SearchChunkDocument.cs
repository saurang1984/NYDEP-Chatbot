using System.Text.Json.Serialization;

namespace NYCDEPChatbot.Infrastructure.Search;

/// <summary>Azure AI Search document shape for the approved NYC DEP index.</summary>
public sealed class SearchChunkDocument
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("heading")] public string? Heading { get; set; }
    [JsonPropertyName("content")] public string Content { get; set; } = string.Empty;
    [JsonPropertyName("sourceUrl")] public string SourceUrl { get; set; } = string.Empty;
    [JsonPropertyName("canonicalUrl")] public string CanonicalUrl { get; set; } = string.Empty;
    [JsonPropertyName("section")] public string Section { get; set; } = string.Empty;
    [JsonPropertyName("contentType")] public string ContentType { get; set; } = string.Empty;
    [JsonPropertyName("lastCrawledUtc")] public DateTimeOffset LastCrawledUtc { get; set; }
    [JsonPropertyName("contentHash")] public string ContentHash { get; set; } = string.Empty;
    [JsonPropertyName("chunkNumber")] public int ChunkNumber { get; set; }

    [JsonPropertyName("contentVector")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? ContentVector { get; set; }

    public static class Fields
    {
        public const string Id = "id";
        public const string Title = "title";
        public const string Heading = "heading";
        public const string Content = "content";
        public const string SourceUrl = "sourceUrl";
        public const string CanonicalUrl = "canonicalUrl";
        public const string Section = "section";
        public const string ContentType = "contentType";
        public const string LastCrawledUtc = "lastCrawledUtc";
        public const string ContentHash = "contentHash";
        public const string ChunkNumber = "chunkNumber";
        public const string ContentVector = "contentVector";
    }
}
