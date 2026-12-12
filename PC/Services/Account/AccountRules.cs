using System.IO;
using System.Net.Http;

namespace MyAiAssistant.Services.Account;

/// <summary>How far a session has got. Only <see cref="Verified"/> unlocks sync.</summary>
public enum AccountState
{
    /// <summary>Nobody is signed in on this device.</summary>
    SignedOut = 0,

    /// <summary>A sign-in happened, but the address has not been confirmed yet.</summary>
    Unverified,

    /// <summary>Signed in and confirmed. Sync and storage connection become available.</summary>
    Verified,

    /// <summary>The refresh token or the password is no longer accepted. Sign in again.</summary>
    Expired,

    /// <summary>Signing out, or the session was revoked where it was issued.</summary>
    Revoked
}

/// <summary>What the user is allowed to do with the account right now.</summary>
public sealed record AccountCapabilities(bool CanSync, bool CanConnectStorage, bool CanSignOut)
{
    public static AccountCapabilities For(AccountState state) => state switch
    {
        AccountState.Verified => new(true, true, true),
        // Unverified can sign out; it cannot sync. There is nothing to revoke when signed out, and
        // an expired or revoked session needs a fresh sign-in rather than a second sign-out.
        AccountState.Unverified => new(false, false, true),
        _ => new(false, false, false),
    };
}

/// <summary>
/// The rule behind the whole account system: an address the server has not confirmed cannot hold
/// data. This is not a UI hint that a screen is greyed out — the sync engine asks this type before
/// it enqueues anything, so an unverified session cannot write to the user's storage even if a
/// future screen forgets to check.
/// </summary>
public static class AccountRules
{
    public static AccountCapabilities Capabilities(AccountState state) => AccountCapabilities.For(state);

    /// <summary>
    /// Whether sync may run. <paramref name="syncEnabledByUser"/> is the user's own switch:
    /// sync is off until they turn it on, and the account being verified does not turn it on.
    /// </summary>
    public static bool MaySync(AccountState state, bool signedIn, bool syncEnabledByUser) =>
        signedIn && syncEnabledByUser && state == AccountState.Verified;

    /// <summary>
    /// The sentence shown when a user tries something an unverified account cannot do. Nil when the
    /// action is allowed, so callers can branch on a string instead of re-deriving the rule.
    /// </summary>
    public static string? ExplainRefusal(AccountState state, bool signedIn, SyncAction action)
    {
        if (!signedIn) return "还没有登录账号。登录并完成邮箱验证后才能同步。";
        return state switch
        {
            AccountState.Unverified => "邮箱还没验证完。验证完成前不能同步，也不会连接你的存储。",
            AccountState.Expired => "登录已过期。重新登录后同步会继续，本地内容不会丢。",
            AccountState.Revoked => "这次登录已在别处撤销。重新登录后才能同步。",
            AccountState.Verified => null,
            _ => null,
        };
    }
}

/// <summary>The operations AccountRules answers for, so the refusal text can be specific.</summary>
public enum SyncAction
{
    ConnectStorage = 0,
    Upload,
    Download,
    Export,
    DeleteVault
}
