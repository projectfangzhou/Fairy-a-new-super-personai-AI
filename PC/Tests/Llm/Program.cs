using System.IO;
using System.Net;
using System.Text;
using MyAiAssistant.Models;
using MyAiAssistant.Services;
using MyAiAssistant.Services.Http;

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

const string SseOk =
    "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\n" +
    "data: {\"choices\":[{\"delta\":{\"content\":\"，世界\"}}]}\n\n" +
    "data: [DONE]\n\n";

var server = new LocalHttpServer(async request =>
{
    var path = request.Path;
    return path switch
    {
        "/ok" => new HttpResponseData(200, SseOk, "text/event-stream"),
        "/401" => new HttpResponseData(401,
            "{\"error\":{\"message\":\"invalid api key provided\"}}", "application/json"),
        "/429" => new HttpResponseData(429,
            "{\"message\":\"rate limit reached\"}", "application/json"),
        "/html-error" => new HttpResponseData(502, "<html><body>Bad Gateway</body></html>", "text/html"),
        // A 200 that is not an event stream at all: no chunks, nothing to show.
        "/not-a-stream" => new HttpResponseData(200, "{\"ok\":true}", "application/json"),
        // A stream of chunks that cannot be read: bytes arrived, none of them usable.
        "/unreadable-chunks" => new HttpResponseData(200,
            "data: {\"broken\":\n\ndata: also-not-json\n\ndata: [DONE]\n\n", "text/event-stream"),
        _ => new HttpResponseData(404, "{\"message\":\"no such scenario\"}", "application/json")
    };
});

Assert(server.Start(0, IPAddress.Loopback), "the fake provider binds on loopback");
var baseUrl = $"http://127.0.0.1:{server.Port}";

var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
var backup = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;

void PointAt(string primaryPath, string? fallbackPath = null, string? fallbackKey = null)
{
    var config = new AppConfig();
    config.LLM.BaseUrl = baseUrl + primaryPath;
    config.LLM.Model = "test-model";
    if (fallbackPath is not null)
    {
        config.FallbackLLM.BaseUrl = baseUrl + fallbackPath;
        config.FallbackLLM.Model = "backup-model";
        config.FallbackLLM.ApiKey = fallbackKey ?? "backup-key";
    }

    ConfigManager.Save(config);
}

async Task<List<string>> Drain(IAsyncEnumerable<string> stream)
{
    var chunks = new List<string>();
    await foreach (var chunk in stream) chunks.Add(chunk);
    return chunks;
}

try
{
    var llm = new LlmService();

    // --- 正常：内容按顺序流出来，不算失败 ---
    {
        PointAt("/ok");
        var outcome = new LlmStreamOutcome();
        var chunks = await Drain(llm.StreamChatAsync([], "你好", baseUrl + "/ok", "test-model", outcome));
        Assert(chunks.Count == 2, "both deltas arrive");
        Assert(chunks[0] == "你好" && chunks[1] == "，世界", "the deltas arrive in order and intact");
        Assert(outcome.Failure is null, "a stream that produced text is not marked as failed");
    }

    // --- 401：不抛异常，但必须把原因交出来 ---
    {
        PointAt("/401");
        var outcome = new LlmStreamOutcome();
        var chunks = await Drain(llm.StreamChatAsync([], "你好", baseUrl + "/401", "test-model", outcome));
        Assert(chunks.Count == 0, "an error response yields no text");
        Assert(outcome.Failure is not null, "an error response is not reported as an empty answer");
        Assert(outcome.Failure!.Contains("401", StringComparison.Ordinal), "the status code is carried");
        Assert(outcome.Failure!.Contains("invalid api key", StringComparison.Ordinal),
            "the provider's own explanation is carried: " + outcome.Failure);
    }

    // --- 非 JSON 的错误体不回显，但状态码还在 ---
    {
        var outcome = new LlmStreamOutcome();
        await Drain(llm.StreamChatAsync([], "你好", baseUrl + "/html-error", "test-model", outcome));
        Assert(outcome.Failure!.Contains("502", StringComparison.Ordinal), "an HTML error page still reports the status");
        Assert(!outcome.Failure!.Contains("<html", StringComparison.Ordinal),
            "an unrecognised body is not echoed back: " + outcome.Failure);
    }

    // --- 200 但没有可读内容 ---
    {
        var outcome = new LlmStreamOutcome();
        await Drain(llm.StreamChatAsync([], "你好", baseUrl + "/not-a-stream", "test-model", outcome));
        Assert(outcome.Failure is not null, "a 200 with no chunks is still reported");
        Assert(outcome.Failure!.Contains("没有返回任何内容", StringComparison.Ordinal),
            "and it says the model returned nothing: " + outcome.Failure);
    }

    // --- 有字节但一块都读不出来 ---
    {
        var outcome = new LlmStreamOutcome();
        await Drain(llm.StreamChatAsync([], "你好", baseUrl + "/unreadable-chunks", "test-model", outcome));
        Assert(outcome.Failure is not null && outcome.Failure!.Contains("无法识别", StringComparison.Ordinal),
            "an unusable stream names that instead of claiming the model was silent: " + outcome.Failure);
    }

    // --- 用户可见的那条：主模型失败且没有备用模型，界面不能再是一片空白 ---
    {
        PointAt("/401");
        var messages = await Drain(llm.StreamChatWithFallbackAsync([], "你好"));
        Assert(messages.Count == 1, "exactly one message, not silence");
        Assert(messages[0].Contains("401", StringComparison.Ordinal), "it carries the status: " + messages[0]);
        Assert(messages[0].Contains("invalid api key", StringComparison.Ordinal),
            "it carries the provider's words: " + messages[0]);
        Assert(messages[0].Contains("备用模型", StringComparison.Ordinal), "it points at the way out");
    }

    // --- 主模型失败、备用模型可用：真正的回答，而不是道歉 ---
    {
        PointAt("/401", "/ok");
        var messages = await Drain(llm.StreamChatWithFallbackAsync([], "你好"));
        Assert(messages.Count == 2, "the fallback model's answer arrives whole");
        Assert(string.Concat(messages) == "你好，世界", "and it is the fallback's text: " + string.Concat(messages));
    }

    // --- 两个都失败：两条原因都要说出来 ---
    {
        PointAt("/401", "/429");
        var messages = await Drain(llm.StreamChatWithFallbackAsync([], "你好"));
        Assert(messages.Count == 1, "one message, not silence");
        Assert(messages[0].Contains("401", StringComparison.Ordinal) &&
               messages[0].Contains("429", StringComparison.Ordinal),
            "both reasons are named: " + messages[0]);
        Assert(messages[0].Contains("rate limit reached", StringComparison.Ordinal),
            "the fallback's own explanation travels too: " + messages[0]);
    }
}
finally
{
    server.Stop();
    if (backup is null)
    {
        if (File.Exists(configPath)) File.Delete(configPath);
    }
    else File.WriteAllBytes(configPath, backup);
}

Console.WriteLine($"All {checks} LLM streaming checks passed.");
