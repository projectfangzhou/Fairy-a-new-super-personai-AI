using MyAiAssistant.Services;

namespace FairyAI.Linux;

/// <summary>
/// The Linux-side facts about updates that need no window: which version is running, where the
/// shared update service keeps its state, and how that state reads in the status bar.
///
/// Signature verification, platform selection (the signed <c>ubuntu</c> release entry), the
/// rolling manifest state and the download all live in the shared <see cref="SignedUpdateService"/>.
/// This type only feeds it Linux paths and turns its state into honest Chinese text. Linux stages a
/// SHA-256-verified tar.gz and never installs it: a preview archive has no installer, and replacing
/// a running directory is a manual step.
/// </summary>
public static class LinuxUpdate
{
    /// <summary>The same file name the PC installer bundles; copied to the output/publish directory.</summary>
    public const string ConfigFileName = "updates.json";

    /// <summary>The signed manifest the bundled updates.json points at.</summary>
    public const string DefaultManifestUrl = "https://projectark-fairy.de5.net/update-manifest.json";

    /// <summary>
    /// The technical version used for update comparison (<c>3.0.0-alpha.3</c>), not the public
    /// label (<c>仙灵  alpha 3</c>) and not <see cref="System.Reflection.AssemblyName.Version"/>
    /// (<c>3.0.0.0</c>): as a stable 3.0.0.0 every alpha manifest would compare as older and never
    /// be offered, and the public label cannot be ordered by the shared service. The label is
    /// applied only when text is shown (see <see cref="ProductVersion.DisplayFor"/>). The technical
    /// number lives in one place, <see cref="ProductVersion.Technical"/>, so the manifest and the
    /// running client cannot drift apart silently.
    /// </summary>
    public static string CurrentVersion() => ProductVersion.Technical;

    /// <summary>Snapshot of the shared service's observable state plus Linux's own "checking" and
    /// "has checked at least once" flags. The service starts in Status "disabled"; until a check
    /// has actually run that means "not checked yet", not "updates are disabled".</summary>
    public static LinuxUpdateState Capture(SignedUpdateService service, bool checking = false,
        bool checkedOnce = false) => new(
        service.CurrentVersion,
        service.Status,
        service.AvailableVersion,
        service.DownloadState,
        service.ReadyPath,
        service.DownloadError,
        service.DownloadedBytes,
        service.DownloadTotal,
        service.AutoUpdate,
        checking,
        checkedOnce);

    /// <summary>
    /// One honest status line for the status bar and the settings page. Ready always names the
    /// staged archive and says Linux will not install it, because a tar.gz preview has no installer
    /// and replacing the running directory is a manual step.
    /// </summary>
    public static string Describe(LinuxUpdateState state)
    {
        // Public labels: "仙灵  alpha 3" (two spaces), never the retired V3.0.0 codename. The
        // technical SemVer stays in LinuxUpdateState and in the manifest/archive names.
        var version = string.IsNullOrWhiteSpace(state.AvailableVersion)
            ? "新版本"
            : ProductVersion.DisplayFor(state.AvailableVersion);
        if (state.DownloadState == "downloading")
        {
            var progress = state.DownloadTotal is > 0 && state.DownloadedBytes > 0
                ? $" {Math.Min(100, state.DownloadedBytes * 100 / state.DownloadTotal.Value)}%"
                : "";
            return $"正在下载更新 {version}…{progress}";
        }
        if (state.DownloadState == "ready" && !string.IsNullOrWhiteSpace(state.ReadyPath))
        {
            return $"更新 {version} 已下载并通过 SHA-256 校验：{state.ReadyPath}。" +
                   "Linux 预览版不自动安装；退出后解压替换（或到发布中心手动下载）。";
        }
        if (state.DownloadState == "failed")
        {
            return $"更新 {version} 下载失败：{state.DownloadError ?? "未知原因"}。可在设置里点『重试下载』。";
        }
        if (state.Checking) return "正在检查更新…";
        if (!state.Checked && state.Status == "disabled") return "尚未检查更新。";
        return state.Status switch
        {
            "available" => state.AutoUpdate
                ? $"发现新版本 {version}，正在准备下载…"
                : $"发现新版本 {version}。自动更新已关闭；可在设置里点『下载更新』。",
            "current" => $"已是最新版本（{ProductVersion.DisplayFor(state.CurrentVersion)}）。",
            "error" => "检查更新失败（网络或签名清单异常）；可稍后重试。",
            "disabled" => "更新未启用（随包 updates.json 缺失、为空或配置无效）。",
            "key-mismatch" => "更新配置的公钥与内置信任公钥不一致，已拒绝检查。",
            "uncomparable" => "版本号无法比较或清单里的 Linux 发布条目不可用，已跳过更新。",
            _ => "尚未检查更新。"
        };
    }
}

/// <summary>What <see cref="LinuxUpdate.Describe"/> needs; a value snapshot so it can be rendered
/// on the UI thread from any event handler.</summary>
public sealed record LinuxUpdateState(
    string CurrentVersion,
    string Status,
    string? AvailableVersion,
    string DownloadState,
    string? ReadyPath,
    string? DownloadError,
    long DownloadedBytes,
    long? DownloadTotal,
    bool AutoUpdate,
    bool Checking = false,
    bool Checked = false);
