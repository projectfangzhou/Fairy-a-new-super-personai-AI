using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FairyAI_Android.Services;

public interface ILocalSendService : IAsyncDisposable
{
    bool IsRunning { get; }
    Task StartAsync();
    Task StopAsync();
    Task<List<DeviceInfo>> GetDevicesAsync();
    Task<bool> AddKnownDeviceAsync(string hostOrIp, int port = 9877);
    Task RemoveKnownDeviceAsync(string deviceId);
    List<DeviceInfo> GetKnownDevices();
    Task SendFileAsync(string filePath, DeviceInfo device, IProgress<FileTransferProgress>? progress = null, CancellationToken ct = default);
    Task SendTextAsync(string text, string fileName, DeviceInfo device, CancellationToken ct = default);
    Task<(bool Ok, string Message)> PairWithDeviceAsync(DeviceInfo device, string pairingCode, CancellationToken ct = default);
    Task<string?> RequestSyncConfigAsync(DeviceInfo device, string pairingCode, CancellationToken ct = default);
}

public class DeviceInfo
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Protocol { get; set; } = "http";
    public bool IsRemote { get; set; }
    public bool IsPaired { get; set; }
}

public class FileTransferProgress
{
    public string FileName { get; set; } = "";
    public long BytesTransferred { get; set; }
    public long TotalBytes { get; set; }
    public double Percent => TotalBytes > 0 ? (double)BytesTransferred / TotalBytes * 100 : 0;
}

public class LocalSendService : ILocalSendService
{
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private readonly HttpClient _http;
    private readonly string _logPath;
    private readonly string _knownDevicesPath;
    private readonly List<DeviceInfo> _devices = new();

    public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;

