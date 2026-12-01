using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Core.Services;

/// <summary>
/// Short-lived, in-memory conversation history (no personal data is persisted).
/// History is used only to resolve follow-up questions; it is never treated as a factual source.
/// </summary>
public sealed class InMemoryConversationStore : IConversationStore, IDisposable
{
    private readonly MemoryCache _cache;
    private readonly ChatOptions _options;

    public InMemoryConversationStore(IOptions<ChatOptions> options)
    {
        _options = options.Value;
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = _options.MaxConversations });
    }

    public string Create()
    {
        var id = Guid.NewGuid().ToString("n");
        Set(id, []);
        return id;
    }

    public bool Exists(string conversationId) => _cache.TryGetValue(conversationId, out _);

    public IReadOnlyList<ConversationTurn> GetHistory(string conversationId) =>
        _cache.TryGetValue(conversationId, out List<ConversationTurn>? turns) && turns is not null
            ? turns.ToArray()
            : [];

    public void Append(string conversationId, ConversationTurn userTurn, ConversationTurn assistantTurn)
    {
        var turns = GetHistory(conversationId).ToList();
        turns.Add(Truncate(userTurn));
        turns.Add(Truncate(assistantTurn));

        var max = _options.MaxHistoryTurns * 2;
        if (turns.Count > max)
        {
            turns.RemoveRange(0, turns.Count - max);
        }

        Set(conversationId, turns);
    }

    public void Dispose() => _cache.Dispose();

    private void Set(string id, List<ConversationTurn> turns) =>
        _cache.Set(id, turns, new MemoryCacheEntryOptions
        {
            SlidingExpiration = _options.ConversationIdleTimeout,
            Size = 1,
        });

    private ConversationTurn Truncate(ConversationTurn turn) =>
        turn.Content.Length <= _options.MaxHistoryCharactersPerTurn
            ? turn
            : turn with { Content = turn.Content[.._options.MaxHistoryCharactersPerTurn] };
}
