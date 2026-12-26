using System.Text.Json;
using MyAiAssistant.Services.Account;

namespace Account.Tests;

/// <summary>
/// The account system's rules, pinned without a network.
///
/// The failures that matter here are the quiet ones: an unverified address being allowed to sync,
/// a tunnel being mistaken for a revoked session, an auth error being answered with "something went
/// wrong" instead of "this address is not confirmed yet". Each of those is a check below.
/// </summary>
internal static class Program
{
    private static int _checks;

    private static int Main()
    {
        try
        {
            VerificationGate();
            SignInOutcomes();
            RefreshAndRevocation();
            SignOutScopes();
            UserRefresh();
            SignUp();
            PasswordReset();
            DeleteAccount();
            Persistence();
            Pkce();
            AccountDefaultsAndOverrides();

            Console.WriteLine($"All {_checks} account checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
    }

    // ----------------------------------------------------------------- 1

    private static void VerificationGate()
    {
        // Signed out: nothing is available, and the refusal says so.
        Check(!AccountRules.MaySync(AccountState.SignedOut, signedIn: false, syncEnabledByUser: true),
            "signed out, sync is off even if the switch is on");
        Check(AccountRules.ExplainRefusal(AccountState.SignedOut, false, SyncAction.ConnectStorage) is { } a
              && a.Contains("登录"), "signed out refusal tells the user to sign in");

        // Unverified: the user's switch cannot override the server's answer.
        Check(!AccountRules.MaySync(AccountState.Unverified, true, true),
            "an unverified address cannot sync, even with sync switched on");
        var refusal = AccountRules.ExplainRefusal(AccountState.Unverified, true, SyncAction.Upload);
        Check(refusal is not null && refusal.Contains("验证"), "unverified refusal names verification");
        Check(!AccountRules.Capabilities(AccountState.Unverified).CanConnectStorage,
            "an unverified address cannot connect storage");
        Check(AccountRules.Capabilities(AccountState.Unverified).CanSignOut,
            "an unverified session can still sign out");

        // Verified: the user's own switch still decides. Verification is permission, not consent.
        Check(!AccountRules.MaySync(AccountState.Verified, true, syncEnabledByUser: false),
            "a verified account still respects the user's own switch being off");
        Check(AccountRules.MaySync(AccountState.Verified, true, true), "verified + switch on may sync");
        Check(AccountRules.ExplainRefusal(AccountState.Verified, true, SyncAction.Upload) is null,
            "no refusal text when the action is allowed");

        // Expired and revoked are refused too, with different sentences: one says "sign in again",
        // the other says "you were signed out elsewhere". A user reading both must not confuse them.
        var expired = AccountRules.ExplainRefusal(AccountState.Expired, true, SyncAction.Upload);
        var revoked = AccountRules.ExplainRefusal(AccountState.Revoked, true, SyncAction.Upload);
        Check(expired is not null && expired.Contains("过期"), "expired says the login expired");
        Check(revoked is not null && revoked.Contains("撤销"), "revoked says it was revoked elsewhere");
        Check(expired != revoked, "expired and revoked do not share one sentence");
        Check(AccountRules.ExplainRefusal(AccountState.Expired, true, SyncAction.Upload) is { } e
              && e.Contains("不会丢"), "an expired login promises the local content is still there");
    }

    // ----------------------------------------------------------------- 2

    private static void SignInOutcomes()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");

        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        var ok = client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();
        Check(ok.Ok, "a 200 with a session signs in");
        Check(client.State == AccountState.Verified, "a confirmed address yields Verified");
        Check(client.IsSignedIn, "the client now holds a session");
        Check(ok.Message.Contains("已验证"), "the message says the address is verified");

        transport.Queue(200, SessionJson("user-2", "bob@example.com", confirmed: false));
        var unverified = client.SignInAsync("bob@example.com", "another long pass").GetAwaiter().GetResult();
        Check(unverified.Ok, "signing in before confirming is still allowed");
        Check(client.State == AccountState.Unverified, "an unconfirmed address yields Unverified");
        Check(unverified.Message.Contains("验证"), "the message tells the user to confirm first");

        transport.Queue(400, "{\"error\":\"invalid_grant\",\"error_code\":\"invalid_credentials\"}");
        var wrong = client.SignInAsync("ada@example.com", "wrong password").GetAwaiter().GetResult();
        Check(!wrong.Ok && wrong.Outcome == SignInOutcome.InvalidCredentials, "a wrong password is InvalidCredentials");
        Check(wrong.Message.Contains("邮箱或密码"), "the wrong-password message does not say which one");
        Check(!wrong.StateChanged, "a failed sign-in changes no state");
        Check(client.State == AccountState.Unverified, "a failed sign-in leaves the previous session alone");

        transport.Queue(400, "{\"error_code\":\"email_not_confirmed\"}");
        var notConfirmed = client.SignInAsync("bob@example.com", "another long pass").GetAwaiter().GetResult();
        Check(notConfirmed.Outcome == SignInOutcome.EmailNotConfirmed, "email_not_confirmed has its own outcome");
        Check(notConfirmed.Message.Contains("验证"), "it tells the user to confirm the address");

        transport.Queue(429, "{}");
        var limited = client.SignInAsync("ada@example.com", "another long pass").GetAwaiter().GetResult();
        Check(limited.Outcome == SignInOutcome.RateLimited && limited.Message.Contains("限流"),
            "429 is reported as throttling, not as a bad password");

        transport.NextException = new HttpRequestException("no such host");
        var offline = client.SignInAsync("ada@example.com", "another long pass").GetAwaiter().GetResult();
        Check(offline.Outcome == SignInOutcome.Unreachable, "a network failure is Unreachable");
        Check(offline.Message.Contains("本地功能"), "it says local features keep working");
        Check(client.State == AccountState.Unverified, "an offline sign-in does not disturb the session");

        // An unconfigured client never sends a password anywhere.
        var before = transport.Posts;
        var none = new AccountSessionClient(transport, "", null);
        var configured = none.SignInAsync("ada@example.com", "another long pass").GetAwaiter().GetResult();
        Check(configured.Outcome == SignInOutcome.NotConfigured, "no project means NotConfigured");
        Check(transport.Posts == before, "an unconfigured client sends nothing");
    }

    // ----------------------------------------------------------------- 3

    private static void RefreshAndRevocation()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();

        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true, refresh: "rt-2"));
        var refreshed = client.RefreshAsync().GetAwaiter().GetResult();
        Check(refreshed.Ok, "a 200 refresh succeeds");
        Check(client.Session!.RefreshToken == "rt-2", "the rotated refresh token replaces the old one");
        Check(client.State == AccountState.Verified, "refreshing keeps the verified state");

        transport.Queue(400, "{\"error_code\":\"refresh_token_not_found\"}");
        var rejected = client.RefreshAsync().GetAwaiter().GetResult();
        Check(rejected.Ok && rejected.Outcome == SignInOutcome.SessionRejected,
            "a rejected refresh reports the session as rejected");
        Check(client.State == AccountState.Expired, "a rejected refresh moves the session to Expired");
        Check(client.Session is null, "the dead session is dropped");
        Check(rejected.Message.Contains("本地内容"), "the message promises local content is intact");

        // Same endpoint, but the network is gone: that is not a revocation.
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();
        transport.NextException = new HttpRequestException("offline");
        var offline = client.RefreshAsync().GetAwaiter().GetResult();
        Check(offline.Outcome == SignInOutcome.Unreachable, "an offline refresh is Unreachable");
        Check(client.State == AccountState.Verified, "an offline refresh keeps the session and its state");

        // A 500 is the server's problem, not the user's credential.
        transport.Queue(503, "{}");
        var serverDown = client.RefreshAsync().GetAwaiter().GetResult();
        Check(!serverDown.Ok && client.State == AccountState.Verified,
            "a 503 during refresh leaves the session usable");
    }

    // ----------------------------------------------------------------- 4

    private static void SignOutScopes()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();

        transport.Queue(204, "");
        var local = client.SignOutAsync().GetAwaiter().GetResult();
        Check(local.Ok && client.State == AccountState.SignedOut, "signing out clears the local session");
        Check(transport.LastPath == "/logout", "a local sign-out calls /logout");
        Check(local.Message.Contains("缓存"), "the message says the encrypted cache is kept");

        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();
        transport.Queue(204, "");
        var everywhere = client.SignOutAsync(signOutEverywhere: true).GetAwaiter().GetResult();
        Check(transport.LastPath == "/logout?scope=others", "signing out everywhere asks for the others scope");
        Check(everywhere.Message.Contains("全局"), "the message says every device was signed out");

        // The local session goes away even when the request cannot be sent — but the message must
        // not claim the token was revoked.
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();
        transport.NextException = new HttpRequestException("offline");
        var offline = client.SignOutAsync(signOutEverywhere: true).GetAwaiter().GetResult();
        Check(client.State == AccountState.SignedOut, "an offline sign-out still signs out locally");
        Check(!offline.Message.Contains("已全局退出"), "an offline sign-out does not claim a global sign-out");
        Check(offline.Message.Contains("没有送达"), "it says the request did not arrive");

        var nobody = client.SignOutAsync().GetAwaiter().GetResult();
        Check(!nobody.Ok, "signing out twice is refused instead of pretending");
    }

    // ----------------------------------------------------------------- 5

    private static void UserRefresh()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: false));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();
        Check(client.State == AccountState.Unverified, "the test starts unverified");

        transport.Queue(200, "{\"id\":\"user-1\",\"email\":\"ada@example.com\",\"email_confirmed_at\":\"2026-01-01T00:00:00Z\"}");
        var healed = client.RefreshUserAsync().GetAwaiter().GetResult();
        Check(healed.Ok, "reading the user succeeds");
        Check(client.State == AccountState.Verified, "confirming the address flips the state without a new sign-in");
        Check(healed.Message.Contains("验证完成"), "the message says verification is done");

        transport.Queue(200, "{\"user\":{\"id\":\"user-1\",\"email\":\"ada@example.com\",\"email_confirmed_at\":null}}");
        var stillThere = client.RefreshUserAsync().GetAwaiter().GetResult();
        Check(!stillThere.Message.Contains("验证完成"), "a null confirmation date is not reported as verified");
    }

    // ----------------------------------------------------------------- 6

    private static void SignUp()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");

        // With confirmation on, Supabase answers a user and a null session.
        transport.Queue(200, "{\"user\":{\"id\":\"user-9\",\"email\":\"new@example.com\",\"email_confirmed_at\":null},\"session\":null}");
        var signup = client.SignUpAsync("new@example.com", "nine letter pass").GetAwaiter().GetResult();
        Check(signup.Ok, "a signup that needs confirmation still succeeds");
        Check(!client.IsSignedIn, "a signup that needs confirmation is not signed in");
        Check(signup.Message.Contains("验证邮件"), "the message says a verification mail went out");

        var shortPassword = client.SignUpAsync("new@example.com", "short").GetAwaiter().GetResult();
        Check(!shortPassword.Ok, "a short password is refused before the request");
        Check(transport.Posts == 1, "the short password never reached the network");
        Check(shortPassword.Message.Contains("8"), "the refusal quotes the minimum length");

        Check(!PasswordPolicy.Evaluate("12345678").Acceptable, "an all-digit password is refused");
        Check(!PasswordPolicy.Evaluate("password").Acceptable, "a common password is refused");
        Check(PasswordPolicy.Evaluate("correct horse battery").Acceptable, "a long passphrase is accepted");

        Check(!AccountEmail.LooksLikeEmail("not-an-address"), "an address without @ is refused");
        Check(!AccountEmail.LooksLikeEmail("a@b"), "an address without a dot is refused");
        Check(!AccountEmail.LooksLikeEmail("a b@c.com"), "an address with a space is refused");
        Check(AccountEmail.LooksLikeEmail("ada@example.com"), "an ordinary address passes");
    }

    // ----------------------------------------------------------------- 7

    private static void PasswordReset()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");

        // Signed in first: a reset request must leave the signed-in session exactly as it was,
        // because the user asked for a mail, not for a sign-out.
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();
        var sessionBefore = client.Session;

        transport.Queue(200, "{}");
        var sent = client.RequestPasswordResetAsync("who@example.com", "https://fairy.example/portal")
            .GetAwaiter().GetResult();
        Check(sent.Ok && sent.Message.Contains("如果这个邮箱"), "the reset message never confirms an account exists");

        transport.Queue(200, "{}");
        var other = client.RequestPasswordResetAsync("nobody@example.com", "https://fairy.example/portal")
            .GetAwaiter().GetResult();
        Check(other.Message == sent.Message, "an unknown address gets exactly the same sentence");
        // Requesting a reset never changes who is signed in: a signed-in user asking for a reset
        // stays signed in, with the same session.
        Check(sessionBefore == client.Session, "the signed-in session is untouched by a reset request");
    }

    // ----------------------------------------------------------------- 8

    private static void DeleteAccount()
    {
        var transport = new FakeTransport();
        var client = new AccountSessionClient(transport, "pk_test", "https://demo.supabase.co");
        transport.Queue(200, SessionJson("user-1", "ada@example.com", confirmed: true));
        client.SignInAsync("ada@example.com", "correct horse battery").GetAwaiter().GetResult();

        transport.Queue(403, "{}");
        var refused = client.DeleteAccountAsync().GetAwaiter().GetResult();
        Check(!refused.Ok, "a refused deletion is a failure");
        Check(client.IsSignedIn, "a refused deletion keeps the session");
        Check(refused.Message.Contains("本地内容"), "the refusal says local content is untouched");

        transport.Queue(200, "{}");
        var deleted = client.DeleteAccountAsync().GetAwaiter().GetResult();
        Check(deleted.Ok && client.State == AccountState.SignedOut, "a successful deletion signs the user out");
        Check(deleted.Message.Contains("云盘"), "the message says the user's own storage was not touched");
    }

    // ----------------------------------------------------------------- 9

    private static void Persistence()
    {
        var directory = Path.Combine(Path.GetTempPath(), "account-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sealer = new ReversingSealer();
            var store = new AccountTokenStore(directory, sealer);
            var session = new AccountSession("at-1", "rt-1", DateTimeOffset.UtcNow.AddHours(1),
                "user-1", "ada@example.com", true);

            Check(store.Save(session), "the session saves");
            var raw = File.ReadAllText(store.FilePath);
            Check(!raw.Contains("rt-1"), "the refresh token is not in the file as plain text");
            Check(!raw.Contains("ada@example.com"), "the address is not in the file as plain text");

            var loaded = store.Load();
            Check(loaded is not null && loaded.RefreshToken == "rt-1", "the session loads back");
            Check(loaded!.EmailConfirmed, "the confirmed flag survives a round trip");

            Check(store.Clear() && store.Load() is null, "clearing removes the stored session");

            // A locked sealer must not be reported as "signed out".
            store.Save(session);
            var locked = new AccountTokenStore(directory, new ReversingSealer { Locked = true });
            Check(locked.Load() is null, "a locked store returns no session");
            Check(locked.LastError is not null && locked.LastError.Contains("锁定"),
                "the locked store says why instead of pretending the user signed out");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // ----------------------------------------------------------------- 10

    private static void Pkce()
    {
        var pair = AccountPkce.Create();
        Check(pair.Verifier.Length >= 43 && pair.Verifier.Length <= 128, "the verifier is in the RFC length range");
        Check(!pair.Verifier.Any(c => c is '+' or '/' or '='), "the verifier is base64url");
        Check(AccountPkce.Challenge(pair.Verifier) == pair.Challenge, "the challenge is the S256 of the verifier");
        Check(pair.Challenge != pair.Verifier, "the challenge is not the verifier");

        Check(AccountPkce.TryReadCallback("https://app.local/callback?code=abc&state=xyz", out var code, out var state, out _),
            "a query callback parses");
        Check(code == "abc" && state == "xyz", "the code and state come out unchanged");

        Check(AccountPkce.TryReadCallback("fairyai://callback#code=q1&state=s1", out code, out state, out _),
            "a fragment callback parses");
        Check(code == "q1" && state == "s1", "the fragment values come out");

        Check(AccountPkce.TryReadCallback("https://app.local/callback?error=access_denied", out _, out _, out var error),
            "an error callback is recognised");
        Check(error == "access_denied", "the error code survives");

        Check(!AccountPkce.TryReadCallback("https://app.local/callback", out _, out _, out _),
            "a callback with nothing in it is not a sign-in");

        var url = AccountPkce.BuildAuthorizeUrl("https://demo.supabase.co/auth/v1", "pk_test",
            "http://127.0.0.1:8137/account/callback", "st", "ch");
        Check(url.StartsWith("https://demo.supabase.co/auth/v1/authorize?"), "the authorise URL keeps the base path");
        Check(url.Contains("code_challenge_method=S256"), "the URL asks for S256");
        Check(url.Contains("state=st"), "the URL carries the state");
    }

    // ----------------------------------------------------------------- 11

    private static void AccountDefaultsAndOverrides()
    {
        // No config file at all: the app now uses the same public project as the website,
        // so the control centre's account panel works without a hand-written config.json.
        var missing = Path.Combine(Path.GetTempPath(), "fairyai-no-config-" + Guid.NewGuid().ToString("N") + ".json");
        var (defaultUrl, defaultKey) = AccountSettings.Read(missing);
        Check(defaultUrl == AccountDefaults.AuthBaseUrl, "no config falls back to the website's project");
        Check(defaultKey == AccountDefaults.PublishableKey, "no config falls back to the public publishable key");
        Check(AccountSettings.LooksLikeHttps(defaultUrl), "the shared project is https");

        var path = Path.Combine(Path.GetTempPath(), "fairyai-config-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"Account\":{\"AuthBaseUrl\":\"https://own.example\",\"PublishableKey\":\"pk_own\"}}");
            var (ownUrl, ownKey) = AccountSettings.Read(path);
            Check(ownUrl == "https://own.example" && ownKey == "pk_own", "an explicit project overrides both defaults");

            File.WriteAllText(path, "{\"Account\":{\"AuthBaseUrl\":\"\",\"PublishableKey\":\"\"}}");
            (ownUrl, ownKey) = AccountSettings.Read(path);
            Check(ownUrl == AccountDefaults.AuthBaseUrl && ownKey == AccountDefaults.PublishableKey,
                "empty account values fall back instead of leaving the feature off");

            File.WriteAllText(path, "not json");
            (ownUrl, ownKey) = AccountSettings.Read(path);
            Check(ownUrl == AccountDefaults.AuthBaseUrl && ownKey == AccountDefaults.PublishableKey,
                "a corrupt config does not make the account feature look unconfigured");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ----------------------------------------------------------------- helpers

    private static string SessionJson(string userId, string email, bool confirmed, string refresh = "rt-1") =>
        JsonSerializer.Serialize(new
        {
            access_token = "at-" + userId,
            refresh_token = refresh,
            expires_in = 3600,
            user = new
            {
                id = userId,
                email,
                email_confirmed_at = confirmed ? "2026-01-01T00:00:00Z" : (string?)null
            }
        });

    private sealed class FakeTransport : IAccountTransport
    {
        private readonly Queue<(int Status, string Body)> _answers = new();

        public bool AlwaysFail { get; set; }

        public Exception? NextException { get; set; }

        public int Posts { get; private set; }

        public string LastPath { get; private set; } = "";

        public void Queue(int status, string body) => _answers.Enqueue((status, body));

        private AccountHttpResult Answer(string path)
        {
            LastPath = path;
            if (NextException is { } boom)
            {
                NextException = null;
                throw boom;
            }
            if (_answers.Count == 0) throw new InvalidOperationException("the test queued no answer for " + path);
            var (status, body) = _answers.Dequeue();
            return new AccountHttpResult(status, body);
        }

        public Task<AccountHttpResult> PostAsync(string path, string jsonBody, string? accessToken,
            CancellationToken cancellationToken = default)
        {
            Posts++;
            return Task.FromResult(Answer(path));
        }

        public Task<AccountHttpResult> GetAsync(string path, string? accessToken,
            CancellationToken cancellationToken = default) => Task.FromResult(Answer(path));

        public Task<AccountHttpResult> DeleteAsync(string path, string? accessToken,
            CancellationToken cancellationToken = default) => Task.FromResult(Answer(path));
    }

    /// <summary>Not encryption, but enough to prove the store never writes plaintext.</summary>
    private sealed class ReversingSealer : ISecretSealer
    {
        public bool Locked { get; init; }

        public bool IsLocked => Locked;

        public string Seal(string plaintext) =>
            new(plaintext.Reverse().ToArray());

        public string Open(string ciphertext) =>
            Locked ? "" : new(ciphertext.Reverse().ToArray());
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new Exception(name);
    }
}
