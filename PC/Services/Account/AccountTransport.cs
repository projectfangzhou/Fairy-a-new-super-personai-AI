using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace MyAiAssistant.Services.Account;

/// <summary>
/// The transport abstraction the account client talks to. It exists so the rules — the
/// verification gate, revocation, the refusal text — can be exercised without a project, an API key
/// or a network. Keep this file dependency-free: other features (the sync engine's https guard) link
/// it without pulling the whole account client in.
/// </summary>
public interface IAccountTransport
{
    /// <summary>
    /// POSTs <paramref name="jsonBody"/> to <paramref name="path"/> (relative to the auth base URL)
    /// and returns the status and body. Never throws for an HTTP error status; throws only when the
    /// request could not be made at all.
    /// </summary>
    Task<AccountHttpResult> PostAsync(string path, string jsonBody, string? accessToken,
        CancellationToken cancellationToken = default);

    Task<AccountHttpResult> GetAsync(string path, string? accessToken,
        CancellationToken cancellationToken = default);

    Task<AccountHttpResult> DeleteAsync(string path, string? accessToken,
        CancellationToken cancellationToken = default);
}

public sealed record AccountHttpResult(int StatusCode, string Body)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public override string ToString() => $"HTTP {StatusCode}";
}

/// <summary>
/// The public Supabase project the product website and the desktop app share. The publishable
/// key only identifies the project to Supabase Auth; it is safe to ship and is not a secret.
/// A project of the user's own in config.json overrides both values.
/// </summary>
public static class AccountDefaults
{
    public const string AuthBaseUrl = "https://vsqczgvirrundhxeuhoo.supabase.co";
    public const string PublishableKey = "sb_publishable_aYhTwcTxy4omqEe3RaMJbA_7DRUDdFs";
}

/// <summary>
/// Where the project's auth settings come from: config.json, so a user can point the client at
/// their own Supabase project (or a compatible one) without a rebuild. With nothing configured
/// the client falls back to the same public project as the website, so the shared email identity
/// works out of the box; an explicit pair of values in config.json replaces the default.
/// </summary>
public static class AccountSettings
{
    public static (string? BaseUrl, string? ApiKey) Read(string? configPath = null)
    {
        var fallback = (AccountDefaults.AuthBaseUrl, AccountDefaults.PublishableKey);
        try
        {
            var path = configPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            if (!File.Exists(path)) return fallback;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (!document.RootElement.TryGetProperty("Account", out var account)) return fallback;
            if (account.ValueKind != JsonValueKind.Object) return fallback;

            var baseUrl = account.TryGetProperty("AuthBaseUrl", out var u) ? u.GetString() : null;
            var apiKey = account.TryGetProperty("PublishableKey", out var k) ? k.GetString() : null;
            return (string.IsNullOrWhiteSpace(baseUrl) ? fallback.Item1 : baseUrl!.Trim(),
                    string.IsNullOrWhiteSpace(apiKey) ? fallback.Item2 : apiKey!.Trim());
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return fallback;
        }
    }

    /// <summary>
    /// The address a real project always answers from. It is only a sanity check for a hand-typed
    /// URL, not a whitelist: a self-hosted Supabase on the user's own domain is a normal choice.
    /// </summary>
    public static bool LooksLikeHttps(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Rejects http:// for anything but loopback, so a password never crosses a LAN in clear.</summary>
    public static bool TransportIsSafe(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        return uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }

    public static bool IsLoopback(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback;
}