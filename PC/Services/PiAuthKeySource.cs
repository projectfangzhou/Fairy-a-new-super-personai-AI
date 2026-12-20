using System.IO;
using System.Linq;
using System.Text.Json;

namespace MyAiAssistant.Services;

/// <summary>
/// Reads the API key Pi already stored for a provider, so the desktop app can use the same login
/// when its own main-model key is left empty. This is a read-only key source: config.json remains
/// the only place the app writes credentials.
///
/// Everything here is best-effort and side-effect free. A missing file, malformed JSON or an
/// unrecognised endpoint yields <c>null</c>; the app then behaves exactly as if no fallback existed.
/// </summary>
public static class PiAuthKeySource
{
    /// <summary>Environment variable Pi uses to relocate its agent directory.</summary>
    public const string AgentDirEnvVar = "PI_CODING_AGENT_DIR";

    /// <summary>
    /// Pi provider ids keyed by the exact BaseUrl host they serve. The host decides, never the
    /// app's display name: a custom proxy host must not be guessed at from "DeepSeek" or "Kimi".
    /// </summary>
    private static readonly Dictionary<string, string[]> HostProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek.com"] = ["deepseek"],
        ["api.deepseek.com"] = ["deepseek"],
        // Pi's two Moonshot providers are different regions with different credentials:
        // moonshotai-cn serves api.moonshot.cn, moonshotai serves api.moonshot.ai. Using an
        // international key against the CN endpoint (or the reverse) is a 401, so the host is
        // matched exactly and the two are never mixed.
        ["api.moonshot.cn"] = ["moonshotai-cn"],
        ["api.moonshot.ai"] = ["moonshotai"],
        ["api.xiaomimimo.com"] = ["xiaomi"],
        ["token-plan-cn.xiaomimimo.com"] = ["xiaomi"],
        ["api.xiaomi.com"] = ["xiaomi"],
        ["open.bigmodel.cn"] = ["zai"],
        ["openrouter.ai"] = ["openrouter"],
        ["api.openai.com"] = ["openai"],
        ["generativelanguage.googleapis.com"] = ["google"],
        ["api.groq.com"] = ["groq"],
        ["api.mistral.ai"] = ["mistral"],
        ["api.x.ai"] = ["xai"],
        ["integrate.api.nvidia.com"] = ["nvidia"],
        ["api.anthropic.com"] = ["anthropic"],
        ["api.kimi.com"] = ["kimi-coding"],
    };

    /// <summary>
    /// App provider names (including the labels the setup wizard writes) mapped to Pi provider ids.
    /// Only consulted when the config has no BaseUrl at all.
    /// </summary>
    private static readonly Dictionary<string, string[]> ProviderNameMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // The app's Kimi preset is the CN endpoint; an international login must be paired with
        // the api.moonshot.ai BaseUrl instead of being guessed from the "Kimi" label.
        ["Kimi"] = ["moonshotai-cn"],
        ["Kimi (月之暗面)"] = ["moonshotai-cn"],
        ["Moonshot"] = ["moonshotai-cn", "moonshotai"],
        ["Kimi Coding"] = ["kimi-coding"],
        ["DeepSeek"] = ["deepseek"],
        ["MiMo"] = ["xiaomi"],
        ["MiMo (小米)"] = ["xiaomi"],
        ["MiMo TokenPlan (小米)"] = ["xiaomi"],
        ["OpenAI"] = ["openai"],
        ["OpenRouter"] = ["openrouter"],
        ["Groq"] = ["groq"],
        ["Mistral"] = ["mistral"],
        ["xAI"] = ["xai"],
        ["Google Gemini"] = ["google"],
        ["Google"] = ["google"],
        ["智谱 GLM"] = ["zai"],
        ["Zhipu"] = ["zai"],
        ["NVIDIA NIM"] = ["nvidia"],
        ["NVIDIA"] = ["nvidia"],
        ["Anthropic"] = ["anthropic"],
        ["Claude"] = ["anthropic"],
    };

    private static readonly HashSet<string> KnownProviderIds = new(
        HostProviders.Values.SelectMany(ids => ids), StringComparer.OrdinalIgnoreCase);

    /// <summary>Path of Pi's auth file, honouring <c>PI_CODING_AGENT_DIR</c> when it is set.</summary>
    public static string GetAuthPath()
    {
        var agentDir = Environment.GetEnvironmentVariable(AgentDirEnvVar);
        if (string.IsNullOrWhiteSpace(agentDir))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
                home = Environment.GetEnvironmentVariable("HOME") ?? "";
            agentDir = string.IsNullOrWhiteSpace(home)
                ? Path.Combine(".pi", "agent")
                : Path.Combine(home, ".pi", "agent");
        }

        return Path.Combine(agentDir.Trim(), "auth.json");
    }

    /// <summary>
    /// Parses Pi's auth.json into provider id → API key. Only entries of type <c>api_key</c> with a
    /// non-empty <c>key</c> participate; OAuth logins and malformed input yield an empty map.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseAuthJson(string? json)
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return keys;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return keys;

            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                if (!entry.Value.TryGetProperty("type", out var typeElement) ||
                    typeElement.ValueKind != JsonValueKind.String ||
                    !string.Equals(typeElement.GetString(), "api_key", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!entry.Value.TryGetProperty("key", out var keyElement) ||
                    keyElement.ValueKind != JsonValueKind.String)
                    continue;

                var key = keyElement.GetString();
                if (string.IsNullOrWhiteSpace(key)) continue;
                keys[entry.Name] = key.Trim();
            }
        }
        catch (JsonException)
        {
            // A broken auth file is just "no fallback", never a crash on the app's config path.
        }
        catch (Exception)
        {
            keys.Clear();
        }

        return keys;
    }

    /// <summary>
    /// Picks the key for one endpoint from an already-parsed auth map. The BaseUrl host must match a
    /// known Pi provider; only when BaseUrl is absent does the provider name decide. Returns null
    /// for unknown/custom hosts and when no matching entry exists.
    /// </summary>
    public static string? MatchProviderKey(
        string? baseUrl,
        string? provider,
        IReadOnlyDictionary<string, string> apiKeys)
    {
        if (apiKeys is null || apiKeys.Count == 0) return null;

        string[] candidates;
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)) return null;
            var host = uri.Host.TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0 || !HostProviders.TryGetValue(host, out var hostCandidates)) return null;
            candidates = hostCandidates;
        }
        else
        {
            candidates = ProviderCandidates(provider);
        }

        foreach (var candidate in candidates)
        {
            if (apiKeys.TryGetValue(candidate, out var key) && !string.IsNullOrWhiteSpace(key))
                return key;
        }

        return null;
    }

    /// <summary>
    /// Reads Pi's auth file and returns the key for the given app endpoint. Safe to call on every
    /// config load: any I/O or parse problem is reported as <c>null</c>, never thrown.
    /// </summary>
    public static string? GetApiKey(string? baseUrl, string? provider)
    {
        try
        {
            var authPath = GetAuthPath();
            if (!File.Exists(authPath)) return null;
            var keys = ParseAuthJson(File.ReadAllText(authPath));
            return MatchProviderKey(baseUrl, provider, keys);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string[] ProviderCandidates(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider)) return [];
        var trimmed = provider.Trim();
        if (ProviderNameMap.TryGetValue(trimmed, out var mapped)) return mapped;

        var normalized = trimmed.ToLowerInvariant();
        return KnownProviderIds.Contains(normalized) ? [normalized] : [];
    }
}
