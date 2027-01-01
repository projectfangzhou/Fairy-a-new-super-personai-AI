using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MyAiAssistant.Services;

/// <summary>
/// LAN sync and file transfer service using LocalSend-style HTTP protocol.
/// Devices announce themselves via UDP broadcast, and files/configs are
/// exchanged over a lightweight HTTP server.
///
/// The server deliberately uses a raw <see cref="TcpListener"/> instead of
/// <see cref="HttpListener"/>: binding to a LAN address through HTTP.sys needs an
/// administrator URL ACL on Windows, so a non-admin app could only ever listen on
/// localhost. That is exactly the state the phone pairing silently found itself in:
/// the desktop claimed to be serving a LAN endpoint while the phone could not reach it.
/// </summary>
public class LanSyncService : ISyncService, IFileTransferService
{
    private const int MaxHeaderBytes = 32 * 1024;
    private const long MaxJsonBodyBytes = 2 * 1024 * 1024;
    private const long MaxFileBytes = 2L * 1024 * 1024 * 1024;

    // Rate limiting for /pair and /sync/config. The key is the source address, never anything the
    // caller sends: X-From-Device is attacker-controlled and rotating it used to give a fresh
    // quota for every guess. Both endpoints share one quota, and a global cap bounds a crowd of
    // addresses. Counts are kept under a lock so concurrent guesses cannot race past the limit.
    private const int PairAttemptsPerAddress = 5;
    private const int PairAttemptsGlobal = 30;
    private static readonly TimeSpan PairAttemptWindow = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, (int Count, DateTime Reset)> _pairAttempts = new(StringComparer.Ordinal);
    private readonly object _pairAttemptsLock = new();

    // Paired device sessions shown by the tray pairing window (best-effort display only;
    // the real credential lives in PairedDeviceTokens).
    private static readonly ConcurrentDictionary<string, DateTime> _pairedDevices = new();

    private readonly string _logPath;
    private readonly PairedDeviceTokens _deviceTokens;
    private readonly Func<SyncConfig> _configSource;
    private readonly object _stateLock = new();

    private SyncConfig _config;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private bool _isRunning;
    private bool _lanEnabled;
    private int _boundPort;
    private string _localEndpoint = "";

    /// <summary>
    /// Where the summary endpoint gets task state. Set by the app; left null the endpoint answers
    /// with an empty list rather than inventing tasks.
    /// </summary>
    public Func<IReadOnlyList<TaskSummary>>? SummarySource { get; set; }

    /// <summary>
    /// Task list and pending approvals for a paired phone. Set by the app; left null the endpoints
    /// answer "unavailable" instead of pretending there is nothing to show.
    /// </summary>
    public PairedTaskBridge? TaskBridge { get; set; }

    /// <summary>Note sync with a paired phone; null means the endpoint reports it is unavailable.</summary>
    public PairedNoteBridge? NoteBridge { get; set; }

    public string ServiceName => "LAN (LocalSend)";
    public bool IsRunning => _isRunning;

    /// <summary>True when the listener is bound to all interfaces, not just loopback.</summary>
    public bool IsReachableFromNetwork => _isRunning && _lanEnabled;

    /// <summary>The port actually bound (useful when the requested port was 0 in tests).</summary>
    public int Port => _boundPort;

    public string? LastError { get; private set; }

    public string LocalEndpoint => _localEndpoint;

    public event EventHandler<SyncMessageReceivedEventArgs>? MessageReceived;
    public event EventHandler<FileTransferEventArgs>? FileReceived;
    public event EventHandler<FileTransferProgressEventArgs>? ProgressChanged;

    public LanSyncService(PairedDeviceTokens? deviceTokens = null, Func<SyncConfig>? configSource = null)
    {
        _logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log");
        _configSource = configSource ?? (() => ConfigManager.Load().Sync);
        _config = _configSource();
        // Injectable so a bench can point the store at a scratch directory; the app keeps the shared one.
        _deviceTokens = deviceTokens ?? PairedDeviceTokens.Shared;
    }

    public Task StartAsync() => StartCoreAsync(null);

    public Task StartServerAsync(int port) => StartCoreAsync(port);

