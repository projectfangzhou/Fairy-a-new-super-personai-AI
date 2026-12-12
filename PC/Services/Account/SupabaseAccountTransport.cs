using System.IO;
using System.Net.Http;

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MyAiAssistant.Services.Account;

/// <summary>
/// The real transport: Supabase Auth over HTTPS. Only four shapes are used (password grant,
/// refresh, logout, user read), and none of them carries session content, sync indexes, storage
/// credentials or preferences — the checklist forbids writing any of that into the auth service.
///
/// An HTTP error status is returned, not thrown: "the server said 400 invalid_credentials" is a
/// normal answer here, and only a request that could not be made at all is an exception.
/// </summary>
public sealed class SupabaseAccountTransport : IAccountTransport, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _baseUrl;
    private readonly string _apiKey;

    public SupabaseAccountTransport(string baseUrl, string apiKey, HttpClient? http = null)
    {
        _baseUrl = (baseUrl ?? "").TrimEnd('/');
        _apiKey = apiKey ?? "";
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _ownsHttpClient = http is null;
    }

    public async Task<AccountHttpResult> PostAsync(string path, string jsonBody, string? accessToken,
        CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Post, path, jsonBody, accessToken, cancellationToken).ConfigureAwait(false);

    public async Task<AccountHttpResult> GetAsync(string path, string? accessToken,
        CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Get, path, null, accessToken, cancellationToken).ConfigureAwait(false);

    public async Task<AccountHttpResult> DeleteAsync(string path, string? accessToken,
        CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Delete, path, null, accessToken, cancellationToken).ConfigureAwait(false);

    private async Task<AccountHttpResult> SendAsync(HttpMethod method, string path, string? body,
        string? accessToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_baseUrl))
            throw new HttpRequestException("没有配置账号服务地址");

        using var request = new HttpRequestMessage(method, _baseUrl + "/auth/v1" + path);
        request.Headers.TryAddWithoutValidation("apikey", _apiKey);

        if (!string.IsNullOrWhiteSpace(accessToken))
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);

        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead,
            cancellationToken).ConfigureAwait(false);

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return new AccountHttpResult((int)response.StatusCode, text);
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }
}
