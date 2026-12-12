using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FairyAI.Linux;

/// <summary>
/// One streaming chat turn against an OpenAI-compatible endpoint. It is the same wire format the
/// Windows client uses, so the user's provider configuration means the same thing on both, and the
/// check is "does the other side accept this shape", not "did this shell invent its own protocol".
/// </summary>
public interface IChatTransport
{
    /// <summary>Streams the assistant text. Yields each delta as it arrives.</summary>
    IAsyncEnumerable<string> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default);
}

public sealed record ChatRequest(string BaseUrl, string Model, string ApiKey, IReadOnlyList<ChatTurn> Turns,
    string UserText);

public sealed record ChatTurn(string Role, string Content);

public sealed class HttpChatTransport : IChatTransport
{
    private readonly HttpClient _http;

    public HttpChatTransport(HttpClient? http = null) =>
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

    public async IAsyncEnumerable<string> StreamAsync(ChatRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.BaseUrl) || string.IsNullOrWhiteSpace(request.Model) ||
            string.IsNullOrWhiteSpace(request.ApiKey))
        {
            yield return "还没有配置模型：先在设置里填好接口地址、模型名和 API key。";
            yield break;
        }

        var messages = request.Turns
            .Select(turn => new { role = turn.Role, content = turn.Content })
            .Append(new { role = "user", content = request.UserText })
            .ToArray();

        var body = JsonSerializer.Serialize(new
        {
            model = request.Model,
            messages,
            stream = true
        });

        using var message = new HttpRequestMessage(HttpMethod.Post, request.BaseUrl) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + request.ApiKey);

        HttpResponseMessage? response = null;
        string? failure = null;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The message has to say what was attempted, not just that something failed. The result
            // is yielded outside the catch: a catch block in an iterator cannot yield.
            failure = "请求模型失败：" + ex.Message + "。检查接口地址、网络和代理设置。";
        }

        if (failure is not null || response is null)
        {
            yield return failure ?? "请求模型失败：没有响应。";
            yield break;
        }

        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var trimmed = detail.Length > 300 ? detail[..300] : detail;
            yield return $"模型接口返回 HTTP {(int)response.StatusCode}：{trimmed}";
            response.Dispose();
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var payload = line[5..].Trim();
            if (payload == "[DONE]") break;

            string? delta = null;
            try
            {
                using var document = JsonDocument.Parse(payload);
                var choices = document.RootElement.TryGetProperty("choices", out var c) ? c : default;
                if (choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var first = choices[0];
                    if (first.TryGetProperty("delta", out var d) && d.TryGetProperty("content", out var content))
                        delta = content.GetString();
                }
            }
            catch (JsonException)
            {
                // A malformed keep-alive is not an answer; skip it rather than showing an error.
            }

            if (!string.IsNullOrEmpty(delta)) yield return delta;
        }

        response.Dispose();
    }
}

/// <summary>
/// The conversation as the UI holds it, kept apart from the window so the transcript rules (the
/// ones a user notices: what is sent, what is kept, what is dropped) can be tested headless.
/// </summary>
public sealed class ChatSession
{
    public const int MaxTurnsSent = 20;

    private readonly List<ChatTurn> _turns = new();

    public IReadOnlyList<ChatTurn> Turns => _turns;

    public void AddUser(string text) => _turns.Add(new ChatTurn("user", text));

    public void AddAssistant(string text) => _turns.Add(new ChatTurn("assistant", text));

    /// <summary>
    /// What is sent with a new question: the last few turns only. Sending the whole transcript would
    /// quietly cost the user tokens for context the model does not need.
    /// </summary>
    public IReadOnlyList<ChatTurn> ContextFor(string userText)
    {
        var recent = _turns.Count <= MaxTurnsSent
            ? _turns
            : _turns.Skip(_turns.Count - MaxTurnsSent);

        return recent
            .Where(turn => !string.Equals(turn.Content, userText, StringComparison.Ordinal) || turn.Role != "user")
            .ToArray();
    }

    public void Clear() => _turns.Clear();

    public string Transcript() => string.Join(Environment.NewLine,
        _turns.Select(turn => (turn.Role == "user" ? "你：" : "仙灵：") + turn.Content));
}