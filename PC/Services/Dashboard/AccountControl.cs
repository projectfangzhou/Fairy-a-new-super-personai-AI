using System.IO;
using System.Net.Http;
using MyAiAssistant.Services.Account;
using MyAiAssistant.Services.Sync;
using MyAiAssistant.Services.Vault;
using MyAiAssistant.Services.Wallpaper;

namespace MyAiAssistant.Services.Dashboard;

/// <summary>
/// The app's account control: one place that owns the session, the vault and the sync, so the
/// control centre, the dock and the dashboard all see the same state and no screen can invent its
/// own rules.
///
/// The order of operations is the point. Sync cannot be switched on before the vault is unlocked,
/// the vault cannot be created before the account is verified, and the storage connector is
/// configured on this device only — nothing about it is sent anywhere.
/// </summary>
public sealed class AccountControl : IAccountControl, IWallpaperControlView, IDisposable
{
    private readonly AccountSessionClient _client;
    private readonly AccountTokenStore _tokenStore;
    private readonly WallpaperControl _wallpaper;
    private readonly string _vaultDirectory;
    private readonly string _cacheDirectory;
    private readonly Func<DateTimeOffset> _clock;

    private VaultSession? _vault;
    private VaultSyncService? _sync;
    private IStorageConnector? _storage;
    private SyncRunReport? _lastRun;

    public AccountControl(AccountSessionClient client, AccountTokenStore tokenStore, WallpaperControl wallpaper,
        string? dataRoot = null, Func<DateTimeOffset>? clock = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _tokenStore = tokenStore ?? throw new ArgumentNullException(nameof(tokenStore));
        _wallpaper = wallpaper ?? throw new ArgumentNullException(nameof(wallpaper));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        var root = dataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FairyAI");
        _vaultDirectory = Path.Combine(root, "sync-vault");
        _cacheDirectory = Path.Combine(root, "sync-cache");

        // A session from the last run comes back without asking the user to sign in again.
        var restored = _tokenStore.Load();
        if (restored is not null) _client.Restore(restored);
        _client.StateChanged += (_, _) => PersistSession();
    }

    public AccountSessionClient Client => _client;

    /// <summary>Whether the local vault has been unlocked (or created) in this run.</summary>
    public bool VaultUnlocked => _vault is { IsLocked: false };

    private string HeaderPath => Path.Combine(_vaultDirectory, "vault.header.json");

    public bool VaultExists => File.Exists(HeaderPath);

    // ------------------------------------------------------------------ account

    public AccountViewState ReadAccount()
    {
        if (!_client.IsConfigured) return AccountViewState.NotConfigured();

        var state = _client.State;
        var session = _client.Session;
        var maySync = AccountRules.MaySync(state, session is not null, SyncWanted);

        string? blocked = null;
        if (!maySync)
        {
            // Check the session state before "not signed in": an expired/revoked session is cleared
            // from Session but its state still carries the real reason (the old order showed
            // "还没登录账号" while StatusLine said "登录已过期").
            blocked = state switch
            {
                AccountState.Unverified => "邮箱还没验证完",
                AccountState.Expired => "登录已过期，重新登录即可继续",
                AccountState.Revoked => "登录已在别处撤销",
                _ => !_client.IsSignedIn ? "还没登录账号" : (SyncWanted ? null : "同步没有开启")
            };
            blocked ??= "同步没有开启";
        }

        var syncStatus = !SyncWanted
            ? "未开启"
            : !VaultUnlocked
                ? "已开启，保险库未解锁"
                : _storage is null
                    ? "已开启，还没连接存储"
                    : _lastRun is null
                        ? "已连接，还没同步过"
                        : _lastRun.Summarize();

        return new AccountViewState(
            Configured: true,
            SignedIn: session is not null,
            State: state,
            Email: session?.Email ?? "",
            StatusLine: DescribeState(state, session is not null),
            MaySync: maySync,
            SyncBlockedReason: blocked,
            SyncStatus: syncStatus,
            KnownItems: VaultUnlocked ? (_sync?.ReadLocal().Count ?? 0) : 0,
            Conflicts: _lastRun?.Conflicts.Count ?? 0,
            SyncMessage: _lastRun?.Summarize(),
            VaultLimits: VaultKeyPolicy.RecoveryLimits);
    }

