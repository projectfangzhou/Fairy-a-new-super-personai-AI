using System.IO;

namespace MyAiAssistant.Services;

/// <summary>
/// Orchestrates the connectivity services: Bluetooth/LAN sync and NAT traversal. There is no
/// third-party relay hop — a message leaves this machine only over the user's own network, or over
/// an encrypted transfer the user started from the pairing surface.
/// </summary>
public class ConnectivityManager : IDisposable
{
    private readonly BluetoothSyncService _bluetooth;
    private readonly LanSyncService _lan;
    private readonly NatTraversalService _natTraversal;
    private SyncConfig _config;
    private readonly string _logPath;

    public BluetoothSyncService Bluetooth => _bluetooth;
    public LanSyncService Lan => _lan;
    public NatTraversalService NatTraversal => _natTraversal;

    public bool IsAnyRunning => _bluetooth.IsRunning || _lan.IsRunning;

    /// <summary>Task summaries a paired phone may read. Forwarded to the LAN service.</summary>
    public Func<IReadOnlyList<TaskSummary>>? SummarySource
    {
        get => _lan.SummarySource;
        set => _lan.SummarySource = value;
    }

    /// <summary>Task list and pending approvals for a paired phone. Forwarded to the LAN service.</summary>
    public PairedTaskBridge? PairedTasks
    {
        get => _lan.TaskBridge;
        set => _lan.TaskBridge = value;
    }

    /// <summary>Note sync with a paired phone. Forwarded to the LAN service.</summary>
    public PairedNoteBridge? PairedNotes
    {
        get => _lan.NoteBridge;
        set => _lan.NoteBridge = value;
    }

    public event EventHandler<SyncMessageReceivedEventArgs>? MessageReceived;
    public event EventHandler<FileTransferEventArgs>? FileReceived;

    public ConnectivityManager()
    {
        _logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log");
        _config = ConfigManager.Load().Sync;

        _bluetooth = new BluetoothSyncService();
        _lan = new LanSyncService();
        _natTraversal = new NatTraversalService();

        // Wire up events
        _bluetooth.MessageReceived += (_, e) => MessageReceived?.Invoke(this, e);
        _lan.MessageReceived += (_, e) => MessageReceived?.Invoke(this, e);
        _lan.FileReceived += (_, e) => FileReceived?.Invoke(this, e);
    }

    public async Task StartAllAsync()
    {
        // Reload instead of reusing the config snapshot from construction: the pairing window
        // turns Sync.Enabled on at runtime, and a stale snapshot would leave the LAN server down.
        _config = ConfigManager.Load().Sync;
        if (!_config.Enabled)
        {
            Log("Sync disabled in config");
            return;
        }

        if (_config.EnableBluetooth)
        {
            await _bluetooth.StartAsync();
            Log("Bluetooth sync started");
        }

        if (_config.EnableLan)
        {
            var (ok, message) = await StartLanAsync();
            if (!ok) Log("LAN sync failed: " + message);
        }
    }

    /// <summary>
    /// Starts the phone-facing LAN server using the current saved config. Used at startup and by the
    /// pairing window after it turns sync on; returns the endpoint or the concrete failure reason.
    /// </summary>
    public async Task<(bool Ok, string Message)> StartLanAsync()
    {
        _config = ConfigManager.Load().Sync;
        if (!_config.EnableLan)
            return (false, "局域网同步在配置中被关闭（EnableLan=false）");

        await _lan.StartServerAsync(_config.FileServerPort);
        if (!_lan.IsRunning)
            return (false, $"局域网服务启动失败：{_lan.LastError ?? "端口被占用或权限不足"}");

        Log($"LAN sync started on {_lan.LocalEndpoint}");

        // Start NAT traversal if configured.
        var natConfig = ConfigManager.Load().NatTraversal;
        if (natConfig.Enabled)
        {
            await _natTraversal.StartAsync(_config.FileServerPort);
        }

        return (true, _lan.LocalEndpoint);
    }

    public async Task StopAllAsync()
    {
        await _bluetooth.StopAsync();
        await _lan.StopAsync();
        _natTraversal.Stop();
        Log("All sync services stopped");
    }

    /// <summary>
    /// Stops the phone-facing LAN server and persists EnableLan=false, so the next launch does not
    /// silently open the port again. Generating a new pairing code turns it back on.
    /// </summary>
    public async Task StopLanAsync()
    {
        await _lan.StopAsync();
        _natTraversal.Stop();

        var config = ConfigManager.Load();
        if (config.Sync.EnableLan)
        {
            config.Sync.EnableLan = false;
            ConfigManager.Save(config);
        }
        _config = config.Sync;
        Log("LAN sync stopped by user");
    }

    public async Task SendCommandAsync(string command, string payload)
    {
        if (_bluetooth.IsRunning)
            await _bluetooth.SendCommandAsync(command, payload);
        if (_lan.IsRunning)
            await _lan.SendCommandAsync(command, payload);
    }

    public async Task<string> SendFileAsync(string filePath)
    {
        if (_lan.IsRunning)
        {
            var device = await _lan.DiscoverDeviceAsync();
            if (device != null)
                return await _lan.SendFileAsync(filePath, device.Endpoint);
        }
        return "No device available";
    }

    public void Dispose()
    {
        StopAllAsync().Wait();
        _bluetooth.Dispose();
        _lan.Dispose();
        _natTraversal.Dispose();
    }

    private void Log(string msg)
    {
        try { File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] [Sync] {msg}\n"); } catch { }
    }
}
