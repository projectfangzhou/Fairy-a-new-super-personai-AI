using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyAiAssistant.Services.Vault;

public enum VaultFailure
{
    /// <summary>Neither the vault password nor the recovery key produced the master key.</summary>
    WrongKeyMaterial,

    /// <summary>The vault is locked; the key is not in memory anymore.</summary>
    Locked,

    /// <summary>The AEAD tag did not verify: wrong vault, edited blob, or a truncated write.</summary>
    Tampered,

    /// <summary>Written by a newer build, or by a build we no longer support.</summary>
    UnsupportedVersion,

    /// <summary>The header itself is damaged (bad base64, impossible iteration count...).</summary>
    CorruptHeader,
}

public sealed class VaultException : Exception
{
    public VaultException(VaultFailure failure, string message) : base(message) => Failure = failure;

    public VaultFailure Failure { get; }
}

/// <summary>
/// Everything an attacker may read: who the vault is, how the key was derived, and two wrapped copies
/// of the master key. The master key itself, the vault password and the session contents are not here.
/// </summary>
public sealed class VaultHeader
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Opaque random id; not derived from the account, so it identifies nothing about the user.</summary>
    public string VaultId { get; set; } = "";

    public int KdfIterations { get; set; }

    public string KdfSalt { get; set; } = "";

    public string PasswordWrappedKey { get; set; } = "";

    /// <summary>Null when the user chose not to get a recovery key — losing the password then means losing the data.</summary>
    public string? RecoveryWrappedKey { get; set; }

    [JsonIgnore]
    public bool HasRecoveryKey => !string.IsNullOrEmpty(RecoveryWrappedKey);

    public string ToJson() => JsonSerializer.Serialize(this,
        new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never });

    public static VaultHeader FromJson(string json)
    {
        VaultHeader? header;
        try
        {
            header = JsonSerializer.Deserialize<VaultHeader>(json);
        }
        catch (JsonException ex)
        {
            throw new VaultException(VaultFailure.CorruptHeader, $"保险库头信息不是合法 JSON：{ex.Message}");
        }

        if (header is null) throw new VaultException(VaultFailure.CorruptHeader, "保险库头信息是空的。");
        return header;
    }
}

/// <summary>
/// An unlocked vault. Holds the master key in memory only, and only until <see cref="Lock"/>. Every
/// item is sealed on the client: what reaches the storage is a nonce, a tag and ciphertext, bound to
/// this vault, this item id and this revision.
/// </summary>
public sealed class VaultSession : IDisposable
{
    private byte[]? _masterKey;

    private VaultSession(VaultHeader header, byte[] masterKey)
    {
        Header = header;
        _masterKey = masterKey;
    }

    public VaultHeader Header { get; }

    public bool IsLocked => _masterKey is null;

    /// <summary>
    /// The master key itself, for code that must bind its own ciphertext to this vault (the sync
    /// records do). Reading it after <see cref="Lock"/> throws rather than handing out a zeroed key,
    /// so a caller fails loudly instead of sealing something nobody can ever open.
    /// </summary>
    public byte[] MasterKey => _masterKey
        ?? throw new VaultException(VaultFailure.Locked, "保险库已锁定，先解锁再读写。");

    /// <summary>Creates a vault and hands back the recovery key. The caller must show it once and stop keeping it.</summary>
    public static VaultSession Create(string password, out string recoveryKey,
        int iterations = VaultCrypto.DefaultIterations, bool issueRecoveryKey = true)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            throw new ArgumentException("保险库密码至少 8 位；它和账号登录密码是两回事。", nameof(password));

        var masterKey = VaultCrypto.RandomBytes(VaultCrypto.KeyBytes);
        var salt = VaultCrypto.RandomBytes(VaultCrypto.SaltBytes);
        var vaultId = Guid.NewGuid().ToString("N");

