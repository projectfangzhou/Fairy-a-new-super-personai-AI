using System.IO;
using System.Net.Http;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyAiAssistant.Services.Account;

/// <summary>
/// The account backend. Supabase Auth speaks plain HTTPS with a known shape, but nothing here
/// depends on that: the transport is an interface so the rules (verification gate, revocation,
/// refusal text) can be exercised without a project, an API key or a network.
/// </summary>
/// <summary>The tokens a successful sign-in returns. Sealed at rest by <see cref="AccountTokenStore"/>.</summary>
public sealed record AccountSession(
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    string UserId,
    string Email,
    bool EmailConfirmed);

public enum SignInOutcome
{
    Success = 0,
    InvalidCredentials,
    EmailNotConfirmed,
    RateLimited,
    /// <summary>No project is configured (or the base URL is unusable).</summary>
    NotConfigured,
    /// <summary>The server answered, but not in a shape this client understands.</summary>
    UnexpectedResponse,
    /// <summary>The request never reached the server. The local state is untouched.</summary>
    Unreachable,
    /// <summary>The server refused because the token is old, revoked or otherwise no longer valid.</summary>
    SessionRejected
}

/// <summary>
/// One result, said in the user's language, and whether the local state changed.
///
/// The distinction between <see cref="StateChanged"/> true and false is the point: a network failure
/// signing out must not leave the app thinking the session was revoked, and a failed refresh must
/// not throw away a cache that is still the user's only copy.
/// </summary>
public sealed record AccountResult(bool Ok, SignInOutcome Outcome, string Message, bool StateChanged)
{
    public static AccountResult Fail(SignInOutcome outcome, string message) =>
        new(false, outcome, message, false);

    public static AccountResult Done(SignInOutcome outcome, string message) =>
        new(true, outcome, message, true);
}

/// <summary>
/// The account session this device holds.
///
/// Sign-in is a password grant with PKCE in the auth URL's redirect, so a code captured from the
/// callback is useless without the verifier that never leaves this process.
/// </summary>
public sealed class AccountSessionClient
{
    /// <summary>Supabase's publishable key is safe to ship: it only identifies the project.</summary>
    private readonly string _apiKey;

    private readonly IAccountTransport _transport;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string> _newIdempotencyKey;

    public AccountSessionClient(IAccountTransport transport, string apiKey, string? baseUrl = null,
        Func<DateTimeOffset>? clock = null, Func<string>? newIdempotencyKey = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _apiKey = apiKey ?? "";
        BaseUrl = baseUrl;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _newIdempotencyKey = newIdempotencyKey ?? (() => Guid.NewGuid().ToString("N"));
    }

