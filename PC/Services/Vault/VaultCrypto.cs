using System.Security.Cryptography;
using System.Text;

namespace MyAiAssistant.Services.Vault;

/// <summary>
/// The primitives behind the sync vault: PBKDF2 for turning a user secret into a key-encryption key,
/// AES-256-GCM for everything that leaves the process, and Base32 for the recovery key a human has to
/// write down. Nothing here knows about accounts, providers or storage — it only knows that the only
/// copy of the plaintext key is the one the user can reproduce.
/// </summary>
public static class VaultCrypto
{
    /// <summary>OWASP's 2023 floor for PBKDF2-HMAC-SHA256. Lower values are refused, not "warned about".</summary>
    public const int MinIterations = 100_000;

    public const int DefaultIterations = 600_000;
    public const int SaltBytes = 16;
    public const int KeyBytes = 32;
    public const int NonceBytes = 12;
    public const int TagBytes = 16;

    /// <summary>160 bits of entropy: 32 Base32 characters, eight hand-copyable groups.</summary>
    public const int RecoveryEntropyBytes = 20;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] RandomBytes(int count)
    {
        var buffer = new byte[count];
        RandomNumberGenerator.Fill(buffer);
        return buffer;
    }

    public static byte[] DeriveKey(byte[] secret, byte[] salt, int iterations)
    {
        GuardIterations(iterations);
        return Rfc2898DeriveBytes.Pbkdf2(secret, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);
    }

    public static byte[] DeriveKey(string secret, byte[] salt, int iterations) =>
        DeriveKey(Encoding.UTF8.GetBytes(secret), salt, iterations);

    public static byte[] Seal(byte[] key, byte[] plaintext, byte[] associatedData,
        out byte[] nonce, out byte[] tag)
    {
        nonce = RandomBytes(NonceBytes);
        tag = new byte[TagBytes];
        var ciphertext = new byte[plaintext.Length];
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        return ciphertext;
    }

    public static byte[] Open(byte[] key, byte[] nonce, byte[] tag, byte[] ciphertext, byte[] associatedData)
    {
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, TagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
        return plaintext;
    }

    /// <summary>nonce | tag | ciphertext — one opaque blob for storage.</summary>
    public static byte[] Pack(byte[] nonce, byte[] tag, byte[] ciphertext)
    {
        var packed = new byte[NonceBytes + TagBytes + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, NonceBytes);
        Buffer.BlockCopy(tag, 0, packed, NonceBytes, TagBytes);
        Buffer.BlockCopy(ciphertext, 0, packed, NonceBytes + TagBytes, ciphertext.Length);
        return packed;
    }

    public static (byte[] Nonce, byte[] Tag, byte[] Ciphertext) Unpack(byte[] packed)
    {
        if (packed.Length < NonceBytes + TagBytes)
            throw new CryptographicException("wrapped key blob is shorter than a nonce and a tag");

        var nonce = new byte[NonceBytes];
        var tag = new byte[TagBytes];
        var ciphertext = new byte[packed.Length - NonceBytes - TagBytes];
        Buffer.BlockCopy(packed, 0, nonce, 0, NonceBytes);
        Buffer.BlockCopy(packed, NonceBytes, tag, 0, TagBytes);
        Buffer.BlockCopy(packed, NonceBytes + TagBytes, ciphertext, 0, ciphertext.Length);
        return (nonce, tag, ciphertext);
    }

    /// <summary>Base32, grouped in fours so it can be read off a screen and typed back.</summary>
    public static string FormatRecoveryKey(byte[] entropy)
    {
        var encoded = Base32Encode(entropy);
        var groups = new List<string>();
        for (var i = 0; i < encoded.Length; i += 4)
            groups.Add(encoded.Substring(i, Math.Min(4, encoded.Length - i)));
        return string.Join('-', groups);
    }

    /// <summary>Accepts the dashed form, lowercase, or the same characters pasted without separators.</summary>
    public static bool TryParseRecoveryKey(string? text, out byte[] entropy)
    {
        entropy = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text)) return false;

        var compact = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '-' or ' ' or '\t' or '_') continue;
            if (char.IsWhiteSpace(c)) continue;
            compact.Append(char.ToUpperInvariant(c));
        }

        var decoded = Base32Decode(compact.ToString());
        if (decoded is null || decoded.Length != RecoveryEntropyBytes) return false;
        entropy = decoded;
        return true;
    }

    public static void Zero(byte[]? buffer)
    {
        if (buffer is not null) CryptographicOperations.ZeroMemory(buffer);
    }

    private static void GuardIterations(int iterations)
    {
        if (iterations < MinIterations)
            throw new ArgumentOutOfRangeException(nameof(iterations), iterations,
                $"PBKDF2 迭代次数不能低于 {MinIterations}，否则派生密钥的保护强度不够。");
    }

    private static string Base32Encode(byte[] data)
    {
        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bitsLeft = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                output.Append(Base32Alphabet[(buffer >> (bitsLeft - 5)) & 0x1F]);
                bitsLeft -= 5;
            }
        }
        if (bitsLeft > 0) output.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        return output.ToString();
    }

    private static byte[]? Base32Decode(string text)
    {
        var output = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bitsLeft = 0;
        foreach (var c in text)
        {
            var index = Base32Alphabet.IndexOf(c);
            if (index < 0) return null;
            buffer = (buffer << 5) | index;
            bitsLeft += 5;
            if (bitsLeft < 8) continue;
            output.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
            bitsLeft -= 8;
        }
        return output.ToArray();
    }
}