        var passwordKey = VaultCrypto.DeriveKey(password, salt, iterations);
        var passwordCipher = VaultCrypto.Seal(passwordKey, masterKey, WrapAad(vaultId, "password"),
            out var passwordNonce, out var passwordTag);
        VaultCrypto.Zero(passwordKey);

        string? wrappedRecovery = null;
        recoveryKey = "";
        if (issueRecoveryKey)
        {
            var entropy = VaultCrypto.RandomBytes(VaultCrypto.RecoveryEntropyBytes);
            recoveryKey = VaultCrypto.FormatRecoveryKey(entropy);

            var recoveryKek = VaultCrypto.DeriveKey(entropy, salt, iterations);
            var recoveryCipher = VaultCrypto.Seal(recoveryKek, masterKey, WrapAad(vaultId, "recovery"),
                out var recoveryNonce, out var recoveryTag);
            VaultCrypto.Zero(recoveryKek);
            VaultCrypto.Zero(entropy);

            wrappedRecovery = Convert.ToBase64String(
                VaultCrypto.Pack(recoveryNonce, recoveryTag, recoveryCipher));
        }

        var header = new VaultHeader
        {
            Version = VaultHeader.CurrentVersion,
            VaultId = vaultId,
            KdfIterations = iterations,
            KdfSalt = Convert.ToBase64String(salt),
            PasswordWrappedKey = Convert.ToBase64String(
                VaultCrypto.Pack(passwordNonce, passwordTag, passwordCipher)),
            RecoveryWrappedKey = wrappedRecovery,
        };

