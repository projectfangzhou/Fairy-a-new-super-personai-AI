using FairyAI_Android.Services;
using FairyAI_Android.Services.Theme;
using Microsoft.Extensions.DependencyInjection;

namespace FairyAI_Android;

public partial class App : Application
{
    private static readonly string LogPath = Path.Combine(FileSystem.AppDataDirectory, "fairy.log");
    private readonly SignedUpdateService _updates;
    private readonly IUpdateInstaller _installer;
    private readonly object _failureAlertGate = new();
    private Window? _window;
    private int _availablePromptOpen;
    private int _installPromptOpen;
    private string? _failedAlertVersion;

    public App(SignedUpdateService updates, IUpdateInstaller installer)
    {
        InitializeComponent();
        _updates = updates;
        _installer = installer;

        // The app is the only place that shows update dialogs. The settings card shows the same
        // service's state and buttons, so a download or install prompt is never duplicated.
        _updates.UpdateAvailable += OnUpdateAvailable;
        _updates.UpdateReady += OnUpdateReady;
        _updates.AutoDownloadFailed += OnAutoDownloadFailed;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        StartReminders();
        StartNoteSync();
        ApplyStartupTheme();

        var window = ConfigManager.NeedsSetup()
            ? new Window(new NavigationPage(new Pages.SetupWizardPage()))
            : new Window(new AppShell());
        _window = window;
        // Foreground-only loop: checks immediately on activation/resume and then every 6 hours.
        // With auto-update on it also downloads; leaving the app cancels an in-flight download.
        window.Activated += (_, _) => _updates.StartForeground();
        window.Resumed += (_, _) => _updates.StartForeground();
        window.Deactivated += (_, _) => _updates.StopForeground();
        window.Stopped += (_, _) => _updates.StopForeground();
        window.Destroying += (_, _) =>
        {
            _updates.UpdateAvailable -= OnUpdateAvailable;
            _updates.UpdateReady -= OnUpdateReady;
            _updates.AutoDownloadFailed -= OnAutoDownloadFailed;
            _updates.Dispose();
        };
        return window;
    }

    private Page? CurrentPage => _window?.Page ?? Windows.FirstOrDefault()?.Page;

    /// <summary>
    /// Auto-update is off: a check still finds the new version and tells the user where to download
    /// it. With auto-update on this dialog is skipped — the service is already downloading and the
    /// install prompt appears once the APK is verified.
    /// </summary>
    private void OnUpdateAvailable(object? sender, string version)
    {
        if (_updates.AutoUpdateEnabled) return;
        if (Interlocked.Exchange(ref _availablePromptOpen, 1) != 0) return;
        _ = ShowUpdateAvailableAsync(version);
    }

