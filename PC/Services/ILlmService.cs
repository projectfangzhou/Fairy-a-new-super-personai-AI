using MyAiAssistant.Models;

namespace MyAiAssistant.Services;

/// <summary>
///     Why a stream produced no answer, or null when it did.
///
///     A provider error response ends the stream without throwing (the old code just stopped), so a
///     caller holding an empty sequence could not tell "the key expired" from "the model had nothing
///     to say" — and said nothing either way. Pass one of these in when the difference matters.
/// </summary>
public sealed class LlmStreamOutcome
{
    public string? Failure { get; set; }
}

public interface ILlmService
{
    IAsyncEnumerable<string> StreamChatAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        string endpoint,
        string model,
        string? apiKey = null,
        CancellationToken ct = default);

    /// <summary>
    ///     The same stream, with <paramref name="outcome"/> told why nothing came back. Required
    ///     rather than optional so that the five-argument call keeps binding to the plain overload.
    /// </summary>
    IAsyncEnumerable<string> StreamChatAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        string endpoint,
        string model,
        LlmStreamOutcome outcome,
        string? apiKey = null,
        CancellationToken ct = default);

    /// <summary>Stream chat with automatic fallback to backup model on error.</summary>
    IAsyncEnumerable<string> StreamChatWithFallbackAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        CancellationToken ct = default);
}
