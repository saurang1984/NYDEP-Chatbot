using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Core.Services;

/// <summary>
/// Retrieval relevance and evidence sufficiency check. Passages that are not from citable approved URLs, are empty,
/// or fall below the relevance threshold are discarded. No passages → insufficient evidence (no generation call).
/// </summary>
public sealed class EvidenceEvaluator(IOptions<ChatOptions> options, UrlPolicy urlPolicy) : IEvidenceEvaluator
{
    private readonly ChatOptions _options = options.Value;

    public EvidenceAssessment Evaluate(IReadOnlyList<RetrievedPassage> passages)
    {
        if (passages.Count == 0)
        {
            return new EvidenceAssessment(false, [], "no-results");
        }

        var approved = passages
            .Where(p => !string.IsNullOrWhiteSpace(p.Content) && urlPolicy.IsCitable(p.SourceUrl))
            .ToList();

        if (approved.Count == 0)
        {
            return new EvidenceAssessment(false, [], "no-approved-sources");
        }

        var semanticAvailable = approved.Any(p => p.RerankerScore.HasValue);
        var relevant = semanticAvailable
            ? approved.Where(p => (p.RerankerScore ?? 0) >= _options.MinRerankerScore)
                .OrderByDescending(p => p.RerankerScore)
            : approved.Where(p => p.Score >= _options.MinHybridScore)
                .OrderByDescending(p => p.Score);

        var supporting = relevant.Take(_options.MaxPassagesForAnswer).ToList();
        return supporting.Count == 0
            ? new EvidenceAssessment(false, [], semanticAvailable ? "below-reranker-threshold" : "below-score-threshold")
            : new EvidenceAssessment(true, supporting, "ok");
    }
}
