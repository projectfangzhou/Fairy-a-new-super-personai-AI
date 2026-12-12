using System.Security.Cryptography;
using System.Text;

namespace FairyAI.Linux;

/// <summary>
/// Encrypts the one secret the Linux client stores: the user's model API key.
///
/// It uses AES-256-GCM with a key file whose permissions are narrowed to the owner, which is the
/// honest ceiling of what an application can do on Linux without a keyring daemon. Secret Service
/// (GNOME Keyring / KWallet) is the better home; until this client talks to it, the file is
/// <c>chmod 0600</c> and the settings screen says exactly that instead of implying more protection
/// than it has.
/// </summary>
public static class SecretBox
{
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const string Prefix = "sb1:";

    private static string KeyPath =>
        Path.Combine(LinuxPaths.ConfigHome, "fairyai", "secret.key");

    /// <summary>
    /// A human sentence for the settings screen. It does not say "encrypted" without also saying
    /// what protects the key, because a lock with the key hanging next to it is not a lock.
    /// </summary>
    public const string ProtectionNote =
        "API key 以 AES-256-GCM 存在本机的密钥文件里，密钥文件权限为仅本人可读（0600）。" +
        "这挡得住配置被随手拷走，挡不住能读你整个用户目录的人；系统钥匙串接入之前，这是真实的上限。";

    public static string Seal(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";

        var key = LoadOrCreateKey();
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var tag = new byte[TagBytes];
        var ciphertext = new byte[Encoding.UTF8.GetByteCount(plaintext)];
        var p = Encoding.UTF8.GetBytes(plaintext);

        using (var aes = new AesGcm(key, TagBytes))
            aes.Encrypt(nonce, p, ciphertext, tag);

        CryptographicOperations.ZeroMemory(p);
        return Prefix + Convert.ToBase64String(nonce) + ":" + Convert.ToBase64String(tag) + ":" +
               Convert.ToBase64String(ciphertext);
    }

    /// <summary>Empty when the value cannot be opened (wrong user, moved config, edited file).</summary>
    public static string Open(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return "";

        try
        {
            var parts = stored[Prefix.Length..].Split(':');
            if (parts.Length != 3) return "";

            var key = LoadOrCreateKey();
            var nonce = Convert.FromBase64String(parts[0]);
            var tag = Convert.FromBase64String(parts[1]);
            var ciphertext = Convert.FromBase64String(parts[2]);
            var plaintext = new byte[ciphertext.Length];

            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);

            var text = Encoding.UTF8.GetString(plaintext);
            CryptographicOperations.ZeroMemory(plaintext);
            return text;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or IOException)
        {
            // A key that cannot be opened is reported as "not set", never as garbage.
            return "";
        }
    }

    private static byte[] LoadOrCreateKey()
    {
        var path = KeyPath;
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length == KeyBytes) return existing;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var key = RandomNumberGenerator.GetBytes(KeyBytes);
        File.WriteAllBytes(path, key);
        RestrictToOwner(path);
        return key;
    }

    /// <summary>0600 on Unix. On a Windows build machine this is a no-op, and said so by returning false.</summary>
    public static bool RestrictToOwner(string path)
    {
        if (OperatingSystem.IsWindows()) return false;

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}