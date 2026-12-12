using System.IO;
using System.Net.Http;

using System.Security.Cryptography;
using System.Text;

namespace MyAiAssistant.Services.Account;

/// <summary>
/// Proof Key for Code Exchange (RFC 7636), used when the browser hands the sign-in code back to the
/// app. The verifier stays in this process; only its S256 digest ever reaches the address bar.
/// </summary>
public static class AccountPkce
{
    public sealed record Pair(string Verifier, string Challenge);

    public static Pair Create()
    {
        var verifier = AccountIds.Base64Url(RandomNumberGenerator.GetBytes(32));
        return new Pair(verifier, Challenge(verifier));
    }

    public static string Challenge(string verifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verifier);
        return AccountIds.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    }

    public static string CreateState() => AccountIds.Base64Url(RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// Reads <c>code</c>/<c>state</c>/<c>error</c> out of a redirect. Accepts a whole URL, a bare
    /// query, or the fragment form Supabase uses for implicit grants. Returns false when there is
    /// nothing to act on, so a stray browser callback cannot be mistaken for a sign-in.
    /// </summary>
    public static bool TryReadCallback(string? callback, out string? code, out string? state, out string? error)
    {
        code = null;
        state = null;
        error = null;
        if (string.IsNullOrWhiteSpace(callback)) return false;

        var hash = callback.IndexOf('#');
        var queryStart = callback.IndexOf('?');
        var payload = queryStart >= 0 ? callback[(queryStart + 1)..] : callback;
        if (hash > payload.Length) hash = -1;
        var fragment = hash >= 0 ? callback[(hash + 1)..] : null;

        ReadPairs(payload, ref code, ref state, ref error);
        if (fragment is not null) ReadPairs(fragment, ref code, ref state, ref error);

        return code is not null || error is not null;
    }

    private static void ReadPairs(string payload, ref string? code, ref string? state, ref string? error)
    {
        foreach (var pair in payload.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0) continue;
            var key = pair[..separator];
            var value = Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
            switch (key)
            {
                case "code": code = value; break;
                case "state": state = value; break;
                case "error": error = value; break;
            }
        }
    }

    /// <summary>
    /// The sign-in URL. The state must come back unchanged; a mismatch is rejected before any token
    /// exchange, because it means the code belongs to a different browser session.
    /// </summary>
    public static string BuildAuthorizeUrl(string baseUrl, string apiKey, string redirectTo, string state, string challenge)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        var root = baseUrl.TrimEnd('/');
        var query = string.Join('&',
            "provider=" + Uri.EscapeDataString("email"),
            "redirect_to=" + Uri.EscapeDataString(redirectTo),
            "code_challenge=" + Uri.EscapeDataString(challenge),
            "code_challenge_method=S256",
            "state=" + Uri.EscapeDataString(state),
            "apikey=" + Uri.EscapeDataString(apiKey));
        return root + "/authorize?" + query;
    }
}
