using System.Text.RegularExpressions;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;

namespace NYCDEPChatbot.Core.Services;

/// <summary>
/// Backend validation of the agent's citations and URLs:
/// <list type="bullet">
/// <item>Only source ids that were actually supplied to the agent are accepted (no invented sources).</item>
/// <item>Every citation URL must pass the approved-source <see cref="UrlPolicy"/>.</item>
/// <item>URLs inside the answer text that were not retrieved, or are not approved, are removed.</item>
/// </list>
/// </summary>
public sealed partial class CitationValidator(UrlPolicy urlPolicy) : ICitationValidator
{
    public const string RemovedLinkPlaceholder = "[link removed]";

    public CitationValidationResult Validate(AnswerDraft draft, IReadOnlyList<SourcePassage> sources)
    {
        var byId = sources.ToDictionary(s => s.SourceId, StringComparer.OrdinalIgnoreCase);
        var rejected = new List<string>();
        var citations = new List<Citation>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawId in draft.CitedSourceIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var id = rawId.Trim().Trim('[', ']');
            if (!byId.TryGetValue(id, out var source) || !urlPolicy.IsCitable(source.Passage.SourceUrl))
            {
                rejected.Add(rawId);
                continue;
            }

            var key = urlPolicy.Canonicalize(source.Passage.SourceUrl) ?? source.Passage.SourceUrl;
            if (seenUrls.Add(key))
            {
                citations.Add(new Citation(
                    source.Passage.Title,
                    source.Passage.SourceUrl,
                    source.Passage.Section,
                    Snippet(source.Passage.Content)));
            }
        }

        // Any URL appearing in the answer text must be an approved URL that was actually retrieved.
        var retrievedCanonical = sources
            .Select(s => urlPolicy.Canonicalize(s.Passage.SourceUrl))
            .Where(u => u is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var removed = 0;
        var sanitized = UrlPattern().Replace(draft.Answer, match =>
        {
            var url = match.Value.TrimEnd('.', ',', ';', ':', ')', ']', '>', '"', '\'', '。', '،');
            var trailing = match.Value[url.Length..];
            var canonical = urlPolicy.Canonicalize(url);
            var isHomepage = canonical is not null && canonical.Equals(urlPolicy.Canonicalize(urlPolicy.StartUri), StringComparison.OrdinalIgnoreCase);
            if (canonical is not null && urlPolicy.IsCitable(url) && (retrievedCanonical.Contains(canonical) || isHomepage))
            {
                return match.Value;
            }

            removed++;
            return RemovedLinkPlaceholder + trailing;
        });

        // Strip inline source markers such as [S1] that the UI renders separately.
        sanitized = SourceMarker().Replace(sanitized, string.Empty).Trim();

        return new CitationValidationResult(citations, sanitized, rejected, removed);
    }

    private static string Snippet(string content)
    {
        var text = content.Replace('\n', ' ').Trim();
        return text.Length <= 220 ? text : string.Concat(text.AsSpan(0, 217), "...");
    }

    [GeneratedRegex(@"https?://[^\s<>""'\)\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"\s?\[(S\d{1,2})(\s*,\s*S\d{1,2})*\]")]
    private static partial Regex SourceMarker();
}
