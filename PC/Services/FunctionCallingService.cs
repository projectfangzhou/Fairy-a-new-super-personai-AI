using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyAiAssistant.Models;

namespace MyAiAssistant.Services;

/// <summary>
/// Wraps LLM streaming with Function Calling support.
/// Sends tools to the LLM, executes any tool calls, feeds results back,
/// and streams the final answer.
/// </summary>
public class FunctionCallingService
{
    private readonly ILlmService _llm;
    private readonly ToolRegistry _tools;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log");
    private const int MaxToolRounds = 12;

    // Only the fields that belong to a given role are sent: an ordinary message has no
    // tool_calls / tool_call_id, while a tool result has no content-less assistant shape.
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool HasTools => _tools.GetAll().Any();

    public FunctionCallingService(ILlmService llm, ToolRegistry tools)
    {
        _llm = llm;
        _tools = tools;
    }

    /// <summary>
    /// Chat with function calling. If the LLM requests tool calls,
    /// execute them automatically and loop until a final answer is produced.
    /// Returns the final answer via streaming.
    /// </summary>
    public async IAsyncEnumerable<string> ChatWithToolsAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        string endpoint,
        string model,
        string? apiKey = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!HasTools)
        {
            // No tools registered, fall through to plain chat
            await foreach (var chunk in _llm.StreamChatAsync(history, userPrompt, endpoint, model, apiKey, ct))
                yield return chunk;
            yield break;
        }

        // Build initial messages
        var messages = new List<LoopMessage>();
        messages.AddRange(history.Where(m => !string.IsNullOrWhiteSpace(m.Content)).TakeLast(20)
            .Select(m => new LoopMessage { Role = m.Role, Content = m.Content }));
        messages.Add(new LoopMessage { Role = "user", Content = userPrompt });

        for (int round = 0; round < MaxToolRounds; round++)
        {
            // Make non-streaming request to check for tool_calls
            var (content, toolCalls, reasoning) = await CallLlmWithToolsAsync(messages, endpoint, model, apiKey, ct);

            if (toolCalls == null || toolCalls.Count == 0)
            {
                // No tool calls — this is the final answer, stream it
                foreach (var c in content)
                    yield return c;
                yield break;
            }

            // OpenAI-compatible providers (DeepSeek, Kimi, OpenAI) require the assistant turn to
            // carry the tool_calls it asked for and every tool result to name the call it answers.
            // Sending only a text placeholder and a bare `tool` message is a 400 on the next round:
            // the tool would run, but the model would never see its result. Ids are generated only
            // when a provider omits them, and the same id is used on the assistant and tool side.
            var calls = toolCalls.Select((tc, index) => new ApiToolCall
            {
                Id = string.IsNullOrWhiteSpace(tc.Id) ? $"call_{round}_{index}" : tc.Id,
                Function = new ApiFunction { Name = tc.Name, Arguments = tc.Arguments }
            }).ToList();
            messages.Add(new LoopMessage
            {
                Role = "assistant",
                Content = content.Length > 0 ? string.Join(" ", content) : null,
                // Thinking models require the reasoning block to be echoed back unchanged when
                // the assistant turn also carries tool_calls. Non-thinking models do not return it.
                ReasoningContent = string.IsNullOrWhiteSpace(reasoning) ? null : reasoning,
                ToolCalls = calls
            });

            // Execute each tool call and add results
            for (var i = 0; i < toolCalls.Count; i++)
            {
                var tc = toolCalls[i];
                Log($"Tool call: {tc.Name}({tc.Arguments})");
                var result = await _tools.ExecuteToolCallAsync(tc.Name, tc.Arguments, ct);
                Log($"Tool result: {result[..Math.Min(200, result.Length)]}");

                messages.Add(new LoopMessage
                {
                    Role = "tool",
                    Content = result,
                    ToolCallId = calls[i].Id
                });
            }
        }

        // The loop only ends here when every round asked for another tool. Ask once more with
        // tools disabled so the model has to answer in text; the tool history is still valid
        // context (each assistant tool_calls turn is followed by its tool messages).
        var (finalContent, _, _) = await CallLlmWithToolsAsync(
            messages, endpoint, model, apiKey, ct, includeTools: false);
        if (finalContent.Length > 0)
        {
            foreach (var c in finalContent)
                yield return c;
            yield break;
        }

        yield return "工具调用次数已达上限，模型没有给出最终回答。";
    }

    /// <summary>
    /// Make a single non-streaming call with tools. Returns content + any tool_calls.
    /// </summary>
    private async Task<(string[] Content, List<ToolCall>? ToolCalls, string? Reasoning)> CallLlmWithToolsAsync(
        List<LoopMessage> messages,
        string endpoint, string model, string? apiKey,
        CancellationToken ct,
        bool includeTools = true)
    {
        var contentParts = new List<string>();

        var payload = JsonSerializer.Serialize(new
        {
            model = string.IsNullOrWhiteSpace(model) ? "llama3" : model,
            messages,
            tools = includeTools
                ? _tools.GetAll().Select(t => new
                {
                    type = "function",
                    function = new
                    {
                        name = t.Name,
                        description = t.Description,
                        parameters = new
                        {
                            type = "object",
                            properties = t.Parameters.ToDictionary(p => p.Name, p => new { type = p.Type, description = p.Description }),
                            required = t.Parameters.Where(p => p.Required).Select(p => p.Name).ToList()
                        }
                    }
                }).ToList()
                : null,
            stream = false
        }, PayloadJson);

        var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Add("Authorization", $"Bearer {apiKey}");

        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            Log($"LLM error {resp.StatusCode}: {body}");
            return (new[] { $"Error: {resp.StatusCode}" }, null, null);
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var choice = root.GetProperty("choices")[0];
        var message = choice.GetProperty("message");

        // Content
        if (message.TryGetProperty("content", out var contentEl) && contentEl.ValueKind != JsonValueKind.Null)
        {
            var text = contentEl.GetString() ?? "";
            if (!string.IsNullOrEmpty(text)) contentParts.Add(text);
        }

        // Reasoning is only emitted by thinking models; keep it so it can be echoed back with
        // the assistant turn when that turn also carries tool_calls.
        string? reasoning = null;
        if (message.TryGetProperty("reasoning_content", out var reasoningEl) &&
            reasoningEl.ValueKind == JsonValueKind.String)
        {
            reasoning = reasoningEl.GetString();
        }

        // Tool calls
        List<ToolCall>? toolCalls = null;
        if (message.TryGetProperty("tool_calls", out var callsEl) &&
            callsEl.ValueKind == JsonValueKind.Array && callsEl.GetArrayLength() > 0)
        {
            toolCalls = new List<ToolCall>();
            foreach (var call in callsEl.EnumerateArray())
            {
                var fn = call.GetProperty("function");
                toolCalls.Add(new ToolCall
                {
                    Id = call.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                    Name = fn.GetProperty("name").GetString() ?? "",
                    Arguments = fn.GetProperty("arguments").GetString() ?? "{}"
                });
            }
        }

        return (contentParts.ToArray(), toolCalls, reasoning);
    }

    private static void Log(string msg)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] [FC] {msg}\n"); } catch { }
    }

    public class ToolCall
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Arguments { get; set; } = "{}";
    }

    /// <summary>
    /// One message in the tool loop. The wire shape differs by role, so each field is emitted
    /// only when it has a value: assistant tool_calls turns carry `tool_calls` (and possibly
    /// `reasoning_content`), tool results carry `tool_call_id`, plain turns carry just role+content.
    /// </summary>
    private sealed class LoopMessage
    {
        [JsonPropertyName("role")] public required string Role { get; init; }
        [JsonPropertyName("content")] public string? Content { get; init; }
        [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; init; }
        [JsonPropertyName("tool_calls")] public List<ApiToolCall>? ToolCalls { get; init; }
        [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; init; }
    }

    private sealed class ApiToolCall
    {
        [JsonPropertyName("id")] public required string Id { get; init; }
        [JsonPropertyName("type")] public string Type { get; init; } = "function";
        [JsonPropertyName("function")] public required ApiFunction Function { get; init; }
    }

    private sealed class ApiFunction
    {
        [JsonPropertyName("name")] public required string Name { get; init; }
        [JsonPropertyName("arguments")] public required string Arguments { get; init; }
    }
}
