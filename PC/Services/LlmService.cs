using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using MyAiAssistant.Models;
using MyAiAssistant.Services.Http;

namespace MyAiAssistant.Services;

public class LlmService : ILlmService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log");

    public async IAsyncEnumerable<string> StreamChatAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        string endpoint,
        string model,
        string? apiKey = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in StreamChatAsync(history, userPrompt, endpoint, model, new LlmStreamOutcome(), apiKey, ct))
            yield return chunk;
    }

    /// <summary>
    ///     The one streaming loop. A provider error response ends the stream without throwing, so
    ///     "no exception and no chunks" is a failure that used to be indistinguishable from "the
    ///     model had nothing to say" — and both were shown to the user as nothing at all.
    /// </summary>
    public async IAsyncEnumerable<string> StreamChatAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        string endpoint,
        string model,
        LlmStreamOutcome outcome,
        string? apiKey = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // System prompt for Fairy AI
        var systemMessage = new { role = "system", content = "你是 Fairy，一个友善的 AI 助手。你运行在用户的 Windows 桌面上。你可以回答问题、提供建议、进行闲聊。对于你无法执行的操作（如打开文件、控制系统），请礼貌地说明并提供替代建议。回复简洁自然，像朋友对话一样。" };

        // Filter out empty messages, keep last 10 exchanges to avoid context bloat
        var historyMessages = history
            .Where(m => !string.IsNullOrWhiteSpace(m.Content))
            .Select(m => new { role = m.Role, content = m.Content })
            .ToList();

        // Limit history to last 20 messages (10 exchanges)
        if (historyMessages.Count > 20)
            historyMessages = historyMessages.Skip(historyMessages.Count - 20).ToList();

        var messages = new List<object> { systemMessage };
        messages.AddRange(historyMessages);

        // Only add userPrompt if it's not empty (to avoid duplicates)
        if (!string.IsNullOrWhiteSpace(userPrompt))
            messages.Add(new { role = "user", content = userPrompt });

        var payload = JsonSerializer.Serialize(new
        {
            model = string.IsNullOrWhiteSpace(model) ? "llama3" : model,
            messages,
            stream = true
        });

        Log($"LLM Request: model={model}, messages={messages.Count}");

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var errorBody = await resp.Content.ReadAsStringAsync(ct);
            Log($"LLM ERROR {resp.StatusCode}: {errorBody}");
            var status = string.IsNullOrWhiteSpace(resp.ReasonPhrase)
                ? $"HTTP {(int)resp.StatusCode}"
                : $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
            outcome.Failure = $"{status}：{ProviderFailure.Describe(errorBody)}";
            yield break;
        }

        Log("LLM Response OK, streaming...");

        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        int chunkCount = 0;
        int unreadableChunks = 0;
        bool anyText = false;
        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ")) continue;

            var data = line["data: ".Length..].Trim();
            if (data == "[DONE]") { Log("LLM [DONE] received"); break; }

            string? text = null;
            string? reasoning = null;
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.GetProperty("choices").GetArrayLength() > 0)
                {
                    var delta = doc.RootElement.GetProperty("choices")[0].GetProperty("delta");
                    if (delta.TryGetProperty("content", out var c))
                        text = c.GetString();
                    if (delta.TryGetProperty("reasoning_content", out var r))
                        reasoning = r.GetString();
                }
            }
            catch
            {
                // A chunk we cannot read is not a chunk we can ignore: if the whole stream turns
                // out to be unreadable the user gets nothing, and the reason has to travel.
                unreadableChunks++;
            }

            chunkCount++;
            if (chunkCount <= 5 || !string.IsNullOrEmpty(text))
                Log($"Chunk #{chunkCount}: content='{text}' reasoning='{reasoning?.Substring(0, Math.Min(30, reasoning?.Length ?? 0))}'");

            if (!string.IsNullOrEmpty(text))
            {
                anyText = true;
                yield return text;
            }
        }

        if (!anyText)
        {
            outcome.Failure ??= unreadableChunks > 0
                ? $"模型返回了 {unreadableChunks} 块无法识别的内容。"
                : "模型没有返回任何内容。";
        }

        Log($"LLM streaming done, {chunkCount} chunks total");
    }

    /// <summary>Stream chat with automatic fallback to backup model on error.</summary>
    public async IAsyncEnumerable<string> StreamChatWithFallbackAsync(
        IEnumerable<ChatMessage> history,
        string userPrompt,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var config = ConfigManager.Load();

        var primaryOutcome = new LlmStreamOutcome();
        var primaryResults = new List<string>();
        string? primaryException = null;
        try
        {
            await foreach (var chunk in StreamChatAsync(
                               history, userPrompt, config.LLM.BaseUrl, config.LLM.Model,
                               primaryOutcome, config.LLM.ApiKey, ct))
            {
                primaryResults.Add(chunk);
            }
        }
        catch (Exception ex)
        {
            Log($"Primary LLM failed: {ex.Message}");
            primaryException = ex.Message;
        }

        if (primaryResults.Count > 0)
        {
            foreach (var chunk in primaryResults)
                yield return chunk;
            yield break;
        }

        // Nothing came back. That is not the same as "the model said nothing": an HTTP error ends
        // the stream without throwing, which is how a 401 used to reach the user as an empty answer.
        var primaryReason = primaryException ?? primaryOutcome.Failure;

        var fallback = ConfigManager.GetFallbackLLMConfig();
        if (fallback is null)
        {
            yield return DescribeSilence(primaryReason, null);
            yield break;
        }

        Log($"Trying fallback LLM: {fallback.Provider} at {fallback.BaseUrl}");
        var fallbackOutcome = new LlmStreamOutcome();
        var fallbackResults = new List<string>();
        string? fallbackException = null;
        try
        {
            await foreach (var chunk in StreamChatAsync(
                               history, userPrompt, fallback.BaseUrl, fallback.Model,
                               fallbackOutcome, fallback.ApiKey, ct))
            {
                fallbackResults.Add(chunk);
            }
        }
        catch (Exception ex)
        {
            Log($"Fallback LLM also failed: {ex.Message}");
            fallbackException = ex.Message;
        }

        if (fallbackResults.Count > 0)
        {
            foreach (var chunk in fallbackResults)
                yield return chunk;
            yield break;
        }

        yield return DescribeSilence(primaryReason, fallbackException ?? fallbackOutcome.Failure);
    }

    /// <summary>
    ///     What to say when nothing came back. Naming the reason is the whole point: "请检查网络连接"
    ///     is the wrong advice for an expired key, an unknown model name or a rate limit — the three
    ///     failures that actually produce an empty stream.
    /// </summary>
    private static string DescribeSilence(string? primary, string? fallback)
    {
        if (fallback is not null)
            return $"抱歉，主模型和备用模型都无法响应。主模型：{primary ?? "没有返回内容"}；备用模型：{fallback}。";
        if (primary is not null)
            return $"抱歉，主模型响应失败：{primary}。请检查 API 配置，或设置备用模型。";
        return "抱歉，主模型没有返回任何内容。请检查 API 配置，或设置备用模型。";
    }

    private static void Log(string msg)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {msg}\n"); } catch { }
    }
}
