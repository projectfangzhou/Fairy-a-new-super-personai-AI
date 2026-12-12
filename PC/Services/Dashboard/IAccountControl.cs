using MyAiAssistant.Services.Account;
using MyAiAssistant.Services.Wallpaper;

namespace MyAiAssistant.Services.Dashboard;

/// <summary>
/// The control centre's view of the three things that touch a user's own data: the account, the
/// sync state, and the wallpaper.
///
/// It is an interface, like the other dashboard controls, so the API stays free of WPF and of any
/// service that has to be alive: a build with no account configured simply gets a null control and
/// the endpoint answers "未启用" instead of pretending.
/// </summary>
public interface IAccountControl
{
    /// <summary>Current state plus what it means for the user, ready for the settings panel.</summary>
    AccountViewState ReadAccount();

    Task<AccountActionResult> SignInAsync(string email, string password, CancellationToken cancellationToken = default);

    Task<AccountActionResult> SignUpAsync(string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Signs out. <paramref name="everywhere"/> also asks the server to revoke other sessions.</summary>
    Task<AccountActionResult> SignOutAsync(bool everywhere, CancellationToken cancellationToken = default);

    Task<AccountActionResult> RefreshAsync(CancellationToken cancellationToken = default);
}

public sealed record AccountViewState(
    bool Configured,
    bool SignedIn,
    AccountState State,
    string Email,
    string StatusLine,
    bool MaySync,
    string? SyncBlockedReason,
    string SyncStatus,
    int KnownItems,
    int Conflicts,
    string? SyncMessage,
    /// <summary>The sentences that must appear next to the sync switch, verbatim.</summary>
    IReadOnlyList<string> VaultLimits)
{
    public static AccountViewState NotConfigured() => new(
        Configured: false,
        SignedIn: false,
        State: AccountState.SignedOut,
        Email: "",
        StatusLine: "这台机器没有配置账号服务，账号与同步没有启用；本地功能不受影响。",
        MaySync: false,
        SyncBlockedReason: "账号服务未配置",
        SyncStatus: "未启用",
        KnownItems: 0,
        Conflicts: 0,
        SyncMessage: null,
        VaultLimits: Array.Empty<string>());
}

public sealed record AccountActionResult(bool Ok, string Message);

/// <summary>
/// The wallpaper side of the control centre. Reading never starts playback; the only action is the
/// user's own.
/// </summary>
public interface IWallpaperControlView
{
    WallpaperViewState ReadWallpaper();

    string SetEnabled(bool enabled);

    string SetQuality(WallpaperQuality quality);

    string Import(string path);

    string Clear();
}

public sealed record WallpaperViewState(
    bool Enabled,
    string? File,
    string Quality,
    string EffectiveQuality,
    bool Playing,
    string Status,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Tiers)
{
    public static WallpaperViewState Disabled(IReadOnlyList<string> tiers) =>
        new(false, null, WallpaperQuality.FullHd30.Describe(), WallpaperQuality.FullHd30.Describe(),
            false, "动态壁纸已关闭。", Array.Empty<string>(), tiers);
}