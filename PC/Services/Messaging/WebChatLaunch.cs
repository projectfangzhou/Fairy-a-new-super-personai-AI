using MyAiAssistant.Services.Dashboard;

namespace MyAiAssistant.Services.Messaging;

/// <summary>
/// The launch rule for the built-in web chat server, kept out of the WPF <c>App</c> class so it can
/// be exercised without starting the desktop app.
///
/// The rule itself is the security decision: the server answers with the user's model and key and
/// listens on a loopback port any local process can reach, so it must only come up when config.json
/// contains an enabled WebChat account. That file is the only supported way to enable it; there is
/// no UI or HTTP API entry for WebChat accounts.
/// </summary>
public static class WebChatLaunch
{
    public static bool ShouldStart(IEnumerable<MessagingAccountView> accounts) =>
        accounts.Any(account => account.Platform == PlatformKind.WebChat &&
                                account.Enabled &&
                                account.Implemented);

    /// <summary>
    /// Starts the server when the rule says so. Returns what to log; never throws — a surface that
    /// cannot start must not take the app down with it.
    ///
    /// <paramref name="preferredPort"/> is the port the user last used. A saved port that no longer
    /// works (someone else took it) must not leave the surface off, so it falls back to the default
    /// once and says so — otherwise remembering the port would be a downgrade, not an improvement.
    /// </summary>
    public static (bool Started, string Message) StartIfEnabled(
        MessagingAccountStore store, IWebChatControl control, int preferredPort = WebChatEndpoint.DefaultPort)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(control);

        if (!ShouldStart(store.List()))
            return (false, "没有启用的 WebChat 账号，服务不启动，端口保持关闭。");

        var port = preferredPort is >= 1 and <= 65535 ? preferredPort : WebChatEndpoint.DefaultPort;

        var first = control.Start(port);
        if (first.Ok) return first;
        if (port == WebChatEndpoint.DefaultPort) return first;

        var fallback = control.Start(WebChatEndpoint.DefaultPort);
        return fallback.Ok
            ? (true, $"{first.Message} 已改用默认端口 {WebChatEndpoint.DefaultPort}。")
            : (false, $"{first.Message} 默认端口也不可用：{fallback.Message}");
    }
}