    public LocalSendService()
    {
        try
        {
            _logPath = Path.Combine(FileSystem.AppDataDirectory, "fairy.log");
            _knownDevicesPath = Path.Combine(FileSystem.AppDataDirectory, "known_devices.json");
        }
        catch
        {
            _logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "fairy.log");
            _knownDevicesPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "known_devices.json");
        }
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try { LoadKnownDevices(); } catch { }
    }

    public Task StartAsync()
    {
        if (IsRunning) return Task.CompletedTask;

        try
        {
            _cts = new CancellationTokenSource();
            _udpClient = new UdpClient();
            _udpClient.EnableBroadcast = true;
            _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, 53317));

            _ = BroadcastDiscoveryAsync(_cts.Token);
            _ = ListenDiscoveryAsync(_cts.Token);
            _ = ScanKnownDevicesLoopAsync(_cts.Token);

            Log("LocalSend service started");
            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            // Do not leave _cts set: the page checks IsRunning, and a failed bind must be reported
            // as a failure instead of pretending discovery is running.
            Log($"LocalSend start error: {ex.Message}");
            try { _cts?.Cancel(); } catch { }
            try { _udpClient?.Close(); } catch { }
            _cts = null;
            _udpClient = null;
            throw;
        }
    }

    public Task StopAsync()
    {
        _cts?.Cancel();
        try { _udpClient?.Close(); } catch { }
        _udpClient = null;
        Log("LocalSend service stopped");
        return Task.CompletedTask;
    }

    public async Task<List<DeviceInfo>> GetDevicesAsync()
    {
        await BroadcastDiscoveryAsync(CancellationToken.None);
        await ScanKnownDevicesAsync();
        await Task.Delay(500);
        return _devices.ToList();
    }

    public async Task<bool> AddKnownDeviceAsync(string hostOrIp, int port = 9877)
    {
        try
        {
            if (port is < 1 or > 65535) { Log($"Invalid port: {port}"); return false; }

            IPAddress? ip;
            if (!IPAddress.TryParse(hostOrIp, out ip))
            {
                var addresses = await Dns.GetHostAddressesAsync(hostOrIp);
                ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            }
            if (ip == null) { Log($"Cannot resolve: {hostOrIp}"); return false; }

            var endpoint = $"http://{ip}:{port}";
            var deviceName = hostOrIp;
            var reachable = false;
            try
            {
                var response = await _http.GetStringAsync($"{endpoint}/announce");
                var doc = JsonDocument.Parse(response);
                if (doc.RootElement.TryGetProperty("deviceName", out var name))
                    deviceName = name.GetString() ?? hostOrIp;
                reachable = true;
            }
            catch
            {
                // Keep the device so pairing can be retried after the PC's firewall/service is fixed.
            }

            var deviceId = $"remote_{ip}:{port}";
            var existing = _devices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (existing == null)
            {
                _devices.Add(new DeviceInfo
                {
                    DeviceId = deviceId,
                    DeviceName = deviceName,
                    Endpoint = endpoint,
                    Protocol = "http",
                    IsRemote = true
                });
            }
            else
            {
                existing.DeviceName = deviceName;
                existing.Endpoint = endpoint;
            }

            SaveKnownDevices();
            Log($"Known device added: {deviceName} ({endpoint}), reachable={reachable}");
            return reachable;
        }
        catch (Exception ex)
        {
            Log($"AddKnownDevice error: {ex.Message}");
            return false;
        }
    }

    public async Task RemoveKnownDeviceAsync(string deviceId)
    {
        _devices.RemoveAll(d => d.DeviceId == deviceId);
        SaveKnownDevices();
        await Task.CompletedTask;
    }

    public List<DeviceInfo> GetKnownDevices() => _devices.Where(d => d.IsRemote).ToList();

    public async Task SendFileAsync(string filePath, DeviceInfo device, IProgress<FileTransferProgress>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(filePath)) { Log("SendFile: file not found"); return; }

        try
        {
            var fileName = Path.GetFileName(filePath);
            var fileBytes = await File.ReadAllBytesAsync(filePath, ct);
            var totalBytes = fileBytes.Length;

            using var content = new ByteArrayContent(fileBytes);
            content.Headers.Add("X-File-Name", fileName);
            AddPairedHeaders(content);
            content.Headers.Add("X-File-Size", totalBytes.ToString());

            progress?.Report(new FileTransferProgress { FileName = fileName, TotalBytes = totalBytes, BytesTransferred = 0 });

            var response = await _http.PostAsync($"{device.Endpoint}/send", content, ct);
            response.EnsureSuccessStatusCode();

            progress?.Report(new FileTransferProgress { FileName = fileName, TotalBytes = totalBytes, BytesTransferred = totalBytes });
            Log($"File sent: {fileName} ({totalBytes} bytes) to {device.DeviceName}");
        }
        catch (Exception ex) { Log($"SendFile error: {ex.Message}"); }
    }

    public async Task SendTextAsync(string text, string fileName, DeviceInfo device, CancellationToken ct = default)
    {
        try
        {
            var textBytes = Encoding.UTF8.GetBytes(text);
            using var content = new ByteArrayContent(textBytes);
            content.Headers.Add("X-File-Name", fileName);
            AddPairedHeaders(content);
            content.Headers.Add("Content-Type", "text/plain");

            var response = await _http.PostAsync($"{device.Endpoint}/send", content, ct);
            response.EnsureSuccessStatusCode();
            Log($"Text sent: {fileName} to {device.DeviceName}");
        }
        catch (Exception ex) { Log($"SendText error: {ex.Message}"); }
    }

    /// <summary>
    /// Identity headers for the PC's paired endpoints. The token is the credential — the PC no longer
    /// accepts a device name on its own, since a name is guessable. It comes from pairing.
    /// </summary>
    private static void AddPairedHeaders(HttpContent content)
    {
        var sync = ConfigManager.Load().Sync;

        content.Headers.Remove("X-From-Device");
        content.Headers.Add("X-From-Device", sync.DeviceName);

        if (!string.IsNullOrWhiteSpace(sync.SummarySyncToken))
        {
            content.Headers.Remove("X-Device-Token");
            content.Headers.Add("X-Device-Token", sync.SummarySyncToken);
        }
    }

    /// <summary>
    /// Pair with a device using a 6-digit verification code.
    /// Sends the code to the PC's /pair endpoint for verification.
    /// </summary>
    /// <summary>
    /// Pair with a PC using the 6-digit code shown in the tray pairing window.
    /// Returns the reason on failure instead of a bare bool: 409 (PC has no code yet), 403
    /// (wrong code), 429 (rate limited) and a blocked connection need different user actions.
    /// </summary>
    public async Task<(bool Ok, string Message)> PairWithDeviceAsync(DeviceInfo device, string pairingCode, CancellationToken ct = default)
    {
        var deviceName = ConfigManager.Load().Sync.DeviceName;
        if (string.IsNullOrWhiteSpace(deviceName)) deviceName = "FairyAI-Android";

        try
        {
            var payload = JsonSerializer.Serialize(new { code = pairingCode });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            content.Headers.Add("X-From-Device", deviceName);

            using var response = await _http.PostAsync($"{device.Endpoint}/pair", content, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            string? error = null, message = null, issued = null;
            var success = false;
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                success = root.TryGetProperty("success", out var successElement) && successElement.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("deviceToken", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String)
                    issued = tokenElement.GetString();
                if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String)
                    error = errorElement.GetString();
                if (root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
                    message = messageElement.GetString();
            }
            catch (JsonException)
            {
                // A non-JSON body is handled by the status-code fallback below.
            }

            if (response.IsSuccessStatusCode && success)
            {
                if (string.IsNullOrWhiteSpace(issued))
                    return (false, "电脑返回了配对成功，但没有下发令牌。请升级电脑端后重试，或查看电脑日志。");

                device.IsPaired = true;
                // Pairing hands out a per-device token; the summary/desk/notes endpoints will not
                // answer without it. A device name alone is not a secret and is not accepted there.
                var config = ConfigManager.Load();
                config.Sync.SummarySyncEndpoint = device.Endpoint;
                config.Sync.SummarySyncToken = issued!;
                ConfigManager.Save(config);
                SaveKnownDevices();
                Log("Pairing token stored for summary sync");
                return (true, "配对成功。下一步：在电脑控制中心「手机任务摘要」按需开启开关，并在这里打开「电脑任务摘要」。");
            }

            var friendly = error switch
            {
                "no_code" => "电脑还没有生成配对码：在电脑托盘菜单打开「设备互联配对」，点「生成新配对码」。",
                "bad_code" => "配对码不正确，或电脑已重新生成配对码。",
                "rate_limited" => "配对失败次数过多，请 10 分钟后再试。",
                "missing_device" => "手机没有设置设备名称：请先填写「设备名称」并保存，再点配对。",
                _ => message
            };
            if (string.IsNullOrWhiteSpace(friendly))
            {
                friendly = response.StatusCode == HttpStatusCode.NotFound
                    ? "这个地址不是仙灵的电脑端，或端口不对（电脑默认 9877）。请核对电脑「设备互联配对」窗口显示的地址。"
                    : $"配对失败（电脑返回 HTTP {(int)response.StatusCode}）。";
            }

            Log($"Pair failed: {(int)response.StatusCode} {error ?? ""} {message ?? ""}");
            return (false, friendly);
        }
        catch (TaskCanceledException)
        {
            return (false, "连接电脑超时：请确认手机和电脑在同一个 Wi-Fi，并核对电脑 IP 与端口（默认 9877）。");
        }
        catch (HttpRequestException ex)
        {
            Log($"Pair error: {ex.Message}");
            return (false, "连不上电脑：确认手机和电脑在同一个 Wi-Fi、电脑已打开「设备互联配对」并生成配对码、Windows 防火墙允许仙灵访问专用网络。");
        }
        catch (Exception ex)
        {
            Log($"Pair error: {ex.Message}");
            return (false, "配对失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Request synced config from PC after successful pairing.
    /// </summary>
    public async Task<string?> RequestSyncConfigAsync(DeviceInfo device, string pairingCode, CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { code = pairingCode });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            content.Headers.TryAddWithoutValidation("X-From-Device", ConfigManager.Load().Sync.DeviceName);

            var response = await _http.PostAsync($"{device.Endpoint}/sync/config", content, ct);
            if (response.IsSuccessStatusCode)
            {
                var configJson = await response.Content.ReadAsStringAsync(ct);
                Log($"Sync config received from {device.DeviceName}");
                return configJson;
            }
            Log($"Sync config failed: {response.StatusCode}");
            return null;
        }
        catch (Exception ex)
        {
            Log($"Sync config error: {ex.Message}");
            return null;
        }
    }

    // === Private methods ===

    private async Task BroadcastDiscoveryAsync(CancellationToken ct)
    {
        if (_udpClient == null) return;
        try
        {
            var config = ConfigManager.Load();
            var info = new { deviceId = Environment.MachineName, deviceName = config.Sync.DeviceName, app = "FairyAI", version = "1.3.0A" };
            var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(info));
            foreach (var ep in new[] { new IPEndPoint(IPAddress.Broadcast, 53317), new IPEndPoint(IPAddress.Broadcast, 53318) })
            { try { await _udpClient.SendAsync(data, data.Length, ep); } catch { } }
        }
        catch { }
    }

    private async Task ListenDiscoveryAsync(CancellationToken ct)
    {
        if (_udpClient == null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await _udpClient.ReceiveAsync(ct);
                var doc = JsonDocument.Parse(Encoding.UTF8.GetString(result.Buffer));
                var root = doc.RootElement;
                var deviceId = root.TryGetProperty("deviceId", out var id) ? id.GetString() ?? "" : "";
                var deviceName = root.TryGetProperty("deviceName", out var name) ? name.GetString() ?? "" : "";
                if (!string.IsNullOrEmpty(deviceId) && deviceId != Environment.MachineName)
                    AddOrUpdateDevice(deviceId, deviceName, $"http://{result.RemoteEndPoint.Address}:9877");
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task ScanKnownDevicesLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await ScanKnownDevicesAsync();
            try { await Task.Delay(10000, ct); } catch { break; }
        }
    }

    private async Task ScanKnownDevicesAsync()
    {
        foreach (var device in _devices.Where(d => d.IsRemote).ToList())
        {
            try
            {
                var response = await _http.GetStringAsync($"{device.Endpoint}/announce");
                var doc = JsonDocument.Parse(response);
                if (doc.RootElement.TryGetProperty("deviceName", out var name))
                    device.DeviceName = name.GetString() ?? device.DeviceName;
            }
            catch { }
        }
    }

    private void AddOrUpdateDevice(string deviceId, string deviceName, string endpoint)
    {
        var existing = _devices.FirstOrDefault(d => d.DeviceId == deviceId);
        if (existing == null)
        {
            _devices.Add(new DeviceInfo { DeviceId = deviceId, DeviceName = deviceName, Endpoint = endpoint, Protocol = "http" });
            Log($"Device discovered: {deviceName} ({deviceId})");
        }
        else { existing.Endpoint = endpoint; existing.DeviceName = deviceName; }
    }

    private void LoadKnownDevices()
    {
        try
        {
            if (File.Exists(_knownDevicesPath))
            {
                var saved = JsonSerializer.Deserialize<List<DeviceInfo>>(File.ReadAllText(_knownDevicesPath));
                if (saved != null) foreach (var d in saved) _devices.Add(d);
            }
        }
        catch { }
    }

    private void SaveKnownDevices()
    {
        try
        {
            var json = JsonSerializer.Serialize(_devices.Where(d => d.IsRemote).ToList(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_knownDevicesPath, json);
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _http.Dispose();
    }

    private void Log(string msg)
    {
        try { File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] [LocalSend] {msg}\n"); } catch { }
    }
}