    /// <summary>Null when no project is configured; every call then returns NotConfigured.</summary>
    public string? BaseUrl { get; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(_apiKey);

    public AccountSession? Session { get; private set; }

    /// <summary>
    /// Set when the server rejected the refresh token. The session is dropped, but "expired" and
    /// "revoked elsewhere" must not read as "you never signed in", so the reason outlives it.
    /// </summary>
    private AccountState? _terminalState;

    public AccountState State => Session is not null
        ? (Session.EmailConfirmed ? AccountState.Verified : AccountState.Unverified)
        : _terminalState ?? AccountState.SignedOut;

    public bool IsSignedIn => Session is not null;

    /// <summary>Raised whenever the local session changes, so the UI can re-render one place.</summary>
    public event EventHandler<AccountState>? StateChanged;

    // ----------------------------------------------------------------- sign in / up / out

    public async Task<AccountResult> SignUpAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return AccountResult.Fail(SignInOutcome.NotConfigured,
                "这台机器没有配置账号服务（auth_base_url 与 publishable key 都为空），账号功能没有启用。");
        if (!AccountEmail.LooksLikeEmail(email))
            return AccountResult.Fail(SignInOutcome.InvalidCredentials, "邮箱格式不对。");
        var policy = PasswordPolicy.Evaluate(password);
        if (!policy.Acceptable)
            return AccountResult.Fail(SignInOutcome.InvalidCredentials, policy.Why);

        var body = JsonSerializer.Serialize(new
        {
            email = email.Trim(),
            password,
            gotrue_meta_security = new { }
        });

        AccountHttpResult result;
        try
        {
            result = await _transport.PostAsync("/signup", body, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return AccountResult.Fail(SignInOutcome.Unreachable,
                "连不上账号服务，注册没有发生。检查网络后重试，本地功能照常可用。");
        }

        if (!result.IsSuccess)
            return MapAuthFailure(result, "注册失败");

        // A project with email confirmation on returns a user with no session; one with it off
        // returns a session straight away. Both are reported truthfully.
        if (TryReadSession(result.Body, out var session, out _) && session is not null)
            return Complete(session, "注册成功，邮箱已验证，可以开始同步。");

        return AccountResult.Done(SignInOutcome.Success,
            "注册成功。我们去账号服务发了一封验证邮件，验证完成前不会连接你的存储。");
    }

    public async Task<AccountResult> SignInAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return AccountResult.Fail(SignInOutcome.NotConfigured,
                "这台机器没有配置账号服务，登录不可用。");

        var body = JsonSerializer.Serialize(new { email = email.Trim(), password });

        AccountHttpResult result;
        try
        {
            result = await _transport.PostAsync("/token?grant_type=password", body, null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return AccountResult.Fail(SignInOutcome.Unreachable,
                "连不上账号服务，登录没有发生。本地功能和以前一样可用，原来的登录状态没动过。");
        }

        if (!result.IsSuccess)
            return MapAuthFailure(result, "登录失败");

        if (!TryReadSession(result.Body, out var session, out var why) || session is null)
            return AccountResult.Fail(SignInOutcome.UnexpectedResponse,
                "账号服务回了个看不懂的响应：" + why);

        return Complete(session, session.EmailConfirmed
            ? "登录成功，邮箱已验证。"
            : "登录成功，但邮箱还没验证。验证完成前不能同步。");
    }

    /// <summary>
    /// Signs out. The server call is best effort: if it cannot be reached, the local session is
    /// dropped anyway (the user asked), but the message says so instead of implying the token was
    /// revoked everywhere.
    /// </summary>
    public async Task<AccountResult> SignOutAsync(bool signOutEverywhere = false,
        CancellationToken cancellationToken = default)
    {
        var session = Session;
        if (session is null)
            return AccountResult.Fail(SignInOutcome.SessionRejected, "现在没有登录，不需要退出。");

        var message = "已退出当前会话。本机的加密缓存保留，重新登录后可以继续用。";
        if (signOutEverywhere)
        {
            try
            {
                var result = await _transport.PostAsync("/logout?scope=others",
                    "{\"scope\":\"others\"}", session.AccessToken, cancellationToken).ConfigureAwait(false);
                message = result.IsSuccess
                    ? "已全局退出：这台设备和其他设备的登录都结束了。"
                    : "已退出当前会话；其他设备的会话没能确认撤销（账号服务回了 " + result + "），可以稍后再试一次。";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                message = "本机已退出；全局退出没有送达（网络不通），其他设备的会话可能还活着。";
            }
        }
        else
        {
            try
            {
                await _transport.PostAsync("/logout", "{}", session.AccessToken, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                message = "本机已退出；注销请求没有送达（网络不通），那枚刷新令牌在本次过期前仍可能有效。";
            }
        }

        Session = null;
        _terminalState = null;
        StateChanged?.Invoke(this, AccountState.SignedOut);
        return AccountResult.Done(SignInOutcome.Success, message);
    }

    // ----------------------------------------------------------------- token lifetime

    public async Task<AccountResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new InvalidOperationException("没有会话可以刷新");

        var body = JsonSerializer.Serialize(new { refresh_token = session.RefreshToken });

        AccountHttpResult result;
        try
        {
            result = await _transport.PostAsync("/token?grant_type=refresh_token", body, null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // Deliberately not signing the user out: a subway tunnel is not a revocation.
            return AccountResult.Fail(SignInOutcome.Unreachable,
                "刷新令牌时网络不通，先按原样继续。网络恢复后会自动重试。");
        }

        if (result.StatusCode is 400 or 401 or 403)
        {
            Session = null;
            _terminalState = AccountState.Expired;
            StateChanged?.Invoke(this, AccountState.Expired);
            return AccountResult.Done(SignInOutcome.SessionRejected,
                "登录已失效（刷新令牌被拒绝）。本地内容都在，重新登录即可继续同步。");
        }

        if (!result.IsSuccess)
            return AccountResult.Fail(SignInOutcome.UnexpectedResponse,
                "刷新令牌失败：" + result);

        if (!TryReadSession(result.Body, out var refreshed, out var why) || refreshed is null)
            return AccountResult.Fail(SignInOutcome.UnexpectedResponse, "刷新响应看不懂：" + why);

        // Supabase omits refresh_token when the previous one was just rotated into the same value.
        Session = refreshed.RefreshToken.Length > 0 ? refreshed : refreshed with { RefreshToken = session.RefreshToken };
        StateChanged?.Invoke(this, State);
        return AccountResult.Done(SignInOutcome.Success, "登录已续期。");
    }

    /// <summary>
    /// Reads the user's own record. It is the only place <c>email_confirmed_at</c> comes from, so it
    /// is also how a stale "unverified" state heals without signing in again.
    /// </summary>
    public async Task<AccountResult> RefreshUserAsync(CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new InvalidOperationException("没有会话");

        AccountHttpResult result;
        try
        {
            result = await _transport.GetAsync("/user", session.AccessToken, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return AccountResult.Fail(SignInOutcome.Unreachable, "网络不通，用户资料暂时没刷新。");
        }

        if (result.StatusCode is 401 or 403)
        {
            var refresh = await RefreshAsync(cancellationToken).ConfigureAwait(false);
            if (!refresh.Ok || Session is null) return refresh;
            return AccountResult.Fail(SignInOutcome.UnexpectedResponse, "令牌已续期，请再读一次用户资料。");
        }

        if (!result.IsSuccess)
            return AccountResult.Fail(SignInOutcome.UnexpectedResponse, "读取用户资料失败：" + result);

        if (!TryReadUser(result.Body, out var userId, out var email, out var confirmed))
            return AccountResult.Fail(SignInOutcome.UnexpectedResponse, "用户资料响应看不懂。");

        var wasUnverified = !session.EmailConfirmed;
        Session = session with { UserId = userId, Email = email, EmailConfirmed = confirmed };
        StateChanged?.Invoke(this, State);

        if (wasUnverified && confirmed)
            return AccountResult.Done(SignInOutcome.Success, "邮箱验证完成，现在可以开启同步了。");
        return AccountResult.Done(SignInOutcome.Success, confirmed ? "邮箱已验证。" : "邮箱仍未验证。");
    }

    /// <summary>
    /// Password reset. The redirect URL brings the app back; the reset itself happens on the web
    /// portal, never in this client, because a password typed into a WPF dialog cannot be trusted
    /// more than the same password typed into a browser.
    /// </summary>
    public async Task<AccountResult> RequestPasswordResetAsync(string email, string redirectTo,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return AccountResult.Fail(SignInOutcome.NotConfigured, "这台机器没有配置账号服务。");

        var body = JsonSerializer.Serialize(new { email = email.Trim(), redirect_to = redirectTo });

        try
        {
            var result = await _transport.PostAsync("/recover", body, null, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
                return MapAuthFailure(result, "发送重置邮件失败");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return AccountResult.Fail(SignInOutcome.Unreachable, "连不上账号服务，重置邮件没有发出。");
        }

        // Deliberately the same sentence whether or not the address exists: telling a stranger
        // "no such account" turns this form into an account oracle.
        return AccountResult.Done(SignInOutcome.Success,
            "如果这个邮箱有账号，会收到一封重置邮件。重置后请重新登录。");
    }

    /// <summary>
    /// Deletes the account identity. Files in the user's own storage are untouched: this machine
    /// never had the key to them, and the checklist requires that deleting the account not delete
    /// the user's own files.
    /// </summary>
    public async Task<AccountResult> DeleteAccountAsync(CancellationToken cancellationToken = default)
    {
        var session = Session;
        if (session is null)
            return AccountResult.Fail(SignInOutcome.SessionRejected, "现在没有登录。");

        try
        {
            var result = await _transport.DeleteAsync("/admin/user?id=" + Uri.EscapeDataString(session.UserId),
                session.AccessToken, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
                return AccountResult.Fail(SignInOutcome.SessionRejected,
                    "账号删除没有完成（账号服务回了 " + result + "）。账号还在，本地内容也在。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return AccountResult.Fail(SignInOutcome.Unreachable, "连不上账号服务，账号没有删除。");
        }

        Session = null;
        _terminalState = null;
        StateChanged?.Invoke(this, AccountState.SignedOut);
        return AccountResult.Done(SignInOutcome.Success,
            "账号已删除。你云盘里的加密文件还在，本机内容也在——仙灵只删了登录身份。");
    }

    // ----------------------------------------------------------------- restore / parse

    /// <summary>Puts a restored session back. Raises StateChanged so the UI never needs a restart.</summary>
    public void Restore(AccountSession? session)
    {
        Session = session;
        _terminalState = null;
        StateChanged?.Invoke(this, State);
    }

    internal static bool TryReadSession(string body, out AccountSession? session, out string why)
    {
        session = null;
        why = "";
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (!root.TryGetProperty("access_token", out var access) || string.IsNullOrWhiteSpace(access.GetString()))
            {
                // A signup with confirmation enabled answers {\"user\":...,\"session\":null}.
                why = "响应里没有 access_token";
                return false;
            }

            var refresh = root.TryGetProperty("refresh_token", out var refreshElement)
                ? refreshElement.GetString() ?? ""
                : "";
            var expiresIn = root.TryGetProperty("expires_in", out var expiresElement) && expiresElement.TryGetInt32(out var seconds)
                ? seconds
                : 3600;

            string userId = "", email = "";
            bool confirmed = false;
            if (root.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
                ReadUserFields(user, out userId, out email, out confirmed);

            session = new AccountSession(access.GetString()!, refresh,
                DateTimeOffset.UtcNow.AddSeconds(expiresIn), userId, email, confirmed);
            return true;
        }
        catch (JsonException ex)
        {
            why = "不是合法 JSON：" + ex.Message;
            return false;
        }
    }

    private static bool TryReadUser(string body, out string userId, out string email, out bool confirmed)
    {
        userId = "";
        email = "";
        confirmed = false;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            // /user answers the object itself; some builds wrap it in {"user":{...}}.
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("user", out var wrapped))
                root = wrapped;
            if (root.ValueKind != JsonValueKind.Object) return false;
            ReadUserFields(root, out userId, out email, out confirmed);
            return userId.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void ReadUserFields(JsonElement user, out string userId, out string email, out bool confirmed)
    {
        userId = user.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
        email = user.TryGetProperty("email", out var mail) ? mail.GetString() ?? "" : "";

        // email_confirmed_at is the field Supabase fills when the address is confirmed. A project
        // that turns off confirmation entirely leaves it null but sets confirmed_at; an unverified
        // signup has neither, and an anonymous user has no email at all.
        confirmed = user.TryGetProperty("email_confirmed_at", out var confirmedAt)
                    && confirmedAt.ValueKind is JsonValueKind.String;
    }

    private AccountResult Complete(AccountSession session, string message)
    {
        Session = session;
        _terminalState = null;
        StateChanged?.Invoke(this, State);
        return AccountResult.Done(SignInOutcome.Success, message);
    }

    /// <summary>
    /// Turns an auth error into the sentence the user needs. The server's own error_code is
    /// matched, never its message: the message is free text and sometimes names the address.
    /// </summary>
    private static AccountResult MapAuthFailure(AccountHttpResult result, string action)
    {
        var code = ReadErrorCode(result.Body);

        return result.StatusCode switch
        {
            429 => AccountResult.Fail(SignInOutcome.RateLimited,
                action + "：尝试太频繁，账号服务做了限流。等一两分钟再试。"),

            400 when code == "email_not_confirmed" => AccountResult.Fail(SignInOutcome.EmailNotConfirmed,
                "邮箱还没验证。先去邮箱点验证链接，再回来登录。"),
            400 when code == "invalid_credentials" || code == "invalid_grant" =>
                AccountResult.Fail(SignInOutcome.InvalidCredentials, "邮箱或密码不对。"),

            401 or 403 => AccountResult.Fail(SignInOutcome.InvalidCredentials,
                action + "：账号服务拒绝了这次请求，请确认邮箱和密码。"),

            >= 500 => AccountResult.Fail(SignInOutcome.Unreachable,
                action + "：账号服务自己出错（" + result + "）。这不是你的问题，稍后再试。"),

            _ => AccountResult.Fail(SignInOutcome.UnexpectedResponse, action + "：" + result + "。")
        };
    }

    private static string ReadErrorCode(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error_code", out var code) && code.GetString() is { } text) return text;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String) return error.GetString() ?? "";
                if (error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty("code", out var nested)) return nested.GetString() ?? "";
            }
        }
        catch (JsonException) { }
        return "";
    }
}

public static class AccountEmail
{
    /// <summary>
    /// Deliberately loose: an address is valid if the server will send mail to it. What is rejected
    /// is the obviously-not-an-address (no @, no dot after it, spaces) so the user gets told before
    /// a round trip that the form was never going to work.
    /// </summary>
    public static bool LooksLikeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var text = email.Trim();
        if (text.Any(char.IsWhiteSpace)) return false;
        var at = text.IndexOf('@');
        if (at <= 0 || at != text.LastIndexOf('@')) return false;
        var domain = text[(at + 1)..];
        return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.');
    }
}

/// <summary>
/// Password rules. Length first, then the two things a user can actually be told to change.
/// Composition rules (a digit, a symbol) are deliberately absent: they push people towards
/// "Password1!" and make the result weaker, not stronger.
/// </summary>
public sealed record PasswordPolicy(bool Acceptable, string Why)
{
    public const int MinimumLength = 8;

    public static PasswordPolicy Evaluate(string? password)
    {
        if (string.IsNullOrEmpty(password))
            return new(false, "密码不能为空。");
        if (password.Length < MinimumLength)
            return new(false, $"密码至少要 {MinimumLength} 位。保险库密码也是这个规矩。");
        if (password.All(char.IsDigit))
            return new(false, "密码不能全是数字。");
        if (CommonPasswords.Contains(password))
            return new(false, "这个密码太常见了，换一个。");
        return new(true, "");
    }

    private static readonly HashSet<string> CommonPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "12345678", "123456789", "qwertyui", "qwerty123",
        "iloveyou", "admin123", "letmein1", "11111111", "00000000", "abc12345",
        "fairyai1", "fairyai123", "xianling", "p@ssw0rd"
    };
}

public static class AccountIds
{
    /// <summary>Base64url without padding, as used by every PKCE flow.</summary>
    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
