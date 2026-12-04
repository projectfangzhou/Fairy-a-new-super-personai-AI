using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services.Vault;

/// <summary>What actually gets written to the user's storage: an opaque id, a revision, and ciphertext.</summary>
public sealed class VaultEnvelope
{
    public string ItemId { get; set; } = "";

    public long Revision { get; set; }

    public string Nonce { get; set; } = "";

    public string Tag { get; set; } = "";

    public string Ciphertext { get; set; } = "";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static VaultEnvelope FromJson(string json)
    {
        VaultEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<VaultEnvelope>(json);
        }
        catch (JsonException ex)
        {
            throw new VaultException(VaultFailure.CorruptHeader, $"同步条目不是合法 JSON：{ex.Message}");
        }

        if (envelope is null || string.IsNullOrEmpty(envelope.ItemId) || string.IsNullOrEmpty(envelope.Ciphertext))
            throw new VaultException(VaultFailure.CorruptHeader, "同步条目缺少 itemId 或密文。");
        return envelope;
    }
}

/// <summary>
/// The on-disk layout of a vault directory. Only sealed bytes are ever written: the header holds the
/// two wrapped master keys, each item file holds a nonce, a tag and ciphertext, and nothing here can
/// recover a plaintext without a key that lives in the user's head or on the user's paper.
/// </summary>
public static class VaultStorage
{
    public const string HeaderFileName = "vault.header.json";

    private static readonly Regex SafeItemId = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    public static string SaveHeader(string directory, VaultHeader header)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, HeaderFileName);
        File.WriteAllText(path, header.ToJson());
        return path;
    }

    public static VaultHeader LoadHeader(string directory)
    {
        var path = Path.Combine(directory, HeaderFileName);
        if (!File.Exists(path))
            throw new VaultException(VaultFailure.CorruptHeader, $"目录里没有 {HeaderFileName}，这不是一个保险库。");
        return VaultHeader.FromJson(File.ReadAllText(path));
    }

    public static string ItemPath(string directory, VaultEnvelope envelope)
    {
        if (!SafeItemId.IsMatch(envelope.ItemId))
            throw new ArgumentException($"条目 id '{envelope.ItemId}' 不是安全的文件名。", nameof(envelope));
        return Path.Combine(directory, $"{envelope.ItemId}.r{envelope.Revision}.item.json");
    }

    public static string SaveEnvelope(string directory, VaultEnvelope envelope)
    {
        Directory.CreateDirectory(directory);
        var path = ItemPath(directory, envelope);
        File.WriteAllText(path, envelope.ToJson());
        return path;
    }

    public static VaultEnvelope LoadEnvelope(string path) => VaultEnvelope.FromJson(File.ReadAllText(path));

    public static IReadOnlyList<string> ListEnvelopes(string directory) =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.item.json").OrderBy(p => p, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

    /// <summary>
    /// Deletes the local encrypted cache. Refuses unless the caller passes the second confirmation:
    /// signing out keeps the cache, and clearing it is its own decision.
    /// </summary>
    public static void Purge(string directory, bool userConfirmed)
    {
        if (!userConfirmed)
            throw new InvalidOperationException("清除本机加密缓存需要单独确认；退出账号不会删掉它。");
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}

public sealed record VaultMergeResult(IReadOnlyList<VaultEnvelope> Envelopes, bool HasConflict);

/// <summary>
/// Two devices editing the same session is normal, and picking a winner silently is how data
/// disappears. Both versions are kept and the conflict is surfaced; the user chooses.
/// </summary>
public static class VaultConflictResolver
{
    public static VaultMergeResult Merge(VaultEnvelope? local, VaultEnvelope? remote)
    {
        if (local is null && remote is null) return new VaultMergeResult(Array.Empty<VaultEnvelope>(), false);
        if (local is null) return new VaultMergeResult(new[] { remote! }, false);
        if (remote is null) return new VaultMergeResult(new[] { local }, false);

        var same = local.Revision == remote.Revision
                   && local.Nonce == remote.Nonce
                   && local.Tag == remote.Tag
                   && local.Ciphertext == remote.Ciphertext;

        return same
            ? new VaultMergeResult(new[] { local }, false)
            : new VaultMergeResult(new[] { local, remote }, true);
    }
}