    private static string DescribeState(AccountState state, bool signedIn) => state switch
    {
        AccountState.Verified => "已登录，邮箱已验证。",
        AccountState.Unverified => "已登录，邮箱还没验证——验证完成前不能同步。",
        AccountState.Expired => "登录已过期。重新登录后同步继续，本地内容都在。",
        AccountState.Revoked => "这次登录已在别处撤销。重新登录后才能同步。",
        _ => signedIn ? "已登录。" : "没有登录。不登录也能用本地功能。"
    };

    public async Task<AccountActionResult> SignInAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        var result = await _client.SignInAsync(email, password, cancellationToken).ConfigureAwait(false);
        return new AccountActionResult(result.Ok, result.Message);
    }

    public async Task<AccountActionResult> SignUpAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        var result = await _client.SignUpAsync(email, password, cancellationToken).ConfigureAwait(false);
        return new AccountActionResult(result.Ok, result.Message);
    }

    public async Task<AccountActionResult> SignOutAsync(bool everywhere,
        CancellationToken cancellationToken = default)
    {
        var result = await _client.SignOutAsync(everywhere, cancellationToken).ConfigureAwait(false);

        // Signing out locks the vault, but never deletes the encrypted cache: the checklist says the
        // cache stays and clearing it is a separate, explicit action.
        _vault?.Lock();
        _vault = null;
        _sync = null;
        return new AccountActionResult(result.Ok, result.Message);
    }

    public async Task<AccountActionResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!_client.IsSignedIn)
            return new AccountActionResult(false, "现在没有登录。");

        var refresh = await _client.RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (refresh.Ok && _client.IsSignedIn)
            await _client.RefreshUserAsync(cancellationToken).ConfigureAwait(false);
        return new AccountActionResult(refresh.Ok, refresh.Message);
    }

    // ------------------------------------------------------------------ vault

    /// <summary>Creates the vault and hands back the recovery key, which must be shown exactly once.</summary>
    public (bool Ok, string Message, string RecoveryKey) CreateVault(string password)
    {
        if (_client.IsConfigured && _client.State != AccountState.Verified)
            return (false, "邮箱验证完成前不能创建同步保险库。", "");

        if (VaultExists) return (false, "这台机器已经有保险库，用保险库密码解锁它。", "");

        try
        {
            var vault = VaultSession.Create(password, out var recoveryKey);
            Directory.CreateDirectory(_vaultDirectory);
            File.WriteAllText(HeaderPath, vault.Header.ToJson());
            _vault = vault;
            return (true, "保险库已创建。下面这串恢复密钥只显示这一次：抄下来，离线保存。", recoveryKey);
        }
        catch (ArgumentException ex)
        {
            return (false, ex.Message, "");
        }
    }

    public (bool Ok, string Message) UnlockVault(string secretOrRecoveryKey)
    {
        if (!VaultExists) return (false, "这台机器还没有保险库，先创建一个。");

        try
        {
            var header = VaultHeader.FromJson(File.ReadAllText(HeaderPath));
            _vault = VaultSession.Unlock(header, secretOrRecoveryKey);
            return (true, "保险库已解锁。");
        }
        catch (VaultException ex)
        {
            return (false, VaultKeyPolicy.DescribeFailure(ex.Failure));
        }
        catch (IOException ex)
        {
            return (false, "保险库头文件读不出来：" + ex.Message);
        }
    }

    public void LockVault()
    {
        _vault?.Lock();
        _vault = null;
        _sync = null;
    }

    /// <summary>
    /// Connects this device to the user's own storage. The credential never leaves this machine and
    /// is never written to config.json: it lives in the vault's session only for this run.
    /// </summary>
    public (bool Ok, string Message) ConnectLocalFolder(string path)
    {
        if (!VaultUnlocked) return (false, "先解锁保险库。");
        if (string.IsNullOrWhiteSpace(path)) return (false, "没有选择目录。");

        try
        {
            _storage = new LocalFolderConnector(path);
            _sync = new VaultSyncService(_vault!, _storage, _cacheDirectory,
                () => AccountRules.MaySync(_client.State, _client.IsSignedIn, SyncWanted), _clock);
            return (true, "已连接到本地目录：" + path + "。只读写其中的 fairyai 文件夹。");
        }
        catch (ArgumentException ex)
        {
            return (false, ex.Message);
        }
    }

    public (bool Ok, string Message) ConnectWebDav(string url, string userName, string password)
    {
        if (!VaultUnlocked) return (false, "先解锁保险库。");
        if (!AccountSettings.TransportIsSafe(url))
            return (false, "这个地址不是 https，也不是本机回环地址。凭据会被明文发出，拒绝连接。");

        try
        {
            _storage = new WebDavConnector(url, userName, password);
            _sync = new VaultSyncService(_vault!, _storage, _cacheDirectory,
                () => AccountRules.MaySync(_client.State, _client.IsSignedIn, SyncWanted), _clock);
            return (true, "已连接到 WebDAV。只读写 fairyai 文件夹。");
        }
        catch (ArgumentException ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>Sync is the user's own switch, kept apart from "the account is verified".</summary>
    public bool SyncWanted { get; set; }

    public async Task<AccountActionResult> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (_sync is null) return new AccountActionResult(false, "先解锁保险库并连接你的存储。");

        _lastRun = await _sync.RunAsync(cancellationToken).ConfigureAwait(false);
        var message = _lastRun.Summarize();
        if (_lastRun.Conflicts.Count > 0)
            message += " " + string.Join(" ", _lastRun.Conflicts.Select(c => c.Describe()));
        // A blocked/unreachable/corrupt run is not a success; the caller must be able to show a
        // failure instead of the old unconditional "同步结束：上传 0，下载 0…".
        return new AccountActionResult(!_lastRun.HasProblems, message);
    }

    /// <summary>Writes the user's own decrypted content into a folder they picked.</summary>
    public AccountActionResult ExportTo(string destination)
    {
        if (_sync is null) return new AccountActionResult(false, "先解锁保险库并连接存储。");

        try
        {
            var written = _sync.ExportDecrypted(destination);
            return new AccountActionResult(true, $"已导出 {written.Count} 个文件到 {destination}。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AccountActionResult(false, "导出失败：" + ex.Message);
        }
    }

    /// <summary>Deletes the encrypted records in the user's storage. Irreversible.</summary>
    public async Task<AccountActionResult> DeleteRemoteVaultAsync(CancellationToken cancellationToken = default)
    {
        if (_sync is null) return new AccountActionResult(false, "先解锁保险库并连接存储。");

        try
        {
            var removed = await _sync.DeleteRemoteVaultAsync(cancellationToken).ConfigureAwait(false);
            return new AccountActionResult(true, $"已从你的存储里删除 {removed} 个加密文件。本机缓存还在。");
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException)
        {
            return new AccountActionResult(false, "删除没有完成：" + ex.Message);
        }
    }

    public AccountActionResult ClearLocalCache()
    {
        if (_sync is null) return new AccountActionResult(false, "先解锁保险库并连接存储。");
        var cleared = _sync.ClearLocalCache();
        return new AccountActionResult(true, $"已清除本机 {cleared} 个加密缓存文件。");
    }

    private void PersistSession()
    {
        if (_client.Session is { } session) _tokenStore.Save(session);
        else _tokenStore.Clear();
    }

    // ------------------------------------------------------------------ wallpaper

    public WallpaperViewState ReadWallpaper()
    {
        var selection = _wallpaper.Selection;
        var plan = _wallpaper.Plan;
        var tiers = WallpaperMedia.Tiers.Select(tier => tier.Describe()).ToArray();

        if (!selection.Enabled) return WallpaperViewState.Disabled(tiers);

        return new WallpaperViewState(
            Enabled: true,
            File: selection.Path is null ? null : Path.GetFileName(selection.Path),
            Quality: selection.Quality.Describe(),
            EffectiveQuality: plan.Quality.Describe(),
            Playing: _wallpaper.Running,
            Status: plan.Describe(),
            Notes: plan.Notes,
            Tiers: tiers);
    }

    public string SetEnabled(bool enabled)
    {
        _wallpaper.SetEnabled(enabled);
        return _wallpaper.Describe();
    }

    public string SetQuality(WallpaperQuality quality)
    {
        _wallpaper.SetQuality(quality);
        return _wallpaper.Describe();
    }

    public string Import(string path)
    {
        try
        {
            var selection = _wallpaper.Import(path, _wallpaper.Selection.Quality);
            return "已导入 " + Path.GetFileName(selection.Path) + "。" + _wallpaper.Describe();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return "没有导入：" + ex.Message;
        }
    }

    public string Clear()
    {
        var removed = _wallpaper.Clear();
        return $"已删除 {removed} 个导入的视频，动态壁纸已关闭。";
    }

    public void Dispose()
    {
        // Closing the app locks the vault and drops the storage credential, but it must NOT sign
        // the user out: the session is what lets the next launch resume, and clearing it here would
        // make every restart look like "you were logged out". Sign-out clears it, in SignOutAsync.
        LockVault();
        _storage = null;
    }
}