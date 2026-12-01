using System.Text.Json.Serialization;

namespace NYCDEPChatbot.Core.Models;

/// <summary>Request submitted by the web front end (or any API client) to POST /api/chat.</summary>
public sealed class ChatRequest
{
    /// <summary>The user's question. Required; length-limited by <see cref="Options.ChatOptions.MaxMessageLength"/>.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Existing conversation identifier. Omit to start a new conversation.</summary>
    public string? ConversationId { get; set; }

    /// <summary>Optional language override (BCP-47 code such as "es"). "auto" or empty means automatic detection.</summary>
    public string? PreferredLanguage { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<ChatResponseStatus>))]
public enum ChatResponseStatus
{
    [JsonStringEnumMemberName("answered")] Answered,
    [JsonStringEnumMemberName("out-of-scope")] OutOfScope,
    [JsonStringEnumMemberName("insufficient-evidence")] InsufficientEvidence,
    [JsonStringEnumMemberName("greeting")] Greeting,
    [JsonStringEnumMemberName("error")] Error,
}

public sealed record Citation(
    string Title,
    string Url,
    string? Section = null,
    string? Snippet = null);

public sealed class ChatResponse
{
    public required string ConversationId { get; init; }
    public required string Answer { get; init; }
    public required ChatResponseStatus Status { get; init; }

    /// <summary>BCP-47 code of the language the answer is written in.</summary>
    public required string Language { get; init; }

    /// <summary>English display name of the response language (e.g. "Spanish").</summary>
    public string? LanguageName { get; init; }

    public bool IsRightToLeft { get; init; }
    public IReadOnlyList<Citation> Citations { get; init; } = [];
    public string? CorrelationId { get; init; }
}

public sealed record NewConversationResponse(string ConversationId);

public sealed record ApiError(string Code, string Message, string? CorrelationId = null);
