using System.Runtime.InteropServices;

namespace FairyAI.Linux;

/// <summary>
/// The Linux platform contract, written down so the rest of the app does not have to guess.
///
/// The Windows client is a WPF app with no WPF-free core, so this shell does not pretend to be the
/// same binary. What it must have is the same promises on the parts that touch the system: the data
/// it can use, the things it will not do without the user, and the fact that a missing desktop
/// feature is reported instead of silently missing.
/// </summary>
public static class LinuxPlatform
{
    /// <summary>Every distribution this build has been verified against. Others are community-only.</summary>
    public static IReadOnlyList<string> VerifiedDistributions { get; } = new[]
    {
        "Ubuntu 22.04 LTS",
        "Ubuntu 24.04 LTS",
        "Debian 12",
    };

    public static string Describe() =>
        "Linux 客户端只在 " + string.Join("、", VerifiedDistributions) + " 上验证过；" +
        "其他发行版属于社区兼容，遇到问题请附上发行版与版本。";

    /// <summary>
    /// Which display server we are on. Screen automation only opens on the verified X11 session:
    /// on Wayland the compositor owns input injection, and claiming otherwise would be a lie that
    /// only shows up as a dead button.
    /// </summary>
    public static string DisplayServer()
    {
        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        if (!string.IsNullOrWhiteSpace(wayland)) return "Wayland";
        if (string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase)) return "Wayland";
        if (string.Equals(session, "x11", StringComparison.OrdinalIgnoreCase)) return "X11";
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        return string.IsNullOrWhiteSpace(display) ? "无图形会话" : "X11";
    }

    /// <summary>The one-line reason screen automation is off, when it is.</summary>
    public static string? ScreenAutomationRefusal()
    {
        if (DisplayServer() != "X11") return "当前是 " + DisplayServer() + " 会话，屏幕操作只在验证过的 X11 下开放。";
        if (!CanReachX11()) return "连不上 X11 显示（DISPLAY 不可用），屏幕操作已禁用。";
        return null;
    }

    /// <summary>Whether a usable display is present at all: a headless run must say so, not crash.</summary>
    public static bool HasDisplay()
    {
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        return !string.IsNullOrWhiteSpace(display) || !string.IsNullOrWhiteSpace(wayland);
    }

    /// <summary>
    /// Reads <c>/etc/os-release</c>, the standard file every distribution has. Null when it is
    /// missing, so the UI can say "unknown distribution" instead of printing an empty string.
    /// </summary>
    public static string? Distribution(string? osReleasePath = null)
    {
        try
        {
            var path = osReleasePath ?? "/etc/os-release";
            if (!File.Exists(path)) return null;
            foreach (var line in File.ReadLines(path))
            {
                if (!line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) continue;
                return line["PRETTY_NAME=".Length..].Trim('"');
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return null;
    }

    public static bool IsVerified(string? distribution)
    {
        if (string.IsNullOrWhiteSpace(distribution)) return false;
        return VerifiedDistributions.Any(name =>
            distribution.Contains(name.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
    }

    private static bool CanReachX11()
    {
        try
        {
            return XOpenDisplay(null) != IntPtr.Zero;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // No libX11 at all: there is no X11 session to control.
            return false;
        }
    }

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(string? display);
}

/// <summary>
/// Where the Linux client keeps its state. It follows the XDG base directory spec rather than
/// inventing a hidden folder, so a user's backup and dotfile tools already know about it.
///
/// The roots are overridable so a test (or a portable run) can point the client at a scratch
/// directory; on a normal launch they are the standard XDG locations.
/// </summary>
public sealed class LinuxPaths
{
    public static string? ConfigHomeOverride { get; set; }

    public static string? DataHomeOverride { get; set; }

    public static string ConfigHome =>
        ConfigHomeOverride
        ?? Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    public static string DataHome =>
        DataHomeOverride
        ?? Environment.GetEnvironmentVariable("XDG_DATA_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    /// <summary>The app's own config directory (<c>~/.config/fairyai</c>); also where the shared
    /// update service keeps its rollback state and auto-update preference.</summary>
    public static string ConfigDirectory => Path.Combine(ConfigHome, "fairyai");

    public static string ConfigFile => Path.Combine(ConfigDirectory, "config.json");

    /// <summary>The app's own data directory (<c>~/.local/share/fairyai</c>).</summary>
    public static string DataDirectory => Path.Combine(DataHome, "fairyai");

    public static string LogFile => Path.Combine(DataDirectory, "fairy.log");

    /// <summary>Where downloaded, SHA-256-verified update archives are staged
    /// (<c>~/.local/share/fairyai/updates</c>). Linux never installs from here automatically.</summary>
    public static string UpdatesDirectory => Path.Combine(DataDirectory, "updates");

    public static void Ensure()
    {
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(DataDirectory);
    }
}