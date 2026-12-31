using System.Windows;
using MyAiAssistant.Services;

namespace MyAiAssistant.Windows;

/// <summary>
/// 设备互联窗口：显示局域网服务状态、生成/展示配对码、列出已配对设备。
/// 配对码明文只在生成后短暂显示在窗口中，落盘的只有加盐哈希。
/// </summary>
public partial class DevicePairingWindow : Window
{
    private readonly ConnectivityManager _connectivity;

    public DevicePairingWindow(ConnectivityManager connectivity)
    {
        InitializeComponent();
        _connectivity = connectivity;
        RefreshStatus();
        RefreshPairedDevices();
    }

    private void RefreshStatus(string? startError = null)
    {
        var config = ConfigManager.Load();
        var lan = _connectivity.Lan;

        if (lan.IsRunning && lan.IsReachableFromNetwork)
        {
            LanStatusText.Text = $"运行中，本机端点：{lan.LocalEndpoint}。手机与电脑需在同一 Wi-Fi；首次启动若弹出 Windows 防火墙提示，请允许仙灵访问专用网络。";
            LanStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0x6E, 0xE7, 0xB7));
        }
        else if (lan.IsRunning)
        {
            LanStatusText.Text = $"仅本机监听（{lan.LocalEndpoint}），手机无法连接；请检查 config.json 的 Sync.EnableLan。";
            LanStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xF8, 0x97, 0x97));
        }
        else
        {
            var reason = startError ?? lan.LastError;
            LanStatusText.Text = "未运行。点「生成新配对码」会同时开启局域网服务，并在下方显示 http://电脑IP:9877。"
                + (string.IsNullOrEmpty(reason) ? "" : $" 最近错误：{reason}");
            LanStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xF8, 0x97, 0x97));
        }

        if (string.IsNullOrEmpty(config.Sync.PairingCode))
        {
            PairingCodeText.Text = "未设置";
            PairingHintText.Text = "点击「生成新配对码」，然后在手机端「看板 → 设备连接 → 连接到电脑」输入显示的 6 位数字";
        }
        else
        {
            PairingCodeText.Text = "●●●●●●";
            PairingHintText.Text = "已设置配对码（明文不保存，无法回看）。如遗忘请点击「生成新配对码」";
        }
    }

    private void RefreshPairedDevices()
    {
        // Use the persisted token store, not the in-memory "paired this session" map: the window
        // used to show "暂无已配对设备" after a restart even though the phone was still paired.
        var devices = PairedDeviceTokens.Shared.Devices
            .Select(name => $"{name}（令牌有效；可在控制中心「手机任务摘要」撤销）")
            .ToList();
        PairedDevicesList.ItemsSource = devices.Count > 0
            ? devices
            : new List<string> { "暂无已配对设备" };
    }

    private async void OnStopLanClick(object sender, RoutedEventArgs e)
    {
        await _connectivity.StopLanAsync();
        RefreshStatus();
        RefreshPairedDevices();
    }

    private async void OnGenerateCodeClick(object sender, RoutedEventArgs e)
    {
        var code = ConfigManager.GeneratePairingCode();
        var config = ConfigManager.Load();
        // Generating a code is the explicit opt-in to open the LAN port for pairing. Without these
        // two flags the server either never started or bound loopback only, which is why the phone
        // could not reach it.
        config.Sync.Enabled = true;
        config.Sync.EnableLan = true;
        config.Sync.PairingCode = ConfigManager.HashPairingCode(code);
        ConfigManager.Save(config);

        PairingCodeText.Text = code;
        PairingHintText.Text = "手机端：底部「看板」→「设备连接」→「连接到电脑」→ 搜索并选中这台电脑（或手动添加上方地址）→ 输入这 6 位配对码。关闭窗口后将无法回看。";

        var (ok, message) = await _connectivity.StartLanAsync();
        RefreshStatus(ok ? null : message);
        RefreshPairedDevices();
    }
}
