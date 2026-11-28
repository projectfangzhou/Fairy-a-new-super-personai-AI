using System.Text.Json;

namespace MyAiAssistant.Services.Http;

/// <summary>
///     Turns a provider's error response into one sentence a user can act on.
///
///     The body is the provider's own words, and that is the point: "HTTP 401" alone does not tell
///     anyone that the key expired. What must not travel is the request — headers and payloads can
///     carry the key itself — so a body that is not recognisable JSON (an HTML error page, a proxy
///     notice) is replaced with a neutral sentence rather than echoed.
/// </summary>
public static class ProviderFailure
{
    public static string Describe(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "服务未返回原因。";

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("message", out var nested) &&
                    nested.ValueKind == JsonValueKind.String)
                {
                    return Clip(nested.GetString());
                }

                if (error.ValueKind == JsonValueKind.String) return Clip(error.GetString());
            }

            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                return Clip(message.GetString());
        }
        catch (JsonException)
        {
            // See the summary: an unrecognised body may be a mirror of the request.
        }

        return "服务未返回可识别的原因。";
    }

    public static string Clip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "服务未返回原因。";
        var single = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return single.Length <= 200 ? single : single[..200] + "…";
    }
}
