using System.Drawing;
using System.IO;
using System.Windows.Forms;
using MyAiAssistant.Windows;

namespace MyAiAssistant.Services;

/// <summary>
/// System tray icon with context menu. Manages show/hide windows and quick actions.
/// </summary>
public class TrayIconService : IDisposable
{
    private NotifyIcon? _notifyIcon;
    private readonly DynamicIslandWindow _island;
    private readonly Func<bool, bool> _setAutoStart;
    private readonly Action _showClipboardHistory;
    private readonly Action _showOllamaSetup;
    private readonly Action _showDevicePairing;
    private readonly Action? _showDashboardAccess;
    private readonly Action? _showFairyCode;
    private readonly Action? _showUpdates;
    private readonly string _logPath;
    private AdbControlWindow? _adbWindow;

    public event Action? ExitRequested;

    public TrayIconService(
        DynamicIslandWindow island,
        Func<bool, bool> setAutoStart,
        Action showClipboardHistory,
        Action showOllamaSetup,
        Action showDevicePairing,
        Action? showDashboardAccess = null,
        Action? showFairyCode = null,
        Action? showUpdates = null)
    {
        _island = island;
        _setAutoStart = setAutoStart;
        _showClipboardHistory = showClipboardHistory;
        _showOllamaSetup = showOllamaSetup;
        _showDevicePairing = showDevicePairing;
        _showDashboardAccess = showDashboardAccess;
        _showFairyCode = showFairyCode;
        _showUpdates = showUpdates;
        _logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log");
    }

    public void Show()
    {
        var icon = LoadIcon();
        _notifyIcon = new NotifyIcon
        {
            Text = "仙灵 · 桌面助手",
            Icon = icon,
            Visible = true,
            ContextMenuStrip = BuildContextMenu()
        };

        _notifyIcon.DoubleClick += (_, _) => ToggleVisibility();
        Log("Tray icon shown");
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();

        var showHide = new ToolStripMenuItem("显示/隐藏");
        showHide.Click += (_, _) => ToggleVisibility();
        menu.Items.Add(showHide);

        var autoStart = new ToolStripMenuItem("开机自启");
        autoStart.Checked = AutoStartService.IsEnabled();
        autoStart.Click += (_, e) =>
        {
            var newState = !autoStart.Checked;
            autoStart.Checked = _setAutoStart(newState);
        };
        menu.Items.Add(autoStart);

        var clipboard = new ToolStripMenuItem("剪贴板历史");
        clipboard.Click += (_, _) => _showClipboardHistory();
        menu.Items.Add(clipboard);

        var ollama = new ToolStripMenuItem("本地模型部署");
        ollama.Click += (_, _) => _showOllamaSetup();
        menu.Items.Add(ollama);

        var pairing = new ToolStripMenuItem("设备互联配对");
        pairing.Click += (_, _) => _showDevicePairing();
        menu.Items.Add(pairing);

        if (_showFairyCode is not null)
        {
            var fairyCode = new ToolStripMenuItem("Fairy Code 终端");
            fairyCode.Click += (_, _) => _showFairyCode();
            menu.Items.Add(fairyCode);
        }

        if (_showDashboardAccess is not null)
        {
            var dashboard = new ToolStripMenuItem("Agent 控制中心");
            dashboard.Click += (_, _) => _showDashboardAccess();
            menu.Items.Add(dashboard);
        }

        if (_showUpdates is not null)
        {
            var updates = new ToolStripMenuItem("检查更新");
            updates.Click += (_, _) => _showUpdates();
            menu.Items.Add(updates);
        }

        var harness = new ToolStripMenuItem("DeepSeek Harness 规划助手");
        harness.Click += (_, _) => System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            var window = System.Windows.Application.Current.Windows.OfType<DeepSeekHarnessWindow>().FirstOrDefault();
            if (window == null) new DeepSeekHarnessWindow().Show();
            else window.Activate();
        });
        menu.Items.Add(harness);

        var adb = new ToolStripMenuItem("USB ADB 手机操控");
        adb.Click += (_, _) =>
        {
            if (_adbWindow == null)
            {
                _adbWindow = new AdbControlWindow();
                _adbWindow.Closed += (_, _) => _adbWindow = null;
            }
            _adbWindow.Show();
            _adbWindow.Activate();
        };
        menu.Items.Add(adb);

        menu.Items.Add(new ToolStripSeparator());

        var exit = new ToolStripMenuItem("退出 Fairy AI");
        exit.Click += (_, _) =>
        {
            _notifyIcon?.Dispose();
            ExitRequested?.Invoke();
        };
        menu.Items.Add(exit);

        return menu;
    }

    private void ToggleVisibility()
    {
        if (_island.IsVisible)
        {
            _island.Hide();
            Log("Windows hidden to tray");
        }
        else
        {
            // 恢复时保持它原来的状态：收起是药丸，展开就是对话面板。
            _island.Show();
            Log("Windows shown from tray");
        }
    }

    /// <summary>Show a tray balloon notification.</summary>
    public void Notify(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try
        {
            _notifyIcon?.ShowBalloonTip(3000, title, message, icon);
        }
        catch { }
    }

    /// <summary>
    /// Show a notification that runs <paramref name="onClick"/> when the user clicks the balloon.
    /// Used when a background task finishes and the result lives somewhere else: a notice the
    /// user cannot act on is only half a notice.
    /// </summary>
    public void Notify(string title, string message, Action? onClick, ToolTipIcon icon = ToolTipIcon.Info)
    {
        var handler = onClick;
        try
        {
            _notifyIcon?.ShowBalloonTip(5000, title, message, icon);
        }
        catch { }

        if (handler is null) return;
        // Balloon clicks arrive on this event; unsubscribe after one use so a later notice
        // does not jump to the same place.
        void OnClicked(object? sender, EventArgs args)
        {
            try { handler(); }
            finally { _notifyIcon?.BalloonTipClicked -= OnClicked; }
        }

        try { if (_notifyIcon is not null) _notifyIcon.BalloonTipClicked += OnClicked; }
        catch { }
    }

    private static System.Drawing.Icon LoadIcon()
    {
        // The same app icon as the executable and the window. The tray wants the small
        // frame; when the shipped file is missing we fall back to the executable's own icon
        // rather than painting a placeholder that belongs to no brand.
        var assets = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "appicon.ico");
        if (File.Exists(assets))
        {
            try { return new System.Drawing.Icon(assets, System.Windows.Forms.SystemInformation.SmallIconSize); }
            catch { /* fall through to the executable icon */ }
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } fromExe)
                return fromExe;
        }
        catch { /* the old fallback below still gives the tray a visible mark */ }

        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(15, 14, 20));
            g.FillEllipse(brush, 2, 2, 28, 28);
            using var ring = new System.Drawing.Pen(System.Drawing.Color.FromArgb(90, 140, 255), 3f);
            g.DrawEllipse(ring, 7, 7, 18, 18);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    private void Log(string msg)
    {
        try { File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] [Tray] {msg}\n"); } catch { }
    }

    public void Dispose()
    {
        _adbWindow?.Close();
        _notifyIcon?.Dispose();
        _notifyIcon = null;
    }
}
