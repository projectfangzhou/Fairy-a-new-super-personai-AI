using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using MyAiAssistant.Services;

namespace MyAiAssistant.Windows;

/// <summary>
/// The one place a user can see, start and control updates. State is read from the shared
/// SignedUpdateService, so the tray notices, the automatic download and this window always
/// describe the same thing. The window polls a snapshot; it does not own the update lifecycle.
/// </summary>
public partial class UpdateWindow : Window
{
    private const string ReleasePage = "https://projectark-fairy.de5.net/release/";
    private readonly SignedUpdateService _service;
    private readonly Action? _restartRequested;
    private readonly DispatcherTimer _refresh;
    private bool _initializing = true;
    private bool _checking;

    public UpdateWindow(SignedUpdateService service, Action? restartRequested = null)
    {
        InitializeComponent();
        _service = service;
        _restartRequested = restartRequested;
        VersionText.Text = $"当前版本 {ProductVersion.DisplayFor(service.CurrentVersion)}";
        AutoUpdateCheck.IsChecked = service.AutoUpdate;
        _initializing = false;
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _refresh.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _refresh.Start(); };
        Closed += (_, _) => _refresh.Stop();
    }

    private void Refresh()
    {
        if (!_initializing && AutoUpdateCheck.IsChecked != _service.AutoUpdate)
        {
            _initializing = true;
            AutoUpdateCheck.IsChecked = _service.AutoUpdate;
            _initializing = false;
        }

        var state = _service.DownloadState;
        var available = _service.AvailableVersion;
        var availableLabel = ProductVersion.DisplayFor(available);
        var ready = _service.IsReady;
        var error = _service.DownloadError;
        var downloading = state == "downloading";

        if (_checking)
            StatusText.Text = "正在检查更新…";
        else if (downloading)
            StatusText.Text = $"正在下载 {availableLabel}…";
        else if (ready)
            StatusText.Text = _service.AutoUpdate
                ? $"{availableLabel} 已下载并通过 SHA-256 校验。退出仙灵时会自动安装；也可以立即重启安装。"
                : $"{availableLabel} 已下载并通过 SHA-256 校验。自动更新已关闭；可以立即重启安装。";
        else if (state == "failed")
            StatusText.Text = $"下载 {availableLabel} 失败，可重试。";
        else if (available is not null)
            StatusText.Text = _service.AutoUpdate
                ? $"发现新版本 {availableLabel}，正在准备自动下载…"
                : $"发现新版本 {availableLabel}。自动更新已关闭，可点「下载更新」。";
        else
            StatusText.Text = _service.Status switch
            {
                "current" => "当前已是最新版本。",
                "disabled" => "未配置更新清单（updates.json），无法检查更新。",
                "uncomparable" => "清单版本号无法比较，已按不更新处理。",
                "key-mismatch" => "清单公钥与本机固定公钥不一致，已拒绝。",
                "error" => "检查更新失败：网络、清单格式、签名、回滚或有效期校验未通过。",
                _ => "尚未检查更新。"
            };

        ErrorText.Text = state == "failed"
            ? (error ?? "下载更新时发生错误。")
            : _service.Status == "error" && available is null ? "本次检查未通过，未接受任何更新。" : "";
        ErrorText.Visibility = string.IsNullOrEmpty(ErrorText.Text) ? Visibility.Collapsed : Visibility.Visible;

        DownloadProgress.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        if (downloading)
        {
            var total = _service.DownloadTotal;
            var bytes = _service.DownloadedBytes;
            if (total is > 0)
            {
                DownloadProgress.IsIndeterminate = false;
                DownloadProgress.Value = Math.Clamp(bytes * 100.0 / total.Value, 0, 100);
                ProgressText.Text = $"{Megabytes(bytes)} / {Megabytes(total.Value)} MB（{Math.Clamp(bytes * 100.0 / total.Value, 0, 100):0}%）";
            }
            else
            {
                DownloadProgress.IsIndeterminate = true;
                ProgressText.Text = $"{Megabytes(bytes)} MB";
            }
        }
        else
        {
            ProgressText.Text = "";
        }

        CheckButton.IsEnabled = !_checking && !downloading;
        CheckButton.Content = _checking ? "检查中…" : "检查更新";
        DownloadButton.Visibility = available is not null && !ready && !downloading ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.IsEnabled = available is not null && !_checking;
        InstallButton.IsEnabled = ready && !_checking;
    }

    private static string Megabytes(long bytes) => (bytes / 1048576.0).ToString("0.0");

    private async void OnCheckClick(object sender, RoutedEventArgs e)
    {
        if (_checking || _service.IsDownloading) return;
        _checking = true;
        Refresh();
        try
        {
            await _service.CheckOnceAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorText.Text = "检查更新失败：" + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _checking = false;
            Refresh();
        }
        if (_service.AutoUpdate && _service.AvailableVersion is not null && !_service.IsReady && !_service.IsDownloading)
            _ = _service.DownloadAsync();
    }

    private void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_service.AvailableVersion is null || _service.IsDownloading || _service.IsReady) return;
        _ = _service.DownloadAsync();
    }

    private void OnAutoUpdateChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _service.AutoUpdate = AutoUpdateCheck.IsChecked == true;
        if (_service.AutoUpdate && _service.AvailableVersion is not null && !_service.IsReady && !_service.IsDownloading)
            _ = _service.DownloadAsync();
        Refresh();
    }

    private void OnInstallClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        if (!_service.TryStartInstall(relaunch: true, quiet: false, out var message))
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        // Close this window first so no timer can touch the service while the app shuts down;
        // the App callback then starts Shutdown, and OnExit runs the install helper.
        Close();
        if (_restartRequested is not null) _restartRequested();
        else Application.Current?.Shutdown();
    }

    private void OnReleaseClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(ReleasePage) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            ErrorText.Text = "打不开浏览器：" + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
