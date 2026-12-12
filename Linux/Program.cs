using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using MyAiAssistant.Services.Theme;

namespace FairyAI.Linux;

/// <summary>
/// The Linux entry point.
///
/// Everything that can be decided without a display is decided first and written to the log, so a
/// headless run (a server, a CI box, an SSH session that forgot to forward X) explains itself
/// instead of dying on a null window.
/// </summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        LinuxPaths.Ensure();
        Log("fairy-linux 启动");

        var config = LinuxConfig.Load();
        var distribution = LinuxPlatform.Distribution() ?? "未知发行版";
        var display = LinuxPlatform.DisplayServer();
        Log($"发行版：{distribution}（{(LinuxPlatform.IsVerified(distribution) ? "已验证" : "社区兼容")}）");
        Log($"图形会话：{display}");
        if (LinuxPlatform.ScreenAutomationRefusal() is { } refusal) Log("屏幕操作：" + refusal);

        if (!LinuxPlatform.HasDisplay())
        {
            // There is nothing to show. Say what is available instead, and exit non-zero so a
            // script can tell "no display" from "crashed".
            Log("没有图形会话，界面不启动。设置与状态仍可在 ~/.config/fairyai 下查看。");
            Console.Error.WriteLine("没有可用的图形会话（DISPLAY / WAYLAND_DISPLAY 都为空）。");
            Console.Error.WriteLine("仙灵 Linux 的界面需要桌面会话；无头机器请用家目录下的配置文件与日志。");
            Environment.Exit(2);
        }

        try
        {
            BuildAvaloniaApp(config).StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log("启动失败：" + ex);
            Console.Error.WriteLine("启动失败：" + ex.Message);
            Environment.Exit(1);
        }
    }

    public static AppBuilder BuildAvaloniaApp(LinuxConfig? config = null) =>
        AppBuilder.Configure(() => new FairyApp(config ?? LinuxConfig.Load()))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    internal static void Log(string message)
    {
        try
        {
            LinuxPaths.Ensure();
            File.AppendAllText(LinuxPaths.LogFile, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging is a convenience; failing to log must never stop the app.
        }
    }
}

internal sealed class FairyApp : Application
{
    private readonly LinuxConfig _config;

    public FairyApp(LinuxConfig config) => _config = config;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());

        // 纸与墨也在 Linux 上成立：同一套令牌，不因为换了平台就长成另一个产品。
        RequestedThemeVariant = _config.Appearance.ThemeValue == FairyTheme.Paper
            ? Avalonia.Styling.ThemeVariant.Light
            : Avalonia.Styling.ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(_config);
            desktop.Exit += (_, _) => Program.Log("fairy-linux 退出");
        }

        base.OnFrameworkInitializationCompleted();
    }
}