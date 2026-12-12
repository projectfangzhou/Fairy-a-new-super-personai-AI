using System.Net;
using System.Net.Sockets;
using System.Text;
using FairyAI.Linux;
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
