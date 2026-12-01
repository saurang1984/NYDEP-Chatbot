using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Localization;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Core.Services;

/// <summary>
/// Restricted RAG pipeline. Layers, in order:
/// 1. Deterministic guard (prompt-injection patterns, keyword signals).
/// 2. Model-based topic classification + language detection BEFORE retrieval.
/// 3. Retrieval from the dedicated approved-content index only.
/// 4. Evidence sufficiency check (no evidence → no generation).
/// 5. Grounded generation by the Foundry prompt agent (no tools, strict instructions).
/// 6. Backend citation and URL validation (no valid citation → no answer).
/// </summary>
public sealed class ChatOrchestrator(
    IQueryAnalyzer analyzer,
    IKnowledgeRetriever retriever,
    IEvidenceEvaluator evidenceEvaluator,
    IAnswerGenerator answerGenerator,
    ICitationValidator citationValidator,
    IScopeGuard scopeGuard,
    IConversationStore conversations,
    IOptions<ChatOptions> options,
    ILogger<ChatOrchestrator> logger) : IChatOrchestrator
{
    private static readonly ActivitySource Activity = new("NYCDEPChatbot.Chat");
    private readonly ChatOptions _options = options.Value;

    public async Task<ChatResponse> HandleAsync(ChatRequest request, string correlationId, CancellationToken cancellationToken)
    {
        using var activity = Activity.StartActivity("chat.handle");
        var stopwatch = Stopwatch.StartNew();
        var message = request.Message.Trim();

        var conversationId = !string.IsNullOrWhiteSpace(request.ConversationId) && conversations.Exists(request.ConversationId)
            ? request.ConversationId
            : conversations.Create();
        var history = conversations.GetHistory(conversationId);
        var signals = scopeGuard.Inspect(message);

        if (_options.LogUserMessages)
        {
            logger.LogInformation("Chat {CorrelationId} message: {Message}", correlationId, message);
        }

        // Layer 1+2: classification and language detection before any retrieval.
        QueryAnalysis analysis;
        try
        {
            analysis = await analyzer.AnalyzeAsync(message, history, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Query analyzer failed for {CorrelationId}; using deterministic fallback.", correlationId);
            analysis = FallbackAnalysis(message, signals);
        }

        var language = LanguageInfo.IsAuto(request.PreferredLanguage)
            ? LanguageInfo.Normalize(analysis.ResponseLanguageCode)
            : LanguageInfo.Normalize(request.PreferredLanguage);
        var languageName = language == LanguageInfo.Normalize(analysis.ResponseLanguageCode) && !string.IsNullOrWhiteSpace(analysis.ResponseLanguageName)
            ? analysis.ResponseLanguageName
            : LanguageInfo.DisplayName(language);

        ChatResponse Reply(ChatResponseStatus status, string answer, IReadOnlyList<Citation>? citations = null, string? reason = null)
        {
            conversations.Append(conversationId, new ConversationTurn("user", message), new ConversationTurn("assistant", answer));
            activity?.SetTag("chat.status", status.ToString());
            activity?.SetTag("chat.language", language);
            logger.LogInformation(
                "Chat {CorrelationId} conversation {ConversationId} completed: status={Status} reason={Reason} language={Language} scope={Scope} injection={Injection} citations={CitationCount} messageLength={Length} elapsedMs={Elapsed}",
                correlationId, conversationId, status, reason, language, analysis.Scope, signals.PromptInjectionSuspected || analysis.PromptInjectionDetected,
                citations?.Count ?? 0, message.Length, stopwatch.ElapsedMilliseconds);

            return new ChatResponse
            {
                ConversationId = conversationId,
                Answer = answer,
                Status = status,
                Language = language,
                LanguageName = languageName,
                IsRightToLeft = LanguageInfo.IsRightToLeft(language),
                Citations = citations ?? [],
                CorrelationId = correlationId,
            };
        }

        string OutOfScopeText() => LocalizedMessages.Get(SystemMessageKind.OutOfScope, language, analysis.LocalizedRefusal);
        string InsufficientText() => LocalizedMessages.Get(SystemMessageKind.InsufficientEvidence, language, analysis.LocalizedInsufficientEvidence);
        string ErrorText() => LocalizedMessages.Get(SystemMessageKind.Error, language);

        if (analysis.Scope == QueryScope.OutOfScope)
        {
            return Reply(ChatResponseStatus.OutOfScope, OutOfScopeText(), reason: "classifier");
        }

        // Injection attempts with no legitimate DEP question are refused even if the classifier was unsure.
        if (signals.PromptInjectionSuspected && (analysis.IsFallback || signals.DepKeywordHits == 0))
        {
            return Reply(ChatResponseStatus.OutOfScope, OutOfScopeText(), reason: "prompt-injection");
        }

        if (analysis.Scope == QueryScope.Greeting)
        {
            return Reply(ChatResponseStatus.Greeting, LocalizedMessages.Get(SystemMessageKind.Greeting, language), reason: "greeting");
        }

        // Layer 3: approved-index retrieval.
        IReadOnlyList<RetrievedPassage> passages;
        try
        {
            passages = await retriever.RetrieveAsync(analysis.SearchQuery, _options.RetrievalTopK, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Retrieval failed for {CorrelationId}.", correlationId);
            return Reply(ChatResponseStatus.Error, ErrorText(), reason: "search-failure");
        }

        // Layer 4: evidence sufficiency.
        var evidence = evidenceEvaluator.Evaluate(passages);
        activity?.SetTag("chat.retrieved", passages.Count);
        activity?.SetTag("chat.supporting", evidence.SupportingPassages.Count);
        if (!evidence.IsSufficient)
        {
            return Reply(ChatResponseStatus.InsufficientEvidence, InsufficientText(), reason: evidence.Reason);
        }

        var sources = evidence.SupportingPassages
            .Select((p, i) => new SourcePassage($"S{i + 1}", p))
            .ToList();

        // Layer 5: grounded generation by the Foundry agent.
        AnswerDraft draft;
        try
        {
            draft = await answerGenerator.GenerateAsync(new AnswerGenerationRequest
            {
                Question = message,
                ResponseLanguageCode = language,
                ResponseLanguageName = languageName,
                Sources = sources,
                History = history,
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Answer generation failed for {CorrelationId}.", correlationId);
            return Reply(ChatResponseStatus.Error, ErrorText(), reason: "generation-failure");
        }

        switch (draft.Status)
        {
            case DraftStatus.OutOfScope:
                return Reply(ChatResponseStatus.OutOfScope, OutOfScopeText(), reason: "agent");
            case DraftStatus.InsufficientEvidence:
                return Reply(ChatResponseStatus.InsufficientEvidence, InsufficientText(), reason: "agent");
        }

        // Layer 6: citation + URL validation. An answer without a verifiable citation is never returned.
        var validation = citationValidator.Validate(draft, sources);
        if (validation.RejectedSourceIds.Count > 0 || validation.RemovedUrlCount > 0)
        {
            logger.LogWarning(
                "Chat {CorrelationId}: rejected {Rejected} citation id(s) and removed {Removed} unapproved URL(s) from the agent output.",
                correlationId, validation.RejectedSourceIds.Count, validation.RemovedUrlCount);
        }

        if (validation.Citations.Count == 0 || string.IsNullOrWhiteSpace(validation.SanitizedAnswer))
        {
            return Reply(ChatResponseStatus.InsufficientEvidence, InsufficientText(), reason: "no-valid-citations");
        }

        return Reply(ChatResponseStatus.Answered, validation.SanitizedAnswer, validation.Citations, reason: "ok");
    }

    /// <summary>Used only when the model analyzer is unavailable: script-based language + keyword scope.</summary>
    internal static QueryAnalysis FallbackAnalysis(string message, ScopeSignals signals)
    {
        var language = LanguageInfo.DetectByScript(message);
        var scope = signals.PromptInjectionSuspected || signals.DepKeywordHits == 0 || (signals.OutOfScopeKeywordHit && signals.DepKeywordHits < 2)
            ? QueryScope.OutOfScope
            : QueryScope.InScope;

        return new QueryAnalysis
        {
            DetectedLanguageCode = language,
            ResponseLanguageCode = language,
            ResponseLanguageName = LanguageInfo.DisplayName(language),
            Scope = scope,
            SearchQuery = message,
            PromptInjectionDetected = signals.PromptInjectionSuspected,
            IsFallback = true,
            Reason = "fallback",
        };
    }
}
