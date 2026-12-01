using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Core.Services;

public static partial class ContentHasher
{
    /// <summary>SHA-256 over whitespace-normalised text, so cosmetic markup changes do not trigger re-indexing.</summary>
    public static string Hash(string text)
    {
        var normalized = Whitespace().Replace(text, " ").Trim();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Deterministic, index-safe key prefix for a canonical URL.</summary>
    public static string UrlKey(string canonicalUrl)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalUrl));
        return Convert.ToHexStringLower(bytes)[..32];
    }

    public static string ChunkId(string canonicalUrl, int chunkNumber) => $"{UrlKey(canonicalUrl)}-{chunkNumber:D4}";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

/// <summary>
/// Packs heading-scoped paragraphs into passages of roughly <see cref="ChunkingOptions.TargetChunkCharacters"/>,
/// never splitting mid-sentence unless a single sentence exceeds the maximum. Each chunk is prefixed with
/// "Title › Heading" so it remains understandable in isolation.
/// </summary>
public sealed partial class ParagraphTextChunker(IOptions<ChunkingOptions> options) : ITextChunker
{
    private readonly ChunkingOptions _options = options.Value;

    public IReadOnlyList<ContentChunk> Chunk(ExtractedDocument document, string contentHash, DateTimeOffset crawledUtc)
    {
        var chunks = new List<ContentChunk>();

        foreach (var section in document.Sections)
        {
            var units = section.Blocks
                .Where(b => !string.IsNullOrWhiteSpace(b))
                .SelectMany(SplitOversized)
                .ToList();

            if (units.Count == 0)
            {
                continue;
            }

            var current = new List<string>();
            var length = 0;

            foreach (var unit in units)
            {
                if (length > 0 && length + unit.Length + 1 > _options.TargetChunkCharacters)
                {
                    Emit(current);
                    current = Overlap(current);
                    length = current.Sum(c => c.Length + 1);
                }

                current.Add(unit);
                length += unit.Length + 1;
            }

            Emit(current);

            void Emit(List<string> parts)
            {
                var body = string.Join("\n", parts).Trim();
                if (body.Length < _options.MinChunkCharacters)
                {
                    // Tiny remainders are merged into the previous chunk of the same document when possible.
                    if (chunks.Count > 0 && body.Length > 0 && chunks[^1].Content.Length + body.Length < _options.MaxChunkCharacters)
                    {
                        var previous = chunks[^1];
                        chunks[^1] = Build(previous.Content + "\n" + body, previous.Heading, previous.ChunkNumber, raw: true);
                    }

                    return;
                }

                chunks.Add(Build(body, section.Heading, chunks.Count, raw: false));
            }
        }

        return chunks;

        ContentChunk Build(string body, string? heading, int number, bool raw)
        {
            var header = heading is null || heading.Equals(document.Title, StringComparison.OrdinalIgnoreCase)
                ? document.Title
                : $"{document.Title} › {heading}";
            return new ContentChunk
            {
                Id = ContentHasher.ChunkId(document.CanonicalUrl, number),
                Title = document.Title,
                Heading = heading,
                Content = raw ? body : $"{header}\n{body}",
                SourceUrl = document.SourceUrl,
                CanonicalUrl = document.CanonicalUrl,
                Section = document.Section,
                ContentType = document.Kind == ContentKind.Pdf ? "application/pdf" : "text/html",
                LastCrawledUtc = crawledUtc,
                ContentHash = contentHash,
                ChunkNumber = number,
            };
        }
    }

    private List<string> Overlap(List<string> previous)
    {
        if (_options.OverlapCharacters <= 0 || previous.Count == 0)
        {
            return [];
        }

        var last = previous[^1];
        return last.Length <= _options.OverlapCharacters ? [last] : [];
    }

    private IEnumerable<string> SplitOversized(string block)
    {
        if (block.Length <= _options.MaxChunkCharacters)
        {
            yield return block;
            yield break;
        }

        var builder = new StringBuilder();
        foreach (var sentence in SentenceBoundary().Split(block))
        {
            if (builder.Length + sentence.Length + 1 > _options.TargetChunkCharacters && builder.Length > 0)
            {
                yield return builder.ToString().Trim();
                builder.Clear();
            }

            if (sentence.Length > _options.MaxChunkCharacters)
            {
                for (var i = 0; i < sentence.Length; i += _options.TargetChunkCharacters)
                {
                    yield return sentence.Substring(i, Math.Min(_options.TargetChunkCharacters, sentence.Length - i));
                }

                continue;
            }

            builder.Append(sentence).Append(' ');
        }

        if (builder.Length > 0)
        {
            yield return builder.ToString().Trim();
        }
    }

    [GeneratedRegex(@"(?<=[\.\!\?。！？])\s+")]
    private static partial Regex SentenceBoundary();
}