    private Task StartCoreAsync(int? requestedPort)
    {
        lock (_stateLock)
        {
            if (_isRunning) return Task.CompletedTask;
        }

        var config = _configSource();
        _config = config;
        var port = requestedPort ?? config.FileServerPort;
        var lanEnabled = config.EnableLan;
        var address = lanEnabled ? IPAddress.Any : IPAddress.Loopback;

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(address, port);
            listener.Start();

            var cts = new CancellationTokenSource();
            lock (_stateLock)
            {
                if (_isRunning)
                {
                    try { listener.Stop(); } catch { /* raced with another start */ }
                    cts.Dispose();
                    return Task.CompletedTask;
                }

                _listener = listener;
                _cts = cts;
                _isRunning = true;
                _lanEnabled = lanEnabled;
                _boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _localEndpoint = $"http://{(lanEnabled ? GetLocalIPAddress() : "127.0.0.1")}:{_boundPort}";
                LastError = null;
            }

            Log($"LAN server started on {_localEndpoint} (bind {(lanEnabled ? "0.0.0.0" : "127.0.0.1")}:{_boundPort})");
            _ = AcceptLoopAsync(listener, cts.Token);
            _ = BroadcastAnnouncementAsync(cts.Token);
        }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidOperationException)
        {
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            try { listener?.Stop(); } catch { /* nothing bound */ }
            Log($"LAN start error: {LastError}");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;

        lock (_stateLock)
        {
            listener = _listener;
            cts = _cts;
            _listener = null;
            _cts = null;
            _isRunning = false;
            _lanEnabled = false;
        }

        try { cts?.Cancel(); } catch { /* already stopped */ }
        try { listener?.Stop(); } catch { /* already stopped */ }

        if (listener is not null) Log("LAN server stopped");
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
            catch { break; }

            _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 30_000;
                client.SendTimeout = 30_000;

                using var stream = client.GetStream();
                var request = await ReadRequestHeadAsync(stream, ct).ConfigureAwait(false);
                if (request is null) return;

                var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                await DispatchAsync(stream, request, remote, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                Log($"Request error: {ex.Message}");
            }
        }
    }

    private async Task DispatchAsync(NetworkStream stream, HttpRequestHead request, IPAddress? remote, CancellationToken ct)
    {
        // .NET's HttpClient does not send Expect by default, but other clients may; answer it
        // explicitly so they do not wait for a timeout before uploading the body.
        if (request.Headers.TryGetValue("Expect", out var expect) &&
            expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            var continueBytes = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            await stream.WriteAsync(continueBytes, ct).ConfigureAwait(false);
        }

        if (request.Method == "GET" && request.Path == "/announce")
        {
            var info = new
            {
                deviceId = Environment.MachineName,
                deviceName = _configSource().DeviceName,
                endpoint = _localEndpoint,
                version = "1.3.0"
            };
            await WriteJsonAsync(stream, 200, info, ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "POST" && request.Path == "/send")
        {
            await HandleSendAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "POST" && request.Path == "/command")
        {
            if (!IsDevicePaired(request)) { await WriteJsonAsync(stream, 403, new { success = false, error = "unpaired" }, ct).ConfigureAwait(false); return; }
            var body = await ReadBodyAsync(stream, request, MaxJsonBodyBytes, ct).ConfigureAwait(false);
            if (body is null) { await WriteJsonAsync(stream, 400, new { success = false, error = "bad_body" }, ct).ConfigureAwait(false); return; }

            try
            {
                var msg = JsonSerializer.Deserialize<CommandMessage>(Encoding.UTF8.GetString(body));
                if (msg is not null)
                {
                    MessageReceived?.Invoke(this, new SyncMessageReceivedEventArgs
                    {
                        FromDeviceId = msg.FromDeviceId,
                        Command = msg.Command,
                        Payload = msg.Payload
                    });
                }
                await WriteJsonAsync(stream, 200, new { status = "ok" }, ct).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                await WriteJsonAsync(stream, 400, new { success = false, error = "bad_json" }, ct).ConfigureAwait(false);
            }
            return;
        }

        if (request.Method == "POST" && request.Path == "/pair")
        {
            await HandlePairAsync(stream, request, remote, ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "GET" && request.Path == "/summary")
        {
            var config = _configSource();
            var rejection = SummarySyncAccess.RejectReason(
                config.SummarySyncEnabled,
                _deviceTokens.Verify(request.HeaderOrNull("X-From-Device"), request.HeaderOrNull("X-Device-Token")));

            if (rejection is not null)
            {
                Log($"Summary request rejected ({rejection}): {request.HeaderOrNull("X-From-Device") ?? "unknown"}");
                await WriteJsonAsync(stream, 403, new { success = false, error = rejection }, ct).ConfigureAwait(false);
                return;
            }

            var summaries = SummarySource?.Invoke() ?? Array.Empty<TaskSummary>();
            await WriteRawJsonAsync(stream, 200, SummarySyncPayload.Build(summaries), ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "GET" && request.Path == "/desk")
        {
            var bridge = TaskBridge;
            if (bridge is null)
            {
                await WriteJsonAsync(stream, 503, new { success = false, error = "pair_control_unavailable" }, ct).ConfigureAwait(false);
                return;
            }

            var refusal = bridge.RejectReason(request.HeaderOrNull("X-From-Device"), request.HeaderOrNull("X-Device-Token"));
            if (refusal is not null)
            {
                Log($"Desk request rejected ({refusal}): {request.HeaderOrNull("X-From-Device") ?? "unknown"}");
                await WriteJsonAsync(stream, 403, new { success = false, error = refusal }, ct).ConfigureAwait(false);
                return;
            }

            var desk = bridge.Read();
            await WriteJsonAsync(stream, 200, new
            {
                success = true,
                generatedAt = desk.GeneratedAt,
                tasks = desk.Tasks.Select(task => new
                {
                    taskId = task.TaskId,
                    title = task.Title,
                    state = task.State,
                    canPause = task.CanPause,
                    canStop = task.CanStop,
                    updatedAt = task.UpdatedAt
                }),
                pending = desk.Pending.Select(item => new
                {
                    interactionId = item.InteractionId,
                    taskId = item.TaskId,
                    kind = item.Kind,
                    prompt = item.Prompt,
                    risk = item.Risk,
                    createdAt = item.CreatedAt
                })
            }, ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "POST" && request.Path == "/desk/answer")
        {
            var bridge = TaskBridge;
            if (bridge is null)
            {
                await WriteJsonAsync(stream, 503, new { success = false, error = "pair_control_unavailable" }, ct).ConfigureAwait(false);
                return;
            }

            var refusal = bridge.RejectReason(request.HeaderOrNull("X-From-Device"), request.HeaderOrNull("X-Device-Token"));
            if (refusal is not null)
            {
                await WriteJsonAsync(stream, 403, new { success = false, error = refusal }, ct).ConfigureAwait(false);
                return;
            }

            var body = await ReadBodyAsync(stream, request, MaxJsonBodyBytes, ct).ConfigureAwait(false);
            PairedDecision decision;
            if (body is null)
            {
                decision = new PairedDecision(false, "请求体不合法或过大");
            }
            else
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    var interactionId = root.TryGetProperty("interactionId", out var idElement) && idElement.ValueKind == JsonValueKind.String
                        ? idElement.GetString()
                        : null;

                    if (root.TryGetProperty("approved", out var approvedElement) &&
                        approvedElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        decision = bridge.Answer(interactionId, approvedElement.GetBoolean());
                    else if (root.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                        decision = bridge.AnswerText(interactionId, textElement.GetString());
                    else
                        decision = new PairedDecision(false, "请求体需要 approved 或 text");
                }
                catch (JsonException)
                {
                    decision = new PairedDecision(false, "请求体不是合法 JSON");
                }
            }

            await WriteJsonAsync(stream, decision.Ok ? 200 : 409, new { success = decision.Ok, message = decision.Message }, ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "POST" && request.Path == "/notes/sync")
        {
            var bridge = NoteBridge;
            if (bridge is null)
            {
                await WriteJsonAsync(stream, 503, new { success = false, error = "note_sync_unavailable" }, ct).ConfigureAwait(false);
                return;
            }

            var refusal = bridge.RejectReason(request.HeaderOrNull("X-From-Device"), request.HeaderOrNull("X-Device-Token"));
            if (refusal is not null)
            {
                Log($"Note sync rejected ({refusal}): {request.HeaderOrNull("X-From-Device") ?? "unknown"}");
                await WriteJsonAsync(stream, 403, new { success = false, error = refusal }, ct).ConfigureAwait(false);
                return;
            }

            var body = await ReadBodyAsync(stream, request, PairedNoteBridge.MaxRequestBytes + 1L, ct).ConfigureAwait(false);
            if (body is null)
            {
                await WriteJsonAsync(stream, 413, new { success = false, error = "payload_too_large" }, ct).ConfigureAwait(false);
                return;
            }

            var (ok, message, json) = bridge.Handle(Encoding.UTF8.GetString(body));
            if (!ok) Log("Note sync failed: " + message);
            await WriteRawJsonAsync(stream, ok ? 200 : 409, json, ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "POST" && request.Path == "/sync/config")
        {
            var fromDevice = (request.HeaderOrNull("X-From-Device") ?? "unknown").Trim();
            // The code check here is the same 20-bit secret as /pair, so it shares the same
            // address-based quota; otherwise this endpoint would be an unlimited oracle.
            if (!TryAcquirePairAttempt(remote))
            {
                Log($"Config sync rate limited: {fromDevice}");
                await WriteJsonAsync(stream, 429, new
                {
                    success = false,
                    error = "rate_limited",
                    message = "配对尝试过多，请 10 分钟后再试"
                }, ct).ConfigureAwait(false);
                return;
            }

            var body = await ReadBodyAsync(stream, request, 64 * 1024, ct).ConfigureAwait(false);
            if (body is null)
            {
                await WriteJsonAsync(stream, 400, new { success = false, error = "bad_body" }, ct).ConfigureAwait(false);
                return;
            }

            string code;
            try
            {
                using var document = JsonDocument.Parse(body);
                code = document.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString() ?? ""
                    : "";
            }
            catch (JsonException)
            {
                await WriteJsonAsync(stream, 400, new { success = false, error = "bad_json" }, ct).ConfigureAwait(false);
                return;
            }

            var storedHash = _configSource().PairingCode;
            var verified = !string.IsNullOrEmpty(storedHash) && ConfigManager.VerifyPairingCode(code, storedHash);
            if (!verified)
            {
                await WriteJsonAsync(stream, 403, new { success = false, error = "pairing required" }, ct).ConfigureAwait(false);
                return;
            }

            Log($"Config synced to {fromDevice}");
            await WriteRawJsonAsync(stream, 200, ConfigManager.ExportForSync(), ct).ConfigureAwait(false);
            return;
        }

        await WriteJsonAsync(stream, 404, new { success = false, error = "not_found" }, ct).ConfigureAwait(false);
    }

    private async Task HandlePairAsync(NetworkStream stream, HttpRequestHead request, IPAddress? remote, CancellationToken ct)
    {
        var fromDevice = (request.HeaderOrNull("X-From-Device") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(fromDevice))
        {
            await WriteJsonAsync(stream, 400, new { success = false, error = "missing_device", message = "缺少设备名称（X-From-Device）" }, ct).ConfigureAwait(false);
            return;
        }

        if (!TryAcquirePairAttempt(remote))
        {
            Log($"Pair rate limited: {fromDevice}");
            await WriteJsonAsync(stream, 429, new { success = false, error = "rate_limited", message = "配对尝试过多，请 10 分钟后再试" }, ct).ConfigureAwait(false);
            return;
        }

        var body = await ReadBodyAsync(stream, request, 64 * 1024, ct).ConfigureAwait(false);
        if (body is null)
        {
            await WriteJsonAsync(stream, 400, new { success = false, error = "bad_body" }, ct).ConfigureAwait(false);
            return;
        }

        string code;
        try
        {
            using var document = JsonDocument.Parse(body);
            code = document.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() ?? ""
                : "";
        }
        catch (JsonException)
        {
            await WriteJsonAsync(stream, 400, new { success = false, error = "bad_json" }, ct).ConfigureAwait(false);
            return;
        }

        var storedHash = _configSource().PairingCode;
        if (string.IsNullOrEmpty(storedHash))
        {
            // PC 端尚未生成配对码 —— 要求用户先在「设备互联配对」窗口生成并在手机端输入。
            Log($"Pair rejected (no pairing code set on PC): {fromDevice}");
            await WriteJsonAsync(stream, 409, new
            {
                success = false,
                error = "no_code",
                message = "电脑上还没有生成配对码：打开托盘菜单「设备互联配对」并点「生成新配对码」。"
            }, ct).ConfigureAwait(false);
            return;
        }

        var success = ConfigManager.VerifyPairingCode(code, storedHash);
        Log($"Pairing verification: {success}, device: {fromDevice}");
        if (!success)
        {
            await WriteJsonAsync(stream, 403, new
            {
                success = false,
                error = "bad_code",
                message = "配对码不正确，或电脑已重新生成配对码。"
            }, ct).ConfigureAwait(false);
            return;
        }

        MarkPaired(fromDevice);
        // A device name is not a secret, so the endpoint does not treat it as one. Pairing
        // issues a bearer token here; only its hash is kept, and it is handed out once.
        var issued = _deviceTokens.Issue(fromDevice);
        await WriteJsonAsync(stream, 200, new { success = true, deviceToken = issued }, ct).ConfigureAwait(false);
    }

    private async Task HandleSendAsync(NetworkStream stream, HttpRequestHead request, CancellationToken ct)
    {
        if (!IsDevicePaired(request))
        {
            await WriteJsonAsync(stream, 403, new { success = false, error = "unpaired" }, ct).ConfigureAwait(false);
            return;
        }

        if (request.ContentLength > MaxFileBytes)
        {
            await WriteJsonAsync(stream, 413, new { success = false, error = "file_too_large" }, ct).ConfigureAwait(false);
            return;
        }

        var fileName = SanitizeFileName(request.HeaderOrNull("X-File-Name"));
        var tempDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "received_files");
        var tempPath = Path.Combine(tempDir, fileName);

        try
        {
            Directory.CreateDirectory(tempDir);
            long copied;
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                copied = 0;
                if (request.Prefix.Length > 0)
                {
                    var prefixCount = (int)Math.Min(request.Prefix.Length, request.ContentLength);
                    await output.WriteAsync(request.Prefix.AsMemory(0, prefixCount), ct).ConfigureAwait(false);
                    copied = prefixCount;
                }

                var remaining = request.ContentLength - copied;
                var buffer = new byte[81920];
                while (remaining > 0)
                {
                    var want = (int)Math.Min(buffer.Length, remaining);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                    if (read == 0) throw new IOException("上传中断");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    copied += read;
                    remaining -= read;
                }
            }

            if (copied != request.ContentLength) throw new IOException("上传长度不足");

            var fileSize = new FileInfo(tempPath).Length;
            Log($"File received: {fileName} ({fileSize} bytes)");
            FileReceived?.Invoke(this, new FileTransferEventArgs
            {
                FileName = fileName,
                TempPath = tempPath,
                Size = fileSize
            });

            await WriteJsonAsync(stream, 200, new { status = "ok" }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
            Log($"File receive failed: {ex.Message}");
            if (ex is IOException && ct.IsCancellationRequested == false)
            {
                try
                {
                    await WriteJsonAsync(stream, 400, new { success = false, error = "upload_failed" }, ct).ConfigureAwait(false);
                }
                catch { /* the client may already be gone */ }
            }
        }
    }

    private static string SanitizeFileName(string? rawFileName)
    {
        var name = Path.GetFileName(rawFileName ?? "unknown");
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = "unknown_" + Guid.NewGuid().ToString("N")[..8];
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length > 180 ? name[..180] : name;
    }

    private bool IsDevicePaired(HttpRequestHead request) =>
        _deviceTokens.Verify(request.HeaderOrNull("X-From-Device"), request.HeaderOrNull("X-Device-Token"));

    /// <summary>
    /// Takes one slot for a pairing-code check, keyed by the TCP source address (never by a header
    /// the caller controls) and counted against a global ceiling as well. The lock covers the
    /// read-modify-write so parallel guesses cannot all pass a nearly-full bucket.
    /// </summary>
    private bool TryAcquirePairAttempt(IPAddress? remote)
    {
        var address = remote is null
            ? "unknown"
            : (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
        lock (_pairAttemptsLock)
        {
            var now = DateTime.UtcNow;
            if (_pairAttempts.Count > 512) PrunePairAttempts(now);

            var perAddress = CurrentPairAttempts("ip:" + address, now);
            var global = CurrentPairAttempts("global", now);
            if (perAddress.Count >= PairAttemptsPerAddress || global.Count >= PairAttemptsGlobal) return false;

            _pairAttempts["ip:" + address] = (perAddress.Count + 1, perAddress.Reset);
            _pairAttempts["global"] = (global.Count + 1, global.Reset);
            return true;
        }
    }

    private (int Count, DateTime Reset) CurrentPairAttempts(string key, DateTime now)
    {
        if (_pairAttempts.TryGetValue(key, out var entry) && now <= entry.Reset) return entry;
        return (0, now.Add(PairAttemptWindow));
    }

    private void PrunePairAttempts(DateTime now)
    {
        foreach (var key in _pairAttempts.Where(pair => now > pair.Value.Reset).Select(pair => pair.Key).ToArray())
            _pairAttempts.Remove(key);
    }

    /// <summary>Mark a device as paired.</summary>
    private static void MarkPaired(string deviceName)
    {
        _pairedDevices[deviceName] = DateTime.UtcNow;
    }

    /// <summary>Snapshot of currently paired devices (name → paired-at UTC).</summary>
    public static IReadOnlyDictionary<string, DateTime> GetPairedDevices() =>
        new Dictionary<string, DateTime>(_pairedDevices);

    private async Task BroadcastAnnouncementAsync(CancellationToken ct)
    {
        using var udp = new UdpClient();
        udp.EnableBroadcast = true;
        var broadcastEndpoints = new[]
        {
            new IPEndPoint(IPAddress.Broadcast, 53317),
            new IPEndPoint(IPAddress.Broadcast, 53318)
        };

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var info = new
                {
                    deviceId = Environment.MachineName,
                    deviceName = _configSource().DeviceName,
                    endpoint = _localEndpoint,
                    app = "FairyAI"
                };
                var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(info));
                foreach (var ep in broadcastEndpoints)
                {
                    try { await udp.SendAsync(data, data.Length, ep).ConfigureAwait(false); } catch { /* one broadcast target may be unavailable */ }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Socket closed while stopping.
                break;
            }

            try { await Task.Delay(5000, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task SendCommandAsync(string command, string payload)
    {
        var msg = new CommandMessage
        {
            FromDeviceId = Environment.MachineName,
            Command = command,
            Payload = payload
        };
        var json = JsonSerializer.Serialize(msg);
        var data = new StringContent(json, Encoding.UTF8, "application/json");

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            var port = _boundPort > 0 ? _boundPort : _config.FileServerPort;
            var targetUrl = $"http://127.0.0.1:{port}/command";
            await client.PostAsync(targetUrl, data).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"Send command error: {ex.Message}");
        }
    }

    public async Task<SyncDeviceInfo?> DiscoverDeviceAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var port = _boundPort > 0 ? _boundPort : _config.FileServerPort;
            var response = await client.GetStringAsync($"http://127.0.0.1:{port}/announce").ConfigureAwait(false);
            var info = JsonSerializer.Deserialize<JsonElement>(response);

            return new SyncDeviceInfo
            {
                DeviceId = info.GetProperty("deviceId").GetString() ?? "",
                DeviceName = info.GetProperty("deviceName").GetString() ?? "",
                Endpoint = info.GetProperty("endpoint").GetString() ?? "",
                Protocol = "http"
            };
        }
        catch { return null; }
    }

    public async Task<string> SendFileAsync(string filePath, string targetEndpoint)
    {
        if (!File.Exists(filePath))
            return "File not found";

        var fileName = Path.GetFileName(filePath);
        var fileBytes = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        using var content = new ByteArrayContent(fileBytes);
        content.Headers.Add("X-File-Name", fileName);
        content.Headers.Add("X-From-Device", Environment.MachineName);

        var response = await client.PostAsync($"{targetEndpoint}/send", content).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? "ok" : $"Error: {response.StatusCode}";
    }

    async Task IFileTransferService.StartServerAsync(int port) => await StartServerAsync(port).ConfigureAwait(false);

    Task IFileTransferService.StopServerAsync() => StopAsync();

    /// <summary>
    /// Best-effort LAN address. UDP connect does not send a packet; it only asks the routing table
    /// which local address would be used. Falls back to enumerating active interfaces when offline.
    /// </summary>
    private static string GetLocalIPAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 53);
            var address = ((IPEndPoint)socket.LocalEndPoint!).Address.ToString();
            if (!IPAddress.IsLoopback(IPAddress.Parse(address))) return address;
        }
        catch { /* fall through to interface enumeration */ }

        try
        {
            var candidates = new List<(int Score, string Address)>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var properties = nic.GetIPProperties();
                var hasGateway = properties.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = unicast.Address.ToString();
                    if (IPAddress.IsLoopback(unicast.Address) || ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    candidates.Add((hasGateway ? 0 : 1, ip));
                }
            }

            var best = candidates.OrderBy(candidate => candidate.Score).Select(candidate => candidate.Address).FirstOrDefault();
            if (!string.IsNullOrEmpty(best)) return best;
        }
        catch { /* no usable interface */ }

        return "127.0.0.1";
    }

    public void Dispose()
    {
        StopAsync().Wait();
    }

    private void Log(string msg)
    {
        try { File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] [LAN] {msg}\n"); } catch { /* logging must not break the service */ }
    }

    // ---------------------------------------------------------------- minimal HTTP/1.1 plumbing

    private sealed class HttpRequestHead
    {
        public string Method { get; init; } = "";
        public string Path { get; init; } = "";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Prefix { get; init; } = Array.Empty<byte>();
        public long ContentLength { get; init; }

        public string? HeaderOrNull(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }

    private static async Task<HttpRequestHead?> ReadRequestHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        var total = 0;
        var headerEnd = -1;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            headerEnd = IndexOfHeaderEnd(buffer, total);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0) return null;

        var head = Encoding.UTF8.GetString(buffer, 0, headerEnd);
        var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var separator = lines[i].IndexOf(':');
            if (separator <= 0) continue;
            headers[lines[i][..separator].Trim()] = lines[i][(separator + 1)..].Trim();
        }

        long contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var lengthText) &&
            !long.TryParse(lengthText, out contentLength)) return null;
        if (contentLength < 0) return null;

        var bodyStart = headerEnd + 4;
        var prefixLength = Math.Max(0, total - bodyStart);
        prefixLength = (int)Math.Min(prefixLength, contentLength);
        var prefix = new byte[prefixLength];
        if (prefixLength > 0) Buffer.BlockCopy(buffer, bodyStart, prefix, 0, prefixLength);

        var target = parts[1];
        var queryIndex = target.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex >= 0) target = target[..queryIndex];

        return new HttpRequestHead
        {
            Method = parts[0].ToUpperInvariant(),
            Path = target,
            Headers = headers,
            ContentLength = contentLength,
            Prefix = prefix
        };
    }

    private static async Task<byte[]?> ReadBodyAsync(NetworkStream stream, HttpRequestHead request, long maxBytes, CancellationToken ct)
    {
        if (request.ContentLength > maxBytes || request.ContentLength > int.MaxValue) return null;

        var body = new byte[request.ContentLength];
        var copied = Math.Min(request.Prefix.Length, body.Length);
        if (copied > 0) Buffer.BlockCopy(request.Prefix, 0, body, 0, copied);

        var offset = copied;
        while (offset < body.Length)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, Math.Min(81920, body.Length - offset)), ct).ConfigureAwait(false);
            if (read == 0) return null;
            offset += read;
        }

        return body;
    }

    private static int IndexOfHeaderEnd(byte[] buffer, int length)
    {
        for (var i = 0; i + 3 < length; i++)
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        return -1;
    }

    private static Task WriteJsonAsync<T>(NetworkStream stream, int status, T payload, CancellationToken ct) =>
        WriteRawJsonAsync(stream, status, JsonSerializer.Serialize(payload), ct);

    private static async Task WriteRawJsonAsync(NetworkStream stream, int status, string json, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var reason = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            409 => "Conflict",
            413 => "Payload Too Large",
            429 => "Too Many Requests",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Error"
        };

        var head = new StringBuilder()
            .Append($"HTTP/1.1 {status} {reason}\r\n")
            .Append("Content-Type: application/json; charset=utf-8\r\n")
            .Append($"Content-Length: {payload.Length}\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), ct).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private class CommandMessage
    {
        public string FromDeviceId { get; set; } = "";
        public string Command { get; set; } = "";
        public string Payload { get; set; } = "";
    }
}