        return new VaultSession(header, masterKey);
    }

    /// <summary>Accepts either the vault password or the recovery key. An account password resets nothing here.</summary>
    public static VaultSession Unlock(VaultHeader header, string secret)
    {
        if (header.Version != VaultHeader.CurrentVersion)
            throw new VaultException(VaultFailure.UnsupportedVersion,
                $"保险库版本是 {header.Version}，本程序只认识 {VaultHeader.CurrentVersion}。");

        if (header.KdfIterations < VaultCrypto.MinIterations)
            throw new VaultException(VaultFailure.CorruptHeader,
                $"保险库声明的 PBKDF2 迭代次数只有 {header.KdfIterations}，低于下限 {VaultCrypto.MinIterations}，拒绝用它解密。");

        byte[] salt;
        try
        {
            salt = Convert.FromBase64String(header.KdfSalt);
        }
        catch (FormatException)
        {
            throw new VaultException(VaultFailure.CorruptHeader, "保险库的 KDF 盐不是合法 base64。");
        }

        if (string.IsNullOrEmpty(secret))
            throw new VaultException(VaultFailure.WrongKeyMaterial,
                "没有提供保险库密码或恢复密钥，无法解锁。");

        var passwordKey = VaultCrypto.DeriveKey(secret, salt, header.KdfIterations);
        if (TryUnwrap(passwordKey, header.PasswordWrappedKey, WrapAad(header.VaultId, "password"), out var masterKey))
        {
            VaultCrypto.Zero(passwordKey);
            return new VaultSession(header, masterKey);
        }
        VaultCrypto.Zero(passwordKey);

        if (header.HasRecoveryKey && VaultCrypto.TryParseRecoveryKey(secret, out var entropy))
        {
            var recoveryKey = VaultCrypto.DeriveKey(entropy, salt, header.KdfIterations);
            VaultCrypto.Zero(entropy);
            if (TryUnwrap(recoveryKey, header.RecoveryWrappedKey!, WrapAad(header.VaultId, "recovery"), out masterKey))
            {
                VaultCrypto.Zero(recoveryKey);
                return new VaultSession(header, masterKey);
            }
            VaultCrypto.Zero(recoveryKey);
        }

        throw new VaultException(VaultFailure.WrongKeyMaterial,
            "保险库密码和恢复密钥都对不上。重置账号登录密码不会、也无法恢复保险库密钥。");
    }

    public VaultEnvelope Seal(string itemId, long revision, byte[] plaintext)
    {
        var key = RequireKey();
        if (string.IsNullOrWhiteSpace(itemId)) throw new ArgumentException("itemId 不能为空。", nameof(itemId));

        var ciphertext = VaultCrypto.Seal(key, plaintext, ItemAad(itemId, revision), out var nonce, out var tag);
        return new VaultEnvelope
        {
            ItemId = itemId,
            Revision = revision,
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(ciphertext),
        };
    }

    public VaultEnvelope SealText(string itemId, long revision, string text) =>
        Seal(itemId, revision, Encoding.UTF8.GetBytes(text));

    public byte[] Open(VaultEnvelope envelope)
    {
        var key = RequireKey();
        try
        {
            return VaultCrypto.Open(key,
                Convert.FromBase64String(envelope.Nonce),
                Convert.FromBase64String(envelope.Tag),
                Convert.FromBase64String(envelope.Ciphertext),
                ItemAad(envelope.ItemId, envelope.Revision));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new VaultException(VaultFailure.Tampered,
                $"'{envelope.ItemId}' 的第 {envelope.Revision} 版对不上：内容被改过、被截断，或者不属于这个保险库。");
        }
    }

    public string OpenText(VaultEnvelope envelope) => Encoding.UTF8.GetString(Open(envelope));

    /// <summary>Drops the master key. The encrypted cache stays on disk; unlocking again brings it back.</summary>
    public void Lock()
    {
        VaultCrypto.Zero(_masterKey);
        _masterKey = null;
    }

    public void Dispose() => Lock();

    private byte[] RequireKey()
    {
        var key = _masterKey;
        if (key is null) throw new VaultException(VaultFailure.Locked, "保险库已锁定，先解锁再读写。");
        return key;
    }

    private static byte[] WrapAad(string vaultId, string kind) =>
        Encoding.UTF8.GetBytes($"fairy-vault|{VaultHeader.CurrentVersion}|{vaultId}|{kind}");

    private byte[] ItemAad(string itemId, long revision) =>
        Encoding.UTF8.GetBytes($"fairy-vault|{VaultHeader.CurrentVersion}|{Header.VaultId}|item|{itemId}|{revision}");

    private static bool TryUnwrap(byte[] key, string wrappedBase64, byte[] aad, out byte[] masterKey)
    {
        masterKey = Array.Empty<byte>();
        try
        {
            var (nonce, tag, ciphertext) = VaultCrypto.Unpack(Convert.FromBase64String(wrappedBase64));
            masterKey = VaultCrypto.Open(key, nonce, tag, ciphertext, aad);
            return masterKey.Length == VaultCrypto.KeyBytes;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// What we are allowed to promise about recovery. These are shown at vault creation and again on every
/// unrecoverable unlock, so nobody discovers the rules only after losing a password.
/// </summary>
public static class VaultKeyPolicy
{
    public static IReadOnlyList<string> RecoveryLimits { get; } = new[]
    {
        "保险库密码与账号登录密码是两个独立的东西；重置登录密码不会恢复保险库密钥。",
        "恢复密钥只在创建保险库时显示一次，仙灵不保存它。",
        "保险库密码和恢复密钥同时丢失时，云端密文不可恢复——仙灵与同步服务都不持有可解密的那把钥匙。",
        "退出登录会锁定保险库并保留本机加密缓存；清除本机缓存是另一个需要单独确认的操作。",
    };

    public static string DescribeFailure(VaultFailure failure) => failure switch
    {
        VaultFailure.WrongKeyMaterial => "保险库密码或恢复密钥不正确。两者都丢失时数据无法恢复。",
        VaultFailure.Locked => "保险库已锁定。",
        VaultFailure.Tampered => "内容校验失败：数据被改动、被截断，或不属于这个保险库。",
        VaultFailure.UnsupportedVersion => "保险库版本比本程序新，请先升级。",
        VaultFailure.CorruptHeader => "保险库头信息已损坏。",
        _ => failure.ToString(),
    };
}
