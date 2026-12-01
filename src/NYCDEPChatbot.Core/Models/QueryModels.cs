namespace NYCDEPChatbot.Core.Models;

public enum QueryScope
{
    InScope,
    OutOfScope,
    Greeting,
}

/// <summary>Result of the pre-retrieval analysis step (language detection, topic classification, query rewrite).</summary>
public sealed record QueryAnalysis
{
    public required string DetectedLanguageCode { get; init; }
    public required string ResponseLanguageCode { get; init; }
    public required string ResponseLanguageName { get; init; }
    public required QueryScope Scope { get; init; }

    /// <summary>Standalone English search query (follow-ups resolved using history).</summary>
    public required string SearchQuery { get; init; }

    public bool PromptInjectionDetected { get; init; }

    /// <summary>Model-translated refusal, used when no built-in translation exists for the language.</summary>
    public string? LocalizedRefusal { get; init; }

    /// <summary>Model-translated "cannot verify" message.</summary>
    public string? LocalizedInsufficientEvidence { get; init; }

    public string? Reason { get; init; }

    /// <summary>True when produced by the deterministic fallback instead of the model.</summary>
    public bool IsFallback { get; init; }
}

public sealed record ConversationTurn(string Role, string Content);

public sealed class AnswerGenerationRequest
{
    public required string Question { get; init; }
    public required string ResponseLanguageCode { get; init; }
    public required string ResponseLanguageName { get; init; }
    public required IReadOnlyList<SourcePassage> Sources { get; init; }
    public IReadOnlyList<ConversationTurn> History { get; init; } = [];
}

/// <summary>A retrieved passage labelled with a short source id (S1, S2...) for the model to cite.</summary>
public sealed record SourcePassage(string SourceId, RetrievedPassage Passage);

public enum DraftStatus
{
    Answered,
    InsufficientEvidence,
    OutOfScope,
}

/// <summary>The structured answer returned by the Foundry agent before backend validation.</summary>
public sealed record AnswerDraft(DraftStatus Status, string Answer, IReadOnlyList<string> CitedSourceIds);
