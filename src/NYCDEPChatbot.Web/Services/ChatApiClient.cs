using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using NYCDEPChatbot.Core.Models;

namespace NYCDEPChatbot.Web.Services;

public sealed class ChatApiOptions
{
    public const string SectionName = "Api";
    public string BaseUrl { get; set; } = "https://localhost:7106";
}

public sealed record ChatApiResult(ChatResponse? Response, string? ErrorMessage);

/// <summary>
/// Server-side typed client for the backend API. Runs inside the Blazor Server circuit, so no API
/// endpoints, keys, or credentials are exposed to the browser.
/// </summary>
public sealed class ChatApiClient(HttpClient http, ILogger<ChatApiClient> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<ChatApiResult> SendAsync(ChatRequest request, string endUserKey, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/chat") { Content = JsonContent.Create(request, options: Json) };
            message.Headers.Add("X-End-User-Key", endUserKey);
            using var response = await http.SendAsync(message, cancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new ChatApiResult(null, "You're sending messages too quickly. Please wait a moment and try again.");
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                return new ChatApiResult(null, "Your message could not be processed. Please shorten it and try again.");
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Chat API returned {Status}.", (int)response.StatusCode);
                return new ChatApiResult(null, "The assistant is temporarily unavailable. Please try again shortly.");
            }

            return new ChatApiResult(await response.Content.ReadFromJsonAsync<ChatResponse>(Json, cancellationToken), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Chat API call failed.");
            return new ChatApiResult(null, "The assistant is temporarily unavailable. Please try again shortly.");
        }
    }

    public async Task<string?> NewConversationAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.PostAsync("api/chat/new", null, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadFromJsonAsync<NewConversationResponse>(Json, cancellationToken);
            return body?.ConversationId;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Unable to start a new conversation; a new one will be created on the next message.");
            return null;
        }
    }
}
