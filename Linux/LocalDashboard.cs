using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FairyAI.Linux;

/// <summary>
/// The Linux client's local surface: what a desktop session can show and what a headless server can
/// still serve.
///
/// It is a small HTTP/1.1 server on a raw loopback socket rather than <c>HttpListener</c>. That class
/// needs the Windows HTTP Server API, and the Linux client has to work on a machine with no Windows
/// at all. A raw socket also makes the security surface explicit: the address is loopback, only GET
/// is accepted, and the token is checked in one place.
/// </summary>
public sealed class LocalDashboard : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<string> _statusJson;
    private CancellationTokenSource? _stop;
    private bool _disposed;

    public LocalDashboard(Func<string> statusJson, int port = 9881, string? token = null)
    {
        _statusJson = statusJson ?? throw new ArgumentNullException(nameof(statusJson));
        Port = port;
        Token = token ?? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public int Port { get; }

    /// <summary>
    /// A per-run secret in the URL. Without it the page is open to any local process and to any
    /// website that guesses the port; with it, the address has to be copied from the app.
    /// </summary>
    public string Token { get; }

    public string Url => $"http://127.0.0.1:{Port}/?t={Token}";

    public bool Running { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>
    /// Binds to loopback only. A failure (the port is taken) is reported, never silently retried on
    /// another port: a user who bookmarked the address would otherwise be looking at nothing.
    /// </summary>
    public bool Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            _listener.Start();
            _stop = new CancellationTokenSource();
            _ = Task.Run(() => AcceptAsync(_stop.Token));
            Running = true;
            LastError = null;
            return true;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
        {
            LastError = $"本地看板没能监听 127.0.0.1:{Port}：{ex.Message}。换一个端口再试。";
            Running = false;
            return false;
        }
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleAsync(client, cancellationToken), cancellationToken);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, cancellationToken).ConfigureAwait(false);
                if (request is null) return;

                var (method, target) = request.Value;

                // Only the two methods a status page needs. A read-only surface has no business
                // accepting POST from whatever else is running on the machine.
                if (method is not ("GET" or "HEAD"))
                {
                    await WriteAsync(stream, 405, "{\"error\":\"method not allowed\"}", "application/json",
                        head: false).ConfigureAwait(false);
                    return;
                }

                var (path, query) = SplitTarget(target);
                var head = method == "HEAD";

                if (path == "/health")
                {
                    await WriteAsync(stream, 200, "{\"ok\":true}", "application/json", head).ConfigureAwait(false);
                    return;
                }

                if (!string.Equals(QueryValue(query, "t"), Token, StringComparison.Ordinal))
                {
                    await WriteAsync(stream, 403, "{\"error\":\"需要从应用里打开的地址\"}", "application/json", head)
                        .ConfigureAwait(false);
                    return;
                }

                if (path == "/api/status")
                {
                    await WriteAsync(stream, 200, _statusJson(), "application/json", head).ConfigureAwait(false);
                    return;
                }

                if (path == "/")
                {
                    await WriteAsync(stream, 200, Page(), "text/html; charset=utf-8", head).ConfigureAwait(false);
                    return;
                }

                await WriteAsync(stream, 404, "{\"error\":\"not found\"}", "application/json", head)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                // A client that hung up is not an error worth logging loudly; the loop keeps serving.
            }
        }
    }

    /// <summary>
    /// Reads the request line and headers and stops there: there is no body to read on a GET, and a
    /// peer that wants to stream megabytes is cut off by the fixed buffer.
    /// </summary>
    private static async Task<(string Method, string Target)?> ReadRequestAsync(NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0) return null;
            total += read;

            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
            {
                if (total >= buffer.Length) return null;
                continue;
            }

            var lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
            var requestLine = lineEnd < 0 ? text : text[..lineEnd];
            var parts = requestLine.Split(' ');
            return parts.Length >= 2 ? (parts[0].ToUpperInvariant(), parts[1]) : null;
        }
    }

    private static (string Path, string Query) SplitTarget(string target)
    {
        var question = target.IndexOf('?');
        return question < 0 ? (target, "") : (target[..question], target[(question + 1)..]);
    }

    private static string? QueryValue(string query, string key)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals <= 0) continue;
            if (pair[..equals] != key) continue;
            return Uri.UnescapeDataString(pair[(equals + 1)..]);
        }
        return null;
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string body, string contentType,
        bool head)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch
        {
            200 => "OK",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "Error"
        };

        var header = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
            .Append("Content-Type: ").Append(contentType).Append("\r\n")
            .Append("Content-Length: ").Append(bytes.Length).Append("\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Frame-Options: DENY\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Connection: close\r\n\r\n")
            .ToString();

        await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
        if (!head) await stream.WriteAsync(bytes).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>The page is deliberately plain: it is a control surface, not the product's face.</summary>
    private static string Page() => """
        <!doctype html>
        <html lang="zh-CN">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>仙灵 · 控制台</title>
          <style>
            :root { --paper:#F7F4EE; --ink:#1C1A17; --muted:#6F6A62; --line:#DED8CC; --accent:#A94C34; }
            body { margin:0; padding:32px; background:var(--paper); color:var(--ink);
                   font:15px/1.6 "Noto Sans SC", "Source Han Sans SC", system-ui, sans-serif; }
            h1 { font-size:20px; font-weight:600; letter-spacing:.02em; margin:0 0 4px; }
            p.lead { color:var(--muted); margin:0 0 24px; }
            table { border-collapse:collapse; width:100%; max-width:760px; }
            th, td { text-align:left; padding:10px 12px; border-bottom:1px solid var(--line); }
            th { font-weight:600; color:var(--muted); font-size:13px; }
            td.num { font-variant-numeric:tabular-nums; }
            .note { margin-top:24px; color:var(--muted); font-size:13px; max-width:760px; }
          </style>
        </head>
        <body>
          <h1>仙灵 Linux</h1>
          <p class="lead">本机控制台。这个地址只在本机可访问，令牌在地址里。</p>
          <table id="status"><tbody><tr><td>读取中…</td></tr></tbody></table>
          <p class="note">会话内容留在这台机器上。这里只显示状态，不显示对话内容。</p>
          <script>
            fetch('/api/status?t=' + new URLSearchParams(location.search).get('t'))
              .then(r => r.json())
              .then(data => {
                const rows = Object.entries(data).map(([k, v]) =>
                  `<tr><th>${k}</th><td class="num">${String(v)}</td></tr>`).join('');
                document.querySelector('#status tbody').innerHTML = rows;
              })
              .catch(() => {
                document.querySelector('#status tbody').innerHTML = '<tr><td>读不到状态</td></tr>';
              });
          </script>
        </body>
        </html>
        """;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _stop?.Cancel();
            _listener.Stop();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException) { }
        _stop?.Dispose();
        Running = false;
    }
}

/// <summary>The status the dashboard shows. Only counters and flags: never a message.</summary>
public sealed record LinuxStatus(
    string Version,
    string Distribution,
    string DisplayServer,
    string Theme,
    string Model,
    bool ModelConfigured,
    int MessageCount,
    string UpdateStatus,
    string? ScreenAutomation)
{
    public string ToJson() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["版本"] = Version,
        ["发行版"] = Distribution,
        ["图形会话"] = DisplayServer,
        ["主题"] = Theme,
        ["模型"] = ModelConfigured ? Model : "未配置",
        ["对话条数"] = MessageCount,
        ["更新"] = UpdateStatus,
        ["屏幕操作"] = ScreenAutomation ?? "可用"
    });
}