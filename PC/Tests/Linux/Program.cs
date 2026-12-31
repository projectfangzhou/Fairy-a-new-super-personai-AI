using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FairyAI.Linux;
using MyAiAssistant.Services;
using MyAiAssistant.Services.Theme;

namespace Linux.Tests;

/// <summary>
/// What the Linux client promises, tested on the machine that builds it.
///
/// The platform rules, the config, the secret at rest and the local dashboard are all pure .NET, so
/// they run here without a desktop. The one thing that cannot be proven here is the window itself —
/// and the tests say so instead of pretending otherwise.
/// </summary>
internal static class Program
{
    private static int _checks;

    private static int Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "linux-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        // Every path this run touches stays inside the scratch folder: a test must never write to
        // the real home directory of the machine it runs on.
        LinuxPaths.ConfigHomeOverride = Path.Combine(root, "config");
        LinuxPaths.DataHomeOverride = Path.Combine(root, "data");
        try
        {
            PlatformFacts(root);
            ConfigRoundTrip(root);
            UpdateWiring(root);
            SecretAtRest(root);
            ChatSessionRules();
            DashboardSurface(root);
            ThemeIsShared();

            Console.WriteLine("  注意：窗口本身需要在目标发行版上跑一遍；这里覆盖的是不依赖桌面的部分。");
            Console.WriteLine($"All {_checks} linux checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ------------------------------------------------------------------ 1

    private static void PlatformFacts(string root)
    {
        var osRelease = Path.Combine(root, "os-release");
        File.WriteAllText(osRelease,
            "NAME=\"Ubuntu\"\nPRETTY_NAME=\"Ubuntu 24.04.1 LTS\"\nVERSION_ID=\"24.04\"\n");

        var distribution = LinuxPlatform.Distribution(osRelease);
        Check(distribution == "Ubuntu 24.04.1 LTS", "the distribution is read from os-release");
        Check(LinuxPlatform.IsVerified(distribution), "an Ubuntu LTS is a verified target");

        File.WriteAllText(osRelease, "PRETTY_NAME=\"Arch Linux\"\n");
        Check(!LinuxPlatform.IsVerified(LinuxPlatform.Distribution(osRelease)),
            "an unverified distribution is community-only, not claimed");

        Check(LinuxPlatform.Distribution(Path.Combine(root, "missing")) is null,
            "a missing os-release reads as unknown, not as empty text");

        Check(LinuxPlatform.VerifiedDistributions.Contains("Ubuntu 22.04 LTS"), "22.04 is listed");
        Check(LinuxPlatform.VerifiedDistributions.Contains("Ubuntu 24.04 LTS"), "24.04 is listed");
        Check(LinuxPlatform.VerifiedDistributions.Contains("Debian 12"), "Debian 12 is listed");
        Check(LinuxPlatform.Describe().Contains("社区兼容"), "the sentence says other distributions are community-only");

        // The display server decides whether screen automation may open at all.
        var savedWayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var savedSession = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        try
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "wayland-0");
            Check(LinuxPlatform.DisplayServer() == "Wayland", "WAYLAND_DISPLAY means Wayland");
            var refusal = LinuxPlatform.ScreenAutomationRefusal();
            Check(refusal is not null && refusal.Contains("Wayland"),
                "on Wayland screen automation is refused with the session named");

            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
            Check(LinuxPlatform.DisplayServer() == "X11", "an x11 session is recognised");

            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", null);
            Environment.SetEnvironmentVariable("DISPLAY", ":0");
            Check(LinuxPlatform.DisplayServer() == "X11", "a DISPLAY alone still means X11");

            Environment.SetEnvironmentVariable("DISPLAY", null);
            Check(LinuxPlatform.DisplayServer() == "无图形会话", "no display is reported as no session");
            Check(!LinuxPlatform.HasDisplay(), "and HasDisplay agrees");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", savedWayland);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", savedSession);
        }
    }

    // ------------------------------------------------------------------ 2

    private static void ConfigRoundTrip(string root)
    {
        var path = Path.Combine(root, "config.json");

        var missing = LinuxConfig.Load(path);
        Check(missing.LLM.Provider == "DeepSeek", "a fresh install gets a default provider");
        Check(!missing.LLM.IsUsable, "but no key means the model is not usable yet");

        var config = new LinuxConfig();
        config.LLM.Model = "deepseek-chat";
        config.LLM.ApiKey = "sk-test-1234567890";
        config.Appearance.Theme = nameof(FairyTheme.Ink);
        config.Save(path);

        Check(File.Exists(path), "saving writes the config file");
        var raw = File.ReadAllText(path);
        Check(!raw.Contains("sk-test-1234567890"), "the API key is not written in clear text");

        var loaded = LinuxConfig.Load(path);
        Check(loaded.LLM.ApiKey == "sk-test-1234567890", "the key round-trips through encryption");
        Check(loaded.LLM.IsUsable, "and the model counts as configured");
        Check(loaded.Appearance.ThemeValue == FairyTheme.Ink, "the theme round-trips");
        Check(loaded.Update.CheckAutomatically, "update checks are on by default");

        // A broken file is kept aside, not overwritten.
        File.WriteAllText(path, "{ not json");
        var recovered = LinuxConfig.Load(path);
        Check(recovered.LLM.Provider == "DeepSeek", "a broken config falls back to defaults");
        Check(Directory.GetFiles(root, "config.json.bad-*").Length == 1,
            "and the broken file is quarantined instead of being lost");
    }

    // ------------------------------------------------------------------ updates

    private static void UpdateWiring(string root)
    {
        // --- version comparison: technical SemVer, not AssemblyVersion or the public label ---
        var asm = typeof(Program).Assembly;
        Check(asm.GetName().Version?.ToString() == "3.0.0.0",
            "the test assembly's numeric version is 3.0.0.0, like the Linux app's");
        Check(LinuxUpdate.CurrentVersion() == "3.0.0-alpha.3" && LinuxUpdate.CurrentVersion() == ProductVersion.Technical,
            "the update version is the technical SemVer 3.0.0-alpha.3, not AssemblyVersion 3.0.0.0");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0-alpha.1") == true,
            "alpha.2 is newer than alpha.1");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.10", "3.0.0-alpha.2") == true,
            "alpha.10 is newer than alpha.2");
        Check(SignedUpdateService.IsNewer("3.0.0-beta.1", "3.0.0-alpha.9") == true,
            "beta.1 is newer than alpha.9");
        Check(SignedUpdateService.IsNewer("3.0.0", "3.0.0-rc.1") == true,
            "stable is newer than its release candidate");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.3", "3.0.0-alpha.3") == false,
            "the same version is not an update");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0-alpha.3") == false,
            "an older manifest does not offer an update");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.3", "3.0.0-alpha.2") == true,
            "alpha.3 is offered to an alpha.2 client");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0.0") == false,
            "the old AssemblyVersion 3.0.0.0 bug: as a stable 3.0.0.0, alpha.2 would never look newer");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.4", LinuxUpdate.CurrentVersion()) == true,
            "a newer alpha than the running technical version is offered");
        Check(SignedUpdateService.IsNewer("3.0.0-alpha.3", LinuxUpdate.CurrentVersion()) == false,
            "the current technical version is not re-offered");
        Check(SignedUpdateService.IsNewer("not-a-version", LinuxUpdate.CurrentVersion()) is null,
            "an unparseable manifest version fails closed");

        // --- public label: 仙灵  alpha 3; technical version stays SemVer for ordering ---
        Check(ProductVersion.Display == "仙灵  alpha 3" && ProductVersion.Display.Split(' ').Length == 4 &&
              ProductVersion.Display.Contains("仙灵  alpha ", StringComparison.Ordinal),
            "the public label is 仙灵  alpha 3 with the two spaces required by the product owner");
        Check(ProductVersion.DisplayFor("3.0.0-alpha.3") == ProductVersion.Display,
            "the technical version maps to the public label");
        Check(ProductVersion.DisplayFor("3.0.0-alpha.2") == "仙灵  alpha 2" &&
              ProductVersion.DisplayFor("3.0.0-alpha.10") == "仙灵  alpha 10",
            "older and future alphas map to the same public form, not the retired V3.0.0");
        Check(ProductVersion.DisplayFor(null) == "" && ProductVersion.DisplayFor("3.0.0") == "3.0.0",
            "empty and stable versions do not get a made-up alpha label");
        Check(SignedUpdateService.IsNewer(ProductVersion.Display, "3.0.0-alpha.2") is null,
            "the display label cannot order updates, which is why it is never passed to the service");
        Check(ProductVersion.Technical != ProductVersion.Display,
            "the public label and the update-comparison version are separate values");

        // --- repo facts: bundled config, csproj, source wiring ---
        var repo = RepoRoot();
        var linuxConfigPath = Path.Combine(repo, "Linux", "updates.json");
        var pcConfigPath = Path.Combine(repo, "PC", "Installer", "updates.json");
        Check(File.Exists(linuxConfigPath), "Linux/updates.json exists");
        var linuxConfigBytes = File.ReadAllBytes(linuxConfigPath);
        var pcConfigBytes = File.ReadAllBytes(pcConfigPath);
        Check(linuxConfigBytes.SequenceEqual(pcConfigBytes),
            "Linux/updates.json is identical to PC/Installer/updates.json");
        using (var document = JsonDocument.Parse(linuxConfigBytes))
        {
            var manifestUrl = document.RootElement.GetProperty("manifest_url").GetString();
            var publicKey = document.RootElement.GetProperty("public_key").GetString();
            Check(manifestUrl == LinuxUpdate.DefaultManifestUrl,
                "the bundled manifest URL is the real signed manifest");
            Check(manifestUrl == "https://projectark-fairy.de5.net/update-manifest.json",
                "and not the old /updates/linux.json path");
            Check(publicKey == PinnedUpdateKey.Base64,
                "the bundled key equals the key compiled into the client");
        }

        // The manifest copy deployed with the site is signed by the pinned key and carries the
        // ubuntu release the Linux service would pick. Verified offline against its issuedAt time
        // so the check does not become a time bomb when the manifest is rotated; the live HTTPS
        // endpoint itself is not contacted by this test.
        var deployedManifest = File.ReadAllBytes(Path.Combine(repo, "site", "update-manifest.json"));
        using (var raw = JsonDocument.Parse(deployedManifest))
        {
            var issuedAt = DateTimeOffset.Parse(
                raw.RootElement.GetProperty("manifest").GetProperty("issuedAt").GetString()!,
                System.Globalization.CultureInfo.InvariantCulture);
            var verified = SignedUpdateManifest.Verify(deployedManifest, PinnedUpdateKey.Base64, issuedAt);
            var ubuntu = verified.UbuntuRelease;
            Check(ubuntu is not null && ubuntu.Platform == "ubuntu" && verified.UbuntuVersion == ubuntu.Version,
                "the site manifest carries a signed ubuntu release for the Linux client");
            Check(ubuntu is not null && ubuntu.Sha256.Length == 64 &&
                  ubuntu.Url.AbsoluteUri.StartsWith("https://", StringComparison.Ordinal),
                "the ubuntu release has a public HTTPS URL and a SHA-256");
            Check(ubuntu is not null &&
                  ubuntu.Url.AbsoluteUri.EndsWith("/FairyAI-Linux-" + ubuntu.Version + "-linux-x64.tar.gz", StringComparison.Ordinal),
                "the release asset name matches the staged archive name FairyAI-Linux-<version>-linux-x64.tar.gz");
            Check(ubuntu is not null && SignedUpdateService.IsNewer(ubuntu.Version, LinuxUpdate.CurrentVersion()) is not null,
                "the published ubuntu version can be ordered against the running informational version");
        }

        var csproj = File.ReadAllText(Path.Combine(repo, "Linux", "Linux.csproj"));
        Check(csproj.Contains("<Version>3.0.0-alpha.3</Version>", StringComparison.Ordinal),
            "Linux.csproj carries the technical prerelease version 3.0.0-alpha.3");
        Check(csproj.Contains("<InformationalVersion>仙灵  alpha 3</InformationalVersion>", StringComparison.Ordinal) &&
              csproj.Contains("<IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>", StringComparison.Ordinal),
            "Linux.csproj shows the public label 仙灵  alpha 3, without a +commit suffix");
        Check(csproj.Contains("ProductVersion.cs", StringComparison.Ordinal),
            "the Linux project links the shared public-label mapper");
        var linuxUpdateSource = File.ReadAllText(Path.Combine(repo, "Linux", "LinuxUpdate.cs"));
        Check(linuxUpdateSource.Contains("CurrentVersion() => ProductVersion.Technical", StringComparison.Ordinal) &&
              !linuxUpdateSource.Contains("AssemblyInformationalVersion", StringComparison.Ordinal) &&
              !linuxUpdateSource.Contains("GetName().Version", StringComparison.Ordinal),
            "Linux update comparison reads the technical constant, never the display informational version or AssemblyVersion");
        Check(csproj.Contains("CopyToOutputDirectory=\"PreserveNewest\"", StringComparison.Ordinal) &&
              csproj.Contains("CopyToPublishDirectory=\"PreserveNewest\"", StringComparison.Ordinal),
            "updates.json is copied to the build output and publish directory (so the next tar carries it)");
        Check(csproj.Contains("UpdateDownloader.cs", StringComparison.Ordinal) &&
              csproj.Contains("UpdatePreferences.cs", StringComparison.Ordinal),
            "the Linux project links the downloader and preferences the shared service needs");

        var windowSource = File.ReadAllText(Path.Combine(repo, "Linux", "MainWindow.cs"));
        Check(windowSource.Contains("LinuxUpdate.CurrentVersion()", StringComparison.Ordinal),
            "the window passes the informational version to the update service");
        Check(windowSource.Contains("ProductVersion.DisplayFor(LinuxUpdate.CurrentVersion())", StringComparison.Ordinal),
            "the window shows the public label, not the raw technical version");
        Check(!windowSource.Contains("GetName().Version", StringComparison.Ordinal),
            "the window no longer compares against AssemblyVersion 3.0.0.0");
        Check(!windowSource.Contains("TryStartInstall(", StringComparison.Ordinal) &&
              !windowSource.Contains("UpdateInstaller.", StringComparison.Ordinal),
            "the Linux window never calls the installer path");
        Check(!windowSource.Contains("Update.ManifestUrl", StringComparison.Ordinal) &&
              !windowSource.Contains(".Update.ManifestUrl", StringComparison.Ordinal),
            "the check never reads the legacy Update.ManifestUrl config field");

        // --- config: corrected default + old config compatibility ---
        var defaults = new LinuxConfig();
        Check(defaults.Update.ManifestUrl == LinuxUpdate.DefaultManifestUrl,
            "the config's ManifestUrl default points at the real manifest, not /updates/linux.json");
        Check(!defaults.Update.ManifestUrl.Contains("/updates/linux.json", StringComparison.Ordinal),
            "the old misleading ManifestUrl default is corrected");
        Check(defaults.Update.CheckAutomatically, "automatic update checks/downloads are on by default");

        var legacyPath = Path.Combine(root, "legacy-update-config.json");
        File.WriteAllText(legacyPath,
            "{\"Update\":{\"ManifestUrl\":\"https://projectark-fairy.de5.net/updates/linux.json\",\"CheckAutomatically\":false}}");
        var legacy = LinuxConfig.Load(legacyPath);
        Check(!legacy.Update.CheckAutomatically, "an old config's auto-update choice still loads");
        Check(legacy.Update.ManifestUrl == "https://projectark-fairy.de5.net/updates/linux.json",
            "the legacy ManifestUrl field round-trips for compatibility");

        // --- XDG locations handed to the shared service ---
        Check(LinuxPaths.ConfigDirectory == Path.Combine(LinuxPaths.ConfigHome, "fairyai"),
            "the service's state directory is ~/.config/fairyai");
        Check(LinuxPaths.UpdatesDirectory == Path.Combine(LinuxPaths.DataHome, "fairyai", "updates"),
            "staged archives go under ~/.local/share/fairyai/updates");

        // --- constructing the shared service with Linux paths and preferences ---
        var configDirectory = LinuxPaths.ConfigDirectory;
        var updatesDirectory = LinuxPaths.UpdatesDirectory;
        using (var service = new SignedUpdateService(
                   LinuxUpdate.CurrentVersion(),
                   directory: configDirectory,
                   updateDirectory: updatesDirectory))
        {
            Check(service.CurrentVersion == "3.0.0-alpha.3", "the service compares the technical SemVer version");
            Check(service.AutoUpdate, "automatic downloading is on by default in the shared preferences");
            Check(service.Status == "disabled" && service.AvailableVersion is null && service.DownloadState == "idle" &&
                  service.ReadyPath is null && service.DownloadError is null,
                "a fresh service with no bundled/override config performs no check and stays idle");
            var captured = LinuxUpdate.Capture(service, checking: true);
            Check(captured.CurrentVersion == "3.0.0-alpha.3" && captured.Status == "disabled" && captured.Checking,
                "Capture reflects the shared service state");
            Check(!service.TryStartInstall(relaunch: false, quiet: true, out var installMessage),
                "nothing is installed when no verified archive is ready");
            Check(installMessage.Contains("没有已下载", StringComparison.Ordinal),
                "the refusal names the missing verified download: " + installMessage);
            service.AutoUpdate = false;
            Check(!service.AutoUpdate && File.Exists(Path.Combine(configDirectory, UpdatePreferenceStore.FileName)),
                "the auto-update choice persists under the Linux config directory");
        }
        using (var reloaded = new SignedUpdateService(
                   LinuxUpdate.CurrentVersion(),
                   directory: configDirectory,
                   updateDirectory: updatesDirectory))
        {
            Check(!reloaded.AutoUpdate, "a new service reads the persisted Linux auto-update choice");
            reloaded.AutoUpdate = true;
        }

        // --- status text: every state the window can show ---
        const string currentVersion = "3.0.0-alpha.3";
        const string nextVersion = "3.0.0-alpha.4";
        const string archivePath = "/home/me/.local/share/fairyai/updates/FairyAI-Linux-3.0.0-alpha.4-linux-x64.tar.gz";
        var idle = new LinuxUpdateState(currentVersion, "disabled", null, "idle", null, null, 0, null, true);
        Check(LinuxUpdate.Describe(idle) == "尚未检查更新。", "an idle state says no check has run");
        Check(LinuxUpdate.Describe(idle with { Checking = true }) == "正在检查更新…", "checking is visible in the status line");
        Check(LinuxUpdate.Describe(idle with { Status = "current" }) == "已是最新版本（仙灵  alpha 3）。",
            "up-to-date names the public label, with the exact two-space form");
        var availableAuto = idle with { Status = "available", AvailableVersion = nextVersion, AutoUpdate = true };
        Check(LinuxUpdate.Describe(availableAuto).Contains("发现新版本 仙灵  alpha 4", StringComparison.Ordinal) &&
              LinuxUpdate.Describe(availableAuto).Contains("正在准备下载", StringComparison.Ordinal),
            "with auto updates on, an available release announces the automatic download using the public label");
        var availableManual = availableAuto with { AutoUpdate = false };
        Check(LinuxUpdate.Describe(availableManual).Contains("自动更新已关闭", StringComparison.Ordinal) &&
              LinuxUpdate.Describe(availableManual).Contains("下载更新", StringComparison.Ordinal),
            "with auto updates off, the status points to the manual download button");
        var downloading = availableAuto with { DownloadState = "downloading", DownloadedBytes = 50, DownloadTotal = 100 };
        Check(LinuxUpdate.Describe(downloading) == "正在下载更新 仙灵  alpha 4… 50%",
            "download progress is shown while downloading, with the public label");
        var ready = availableAuto with { DownloadState = "ready", ReadyPath = archivePath, DownloadedBytes = 100, DownloadTotal = 100 };
        var readyText = LinuxUpdate.Describe(ready);
        Check(readyText.Contains(archivePath, StringComparison.Ordinal) &&
              readyText.Contains("SHA-256", StringComparison.Ordinal) &&
              readyText.Contains("Linux 预览版不自动安装", StringComparison.Ordinal) &&
              readyText.Contains("退出后解压替换", StringComparison.Ordinal),
            "a ready archive names its path and says Linux does not auto-install: " + readyText);
        var failed = availableAuto with { DownloadState = "failed", DownloadError = "下载更新时网络不可用。" };
        Check(LinuxUpdate.Describe(failed).Contains("下载失败", StringComparison.Ordinal) &&
              LinuxUpdate.Describe(failed).Contains("下载更新时网络不可用。", StringComparison.Ordinal) &&
              LinuxUpdate.Describe(failed).Contains("重试下载", StringComparison.Ordinal),
            "a failed download is explained with a retry path");
        Check(LinuxUpdate.Describe(idle with { Status = "error" }).Contains("检查更新失败", StringComparison.Ordinal),
            "a failed check is reported, not hidden");
        Check(LinuxUpdate.Describe(idle with { Checked = true, Status = "disabled" }).Contains("更新未启用", StringComparison.Ordinal),
            "a completed check that finds no usable updates.json says updates are not enabled");
        Check(LinuxUpdate.Describe(idle with { Status = "key-mismatch" }).Contains("公钥", StringComparison.Ordinal) &&
              LinuxUpdate.Describe(idle with { Status = "uncomparable" }).Contains("Linux 发布条目", StringComparison.Ordinal),
            "untrusted/unusable update configurations explain themselves");

        if (!OperatingSystem.IsLinux())
            Console.WriteLine("  注意：本机不是 Linux，共享服务的 Linux 分支（选择 ubuntu 条目、暂存 tar.gz、" +
                "TryStartInstall 拒绝安装）只能在 Linux 上运行期验证；这里覆盖版本选择、配置、目录与状态文案。");
    }

    /// <summary>Walks up from the test binary (or cwd) to the checkout that holds both update configs.</summary>
    private static string RepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PC", "Installer", "updates.json")) &&
                    File.Exists(Path.Combine(directory.FullName, "Linux", "updates.json")) &&
                    File.Exists(Path.Combine(directory.FullName, "Linux", "Linux.csproj")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        throw new Exception("找不到仓库根目录（需要 PC/Installer/updates.json、Linux/updates.json、Linux/Linux.csproj）");
    }

    // ------------------------------------------------------------------ 3

    private static void SecretAtRest(string root)
    {
        var sealedValue = SecretBox.Seal("sk-secret-value");
        Check(sealedValue.StartsWith("sb1:"), "the sealed value says what it is");
        Check(!sealedValue.Contains("sk-secret-value"), "and does not contain the plaintext");
        Check(SecretBox.Open(sealedValue) == "sk-secret-value", "and opens back");

        Check(SecretBox.Open("nonsense") == "", "a value that is not ours opens as empty, not as garbage");
        Check(SecretBox.Open("") == "", "an empty value stays empty");
        Check(SecretBox.Open(sealedValue[..^4]) == "", "a truncated value fails its tag instead of half-decrypting");

        // Two seals of the same text differ: the nonce is fresh every time.
        Check(SecretBox.Seal("same") != SecretBox.Seal("same"), "each seal uses a fresh nonce");

        Check(SecretBox.ProtectionNote.Contains("0600"), "the note names the real file permission");
        Check(SecretBox.ProtectionNote.Contains("挡不住"), "and names what it does not protect against");
    }

    // ------------------------------------------------------------------ 4

    private static void ChatSessionRules()
    {
        var session = new ChatSession();
        session.AddUser("一");
        session.AddAssistant("答一");

        var context = session.ContextFor("二");
        Check(context.Count == 2, "the previous exchange is sent as context");
        Check(!context.Any(turn => turn.Content == "二"), "the new question is not duplicated in the context");

        for (var i = 0; i < 40; i++)
        {
            session.AddUser("问题" + i);
            session.AddAssistant("答案" + i);
        }

        var bounded = session.ContextFor("下一个");
        Check(bounded.Count <= ChatSession.MaxTurnsSent, "only the last turns are sent, not the whole history");
        Check(session.Turns.Count > ChatSession.MaxTurnsSent, "while the full transcript is kept locally");

        Check(session.Transcript().Contains("你："), "the transcript is readable");
        session.Clear();
        Check(session.Turns.Count == 0, "clearing empties the session");
    }

    // ------------------------------------------------------------------ 5

    private static void DashboardSurface(string root)
    {
        // A port can be taken between reserving it and binding it, so the attempt is made a few
        // times on fresh ports. The check is about the dashboard, not the machine's port lottery.
        var status = new LinuxStatus(
            "3.0.0", "Ubuntu 24.04", "X11", "Paper", "deepseek-chat", true, 3, "up-to-date", null);

        LocalDashboard? dashboard = null;
        int port = 0;
        for (var attempt = 0; attempt < 4 && dashboard is null; attempt++)
        {
            var reservation = ReservePort();
            reservation.Holder.Stop();
            var candidate = new LocalDashboard(() => status.ToJson(), reservation.Port);
            if (candidate.Start())
            {
                dashboard = candidate;
                port = reservation.Port;
            }
            else
            {
                candidate.Dispose();
            }
        }

        Check(dashboard is not null, "the dashboard binds a loopback port");
        var surface = dashboard!;

        try
        {
            Check(surface.Url.Contains("127.0.0.1"), "the URL is loopback");
            Check(surface.Url.Contains(surface.Token), "the URL carries the token");

            using var http = new HttpClient();

            var health = http.GetStringAsync($"http://127.0.0.1:{port}/health").GetAwaiter().GetResult();
            Check(health.Contains("\"ok\":true"), "health answers without the token");

            var noToken = http.GetAsync($"http://127.0.0.1:{port}/api/status").GetAwaiter().GetResult();
            Check(noToken.StatusCode == HttpStatusCode.Forbidden, "status without the token is refused");

            var wrongToken = http.GetAsync($"http://127.0.0.1:{port}/api/status?t=nope").GetAwaiter().GetResult();
            Check(wrongToken.StatusCode == HttpStatusCode.Forbidden, "status with a wrong token is refused");

            var statusText = http.GetStringAsync($"http://127.0.0.1:{port}/api/status?t={surface.Token}")
                .GetAwaiter().GetResult();
            Check(statusText.Contains("\\u53D1\\u884C\\u7248", StringComparison.OrdinalIgnoreCase),
                "status carries the platform facts: " + statusText);
            Check(!statusText.Contains("\"messages\""), "status never carries conversation content");

            var page = http.GetStringAsync($"http://127.0.0.1:{port}/?t={surface.Token}")
                .GetAwaiter().GetResult();
            Check(page.Contains("仙灵 Linux"), "the page renders");
            Check(!page.Contains("sk-"), "the page never embeds a key");

            // A second dashboard on the same port reports the conflict instead of moving silently.
            var dupe = new LocalDashboard(() => "{}", port);
            Check(!dupe.Start(), "a taken port is a reported failure");
            Check(dupe.LastError is not null && dupe.LastError.Contains("换一个端口"),
                "and the message tells the user what to do");
            dupe.Dispose();
        }
        finally
        {
            dashboard.Dispose();
        }
    }

    // ------------------------------------------------------------------ 6

    private static void ThemeIsShared()
    {
        // The Linux client reads the same catalogue as the other two: one palette, not a third.
        var paper = ThemeCatalog.For(FairyTheme.Paper);
        var ink = ThemeCatalog.For(FairyTheme.Ink);

        Check(paper.IsLight && !ink.IsLight, "paper is light and ink is dark");
        Check(paper.Bg.Equals("#F7F4EE", StringComparison.OrdinalIgnoreCase), "paper background is the shared paper token");
        Check(ink.Bg.Equals("#191714", StringComparison.OrdinalIgnoreCase), "ink background is the shared ink token");
        Check(ThemeCatalog.Parse("Ink") == FairyTheme.Ink, "the theme name round-trips");
        Check(ThemeCatalog.Parse("MonoDark") == FairyTheme.Ink, "a legacy theme name maps instead of failing");
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// A port nothing is listening on. The listener that found it is kept alive until the caller has
    /// bound its own: closing it first hands the same port straight to the next process.
    /// </summary>
    private static (TcpListener Holder, int Port) ReservePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (listener, ((IPEndPoint)listener.LocalEndpoint).Port);
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new Exception(name);
    }
}