    private async Task ShowUpdateAvailableAsync(string version)
    {
        try
        {
            var page = CurrentPage;
            if (page is null) return;
            await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(
                "发现新版本",
                $"{ProductVersion.DisplayFor(version)} 已发布，更新信息已通过签名验证。自动更新已关闭，可到「设置 → 软件更新」手动下载并安装。",
                "知道了"));
        }
        catch (Exception ex) { Log("Update", ex); }
        finally { Interlocked.Exchange(ref _availablePromptOpen, 0); }
    }

    /// <summary>
    /// A verified APK is staged: ask whether to install. A "yes" hands the file to the system
    /// installer through FileProvider; Android always shows its own confirmation on top.
    /// </summary>
    private void OnUpdateReady(object? sender, string version)
    {
        if (Interlocked.Exchange(ref _installPromptOpen, 1) != 0) return;
        _ = PromptInstallAsync(version);
    }

    private async Task PromptInstallAsync(string version)
    {
        try
        {
            var page = CurrentPage;
            var path = _updates.ReadyPath;
            if (page is null || path is null) return;
            // The download already checked SHA-256; check it again right before handing the file
            // over, so a staged APK replaced on disk is never sent to the system installer.
            if (!await _updates.VerifyReadyAsync().ConfigureAwait(false))
            {
                _updates.DiscardReady();
                await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(
                    "安装更新", "更新安装包校验失败（可能已损坏或被替换），请到「设置 → 软件更新」重新下载。", "知道了"));
                return;
            }
            var install = await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(
                "更新已下载",
                $"已下载并校验 {ProductVersion.DisplayFor(version)}，可以安装了。Android 不允许应用静默安装，接下来会打开系统安装器，由你确认安装。现在安装吗？",
                "安装", "稍后"));
            if (!install) return;

            var result = await MainThread.InvokeOnMainThreadAsync(() => _installer.Install(path));
            if (result.Status == UpdateInstallStatus.Started) return;
            // Includes the "allow install unknown apps" guidance (the settings screen was opened)
            // and readable messages for a missing installer or a missing/denied file.
            await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync("安装更新", result.Message, "知道了"));
        }
        catch (Exception ex) { Log("Update", ex); }
        finally { Interlocked.Exchange(ref _installPromptOpen, 0); }
    }

    /// <summary>An automatic download failed; once per version so the 6-hourly retry does not nag.</summary>
    private void OnAutoDownloadFailed(object? sender, UpdateFailure failure)
    {
        lock (_failureAlertGate)
        {
            if (_failedAlertVersion == failure.Version) return;
            _failedAlertVersion = failure.Version;
        }
        _ = ShowAlertAsync("更新下载失败", $"{failure.Message}\n\n可到「设置 → 软件更新」查看并重试。");
    }

    private async Task ShowAlertAsync(string title, string message)
    {
        try
        {
            var page = CurrentPage;
            if (page is null) return;
            await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(title, message, "知道了"));
        }
        catch (Exception ex) { Log("Update", ex); }
    }

    /// <summary>
    /// Applies the saved theme before the first frame.
    ///
    /// 必须同步做完再建窗口。之前这里是 Task.Run 丢给后台线程的，结果是 CreateWindow 已经把
    /// AppShell 和对话页建出来了、主题才换完一半——首屏就出现「底色是浅的、输入栏和文字还是深色」
    /// 这种半旧半新的界面。配置只是一个小 JSON，同步读一次比首帧错色划算得多。
    /// </summary>
    private static void ApplyStartupTheme()
    {
        try
        {
            ThemeManager.ApplyFromConfig();
        }
        catch (Exception ex)
        {
            Log("Theme", ex);
        }
    }

    /// <summary>
    /// Starts the reminder loop once per process. A failure here must not take the app down — the
    /// user would lose chat as well as reminders — so it is logged instead.
    /// </summary>
    private static void StartReminders()
    {
        // Same reasoning as note sync: everything that reads configuration or files happens off the
        // UI thread, so start-up cannot be held up by a lock someone else is holding.
        var services = IPlatformApplication.Current?.Services;
        if (services is null) return;

        _ = Task.Run(() =>
        {
            try
            {
                services.GetService<ReminderService>()?.Start();
            }
            catch (Exception ex)
            {
                Log("Reminder", ex);
            }
        });
    }

    /// <summary>Note sync only runs when the user turned it on; it is never started silently.</summary>
    private static void StartNoteSync()
    {
        // The switch lives in the config file, and reading the config can take a lock that another
        // thread may be holding. Doing it here — on the UI thread, inside CreateWindow — would put
        // that wait in front of the first frame, so it is handed to a worker.
        var services = IPlatformApplication.Current?.Services;
        if (services is null) return;

        _ = Task.Run(() =>
        {
            try
            {
                var notes = services.GetService<NoteSyncService>();
                if (notes is not null && ConfigManager.Load().Sync.NotesSyncEnabled) notes.Start();
            }
            catch (Exception ex)
            {
                Log("NoteSync", ex);
            }
        });
    }

    private static void Log(string tag, Exception ex)
    {
        try
        {
            File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] [{tag}] start failed: {ex.GetType().Name}\n");
        }
        catch (IOException)
        {
            // Nothing left to report to.
        }
    }
}

public class InvertBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        return value is bool b ? !b : false;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        return value is bool b ? !b : false;
    }
}
