using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Core.Services;

public static class ChatRequestValidator
{
    /// <summary>Returns validation errors keyed by field; empty when the request is valid.</summary>
    public static Dictionary<string, string[]> Validate(ChatRequest? request, ChatOptions options)
    {
        var errors = new Dictionary<string, string[]>();
        if (request is null)
        {
            errors["body"] = ["A JSON request body is required."];
            return errors;
        }

        var message = request.Message?.Trim() ?? string.Empty;
        if (message.Length == 0)
        {
            errors[nameof(ChatRequest.Message)] = ["Message is required."];
        }
        else if (message.Length > options.MaxMessageLength)
        {
            errors[nameof(ChatRequest.Message)] = [$"Message must be {options.MaxMessageLength} characters or fewer."];
        }
        else if (message.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
        {
            errors[nameof(ChatRequest.Message)] = ["Message contains unsupported control characters."];
        }

        if (request.ConversationId is { Length: > 0 } id && (id.Length > 64 || !id.All(char.IsAsciiLetterOrDigit)))
        {
            errors[nameof(ChatRequest.ConversationId)] = ["ConversationId is invalid."];
        }

        if (request.PreferredLanguage is { Length: > 0 } lang &&
            (lang.Length > 16 || !lang.All(c => char.IsAsciiLetter(c) || c == '-' || c == '_')))
        {
            errors[nameof(ChatRequest.PreferredLanguage)] = ["PreferredLanguage must be 'auto' or a language code such as 'es'."];
        }

        return errors;
    }
}
