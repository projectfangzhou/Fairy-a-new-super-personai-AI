// Tool-calling round trip against a strict OpenAI-compatible provider.
//
// DeepSeek, Kimi and OpenAI all require the assistant turn that asked for tools to carry
// `tool_calls`, and every `role: "tool"` message to name the call it answers with
// `tool_call_id`. Before this loop did that, the tool ran and then the next request was a 400,
// so the model never saw the result (and `fairy_code` could never report its task id).
//
// The fake provider validates that shape on every request and answers with the same error a
// strict provider would, so the checks below fail if the wire format regresses.
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyAiAssistant.Models;
using MyAiAssistant.Services;
using MyAiAssistant.Services.Http;

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

static string? Validate(JsonElement root)
{
    if (!root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
        return "messages must be an array";

    var pending = new HashSet<string>(StringComparer.Ordinal);
    foreach (var message in messages.EnumerateArray())
    {
        var role = message.TryGetProperty("role", out var roleEl) ? roleEl.GetString() : null;
        if (role == "assistant")
        {
            pending.Clear();
            if (!message.TryGetProperty("tool_calls", out var toolCalls) || toolCalls.ValueKind == JsonValueKind.Null)
                continue;
            if (toolCalls.ValueKind != JsonValueKind.Array) return "tool_calls must be an array";
            foreach (var call in toolCalls.EnumerateArray())
            {
                if (!call.TryGetProperty("id", out var idEl) || string.IsNullOrWhiteSpace(idEl.GetString()))
                    return "assistant tool_call missing id";
                if (!call.TryGetProperty("type", out var typeEl) || typeEl.GetString() != "function")
                    return "assistant tool_call type must be function";
                if (!call.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object)
                    return "assistant tool_call missing function";
                if (string.IsNullOrWhiteSpace(fn.GetProperty("name").GetString()))
                    return "assistant tool_call missing function name";
                if (!fn.TryGetProperty("arguments", out var argsEl) || argsEl.ValueKind != JsonValueKind.String)
                    return "assistant tool_call arguments must be a string";
                if (!pending.Add(idEl.GetString()!)) return "duplicate tool_call id";
            }
        }
        else if (role == "tool")
        {
            if (!message.TryGetProperty("tool_call_id", out var idEl) || string.IsNullOrWhiteSpace(idEl.GetString()))
                return "tool message missing tool_call_id";
            if (!pending.Remove(idEl.GetString()!))
                return "tool_call_id not found";
        }
        else
        {
            pending.Clear();
        }
    }

    return null;
}

static HttpResponseData Text(string text) => new(200, JsonSerializer.Serialize(new
{
    choices = new[] { new { message = new { role = "assistant", content = text } } }
}), "application/json");

static HttpResponseData ToolCalls(params (string Id, string Name, string Args)[] calls) => new(200, JsonSerializer.Serialize(new
{
    choices = new[]
    {
        new
        {
            message = new
            {
                role = "assistant",
                content = (string?)null,
                tool_calls = calls.Select(c => new
                {
                    id = c.Id,
                    type = "function",
                    function = new { name = c.Name, arguments = c.Args }
                }).ToArray()
            }
        }
    }
}), "application/json");

var requests = new List<(string Path, JsonElement Root)>();
var gate = new object();

var server = new LocalHttpServer(async request =>
{
    JsonElement root;
    using (var doc = JsonDocument.Parse(request.Body)) root = doc.RootElement.Clone();

    int index;
    lock (gate)
    {
        index = requests.Count(r => r.Path == request.Path);
        requests.Add((request.Path, root));
    }

    var invalid = Validate(root);
    if (invalid is not null)
    {
        return new HttpResponseData(400,
            JsonSerializer.Serialize(new { error = new { message = invalid } }), "application/json");
    }

    var toolContents = root.GetProperty("messages").EnumerateArray()
        .Where(m => m.TryGetProperty("role", out var r) && r.GetString() == "tool")
        .Select(m => m.GetProperty("content").GetString() ?? "")
        .ToList();

    return request.Path switch
    {
        "/single" => index == 0
            ? ToolCalls(("call_1", "echo", "{\"text\":\"hi\"}"))
            : Text("final:" + string.Join("|", toolContents)),
        "/parallel" => index == 0
            ? ToolCalls(("call_a", "echo", "{\"text\":\"A\"}"), ("call_b", "echo", "{\"text\":\"B\"}"))
            : Text("final:" + string.Join("|", toolContents)),
        "/noid" => index == 0
            ? ToolCalls(("", "echo", "{\"text\":\"anon\"}"))
            : Text("final:" + string.Join("|", toolContents)),
        "/unknown" => index == 0
            ? ToolCalls(("call_x", "missing_tool", "{}"))
            : Text("final:" + string.Join("|", toolContents)),
        "/exhaust" => index < 12
            ? ToolCalls(($"call_{index}", "echo", "{\"text\":\"loop\"}"))
            : Text("loop done"),
        _ => new HttpResponseData(404, "{\"error\":{\"message\":\"no such scenario\"}}", "application/json")
    };
});

Assert(server.Start(0, IPAddress.Loopback), "the fake provider binds on loopback");
var baseUrl = $"http://127.0.0.1:{server.Port}";

async Task<string> Run(string path)
{
    var tools = new ToolRegistry();
    tools.Register(new EchoTool());
    var service = new FunctionCallingService(new NeverLlm(), tools);
    var chunks = new List<string>();
    await foreach (var chunk in service.ChatWithToolsAsync(
        Array.Empty<ChatMessage>(), "do it", baseUrl + path, "test-model", "test-key"))
    {
        chunks.Add(chunk);
    }
    return string.Concat(chunks);
}

try
{
    // --- single tool call: the result goes back with the id of the call it answers ----------
    var single = await Run("/single");
    Assert(single == "final:echo:hi", "tool result reaches the model and its final answer is returned");

    var singleRequests = requests.Where(r => r.Path == "/single").ToList();
    Assert(singleRequests.Count == 2, "one tool round plus one final answer means two provider calls");
    Assert(Validate(singleRequests[1].Root) is null, "the follow-up request passes strict tool-message validation");

    var messages = singleRequests[1].Root.GetProperty("messages").EnumerateArray().ToList();
    Assert(messages.Any(m => m.GetProperty("role").GetString() == "user" &&
                             m.GetProperty("content").GetString() == "do it"), "the user prompt is still in the request");
    var assistant = messages.First(m => m.GetProperty("role").GetString() == "assistant");
    Assert(assistant.TryGetProperty("tool_calls", out var sentCalls) && sentCalls.GetArrayLength() == 1,
        "assistant turn echoes the tool call it asked for");
    var sentCall = sentCalls[0];
    Assert(sentCall.GetProperty("id").GetString() == "call_1", "the original tool call id is preserved");
    Assert(sentCall.GetProperty("type").GetString() == "function", "the tool call type is function");
    Assert(sentCall.GetProperty("function").GetProperty("name").GetString() == "echo", "the tool name is preserved");
    Assert(sentCall.GetProperty("function").GetProperty("arguments").GetString() == "{\"text\":\"hi\"}",
        "the raw argument JSON is preserved");
    var toolMessage = messages.First(m => m.GetProperty("role").GetString() == "tool");
    Assert(toolMessage.GetProperty("tool_call_id").GetString() == "call_1",
        "the tool result is addressed to the call it answers");
    Assert(toolMessage.GetProperty("content").GetString() == "echo:hi", "the tool's own return value is sent back");

    // --- two calls in one turn: each result names its own call ---------------------------------
    var parallel = await Run("/parallel");
    Assert(parallel == "final:echo:A|echo:B", "both parallel tool results reach the model");
    var parallelRequests = requests.Where(r => r.Path == "/parallel").ToList();
    Assert(Validate(parallelRequests[1].Root) is null, "parallel tool results also pass strict validation");
    var parallelMessages = parallelRequests[1].Root.GetProperty("messages").EnumerateArray().ToList();
    var parallelAssistant = parallelMessages.First(m => m.GetProperty("role").GetString() == "assistant");
    Assert(parallelAssistant.GetProperty("tool_calls").GetArrayLength() == 2, "both tool calls are echoed back");
    var parallelToolIds = parallelMessages
        .Where(m => m.GetProperty("role").GetString() == "tool")
        .Select(m => m.GetProperty("tool_call_id").GetString())
        .ToArray();
    Assert(parallelToolIds.SequenceEqual(new[] { "call_a", "call_b" }), "each result carries its own matching id");

    // --- a provider that omits ids still gets a consistent pair ---------------------------------
    var noId = await Run("/noid");
    Assert(noId == "final:echo:anon", "tool call without a provider id still completes");
    var noIdSecond = requests.Where(r => r.Path == "/noid").ElementAt(1).Root;
    Assert(Validate(noIdSecond) is null, "a generated id keeps the assistant/tool pair valid");
    var noIdMessages = noIdSecond.GetProperty("messages").EnumerateArray().ToList();
    var generatedId = noIdMessages.First(m => m.GetProperty("role").GetString() == "assistant")
        .GetProperty("tool_calls")[0].GetProperty("id").GetString();
    Assert(!string.IsNullOrWhiteSpace(generatedId), "a missing id is replaced by a generated one");
    Assert(noIdMessages.First(m => m.GetProperty("role").GetString() == "tool")
               .GetProperty("tool_call_id").GetString() == generatedId,
        "the generated id matches on both sides");

    // --- an unknown tool returns an error string to the model, not an exception -----------------
    var unknown = await Run("/unknown");
    Assert(unknown.Contains("unknown function 'missing_tool'", StringComparison.Ordinal),
        "unknown tools are reported back as a tool result");

    // --- all rounds exhausted: one more call without tools forces a text answer -----------------
    var exhausted = await Run("/exhaust");
    Assert(exhausted == "loop done", "the fallback call produces a final text answer");
    var exhaustRequests = requests.Where(r => r.Path == "/exhaust").ToList();
    Assert(exhaustRequests.Count == 13, "12 tool rounds plus one final call without tools");
    Assert(!exhaustRequests[^1].Root.TryGetProperty("tools", out _),
        "the last-resort call omits tools so the model must answer");
    Assert(Validate(exhaustRequests[^1].Root) is null, "the accumulated tool history is valid on the final call");
    Assert(exhaustRequests[^1].Root.GetProperty("messages").EnumerateArray()
               .Count(m => m.GetProperty("role").GetString() == "tool") == 12,
        "all twelve tool results are still in the final request");
}
finally
{
    server.Stop();
}

Console.WriteLine($"All {checks} tool-calling checks passed.");
return 0;

sealed class EchoTool : ITool
{
    public string Name => "echo";
    public string Description => "Echo the given text back.";
    public List<ToolParameter> Parameters =>
    [
        new() { Name = "text", Type = "string", Description = "Text to echo", Required = true }
    ];
    public Task<string> ExecuteAsync(JsonObject args) =>
        Task.FromResult("echo:" + (args["text"]?.GetValue<string>() ?? ""));
}

sealed class NeverLlm : ILlmService
{
    public IAsyncEnumerable<string> StreamChatAsync(
        IEnumerable<ChatMessage> history, string userPrompt, string endpoint, string model,
        string? apiKey = null, CancellationToken ct = default)
        => throw new InvalidOperationException("the plain LLM path must not run while tools exist");

    public IAsyncEnumerable<string> StreamChatAsync(
        IEnumerable<ChatMessage> history, string userPrompt, string endpoint, string model,
        LlmStreamOutcome outcome, string? apiKey = null, CancellationToken ct = default)
        => throw new InvalidOperationException("the plain LLM path must not run while tools exist");

    public IAsyncEnumerable<string> StreamChatWithFallbackAsync(
        IEnumerable<ChatMessage> history, string userPrompt, CancellationToken ct = default)
        => throw new InvalidOperationException("the plain LLM path must not run while tools exist");
}
