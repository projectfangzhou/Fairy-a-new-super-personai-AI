using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MyAiAssistant.Services.Vault;

namespace MyAiAssistant.Services.Sync;

/// <summary>
/// What one side of a conflicted record looked like when the engine refused to overwrite it. Both
/// sides are kept: the project rule is "保留双方版本并显式呈现冲突；不静默覆盖".
/// </summary>
public sealed record SyncConflict(
    string ItemPath,
    string LocalRevision,
    string RemoteRevision,
    DateTimeOffset LocalModified,
    DateTimeOffset RemoteModified,
    /// <summary>Where the other side's copy was preserved, inside the app namespace.</summary>
    string PreservedAs)
{
    public string Describe() =>
        $"「{ItemPath}」两边都改过：本地 {LocalModified:yyyy-MM-dd HH:mm}（{Short(LocalRevision)}），" +
        $"存储上 {RemoteModified:yyyy-MM-dd HH:mm}（{Short(RemoteRevision)}）。两边都留着，副本在 {PreservedAs}。";

    private static string Short(string revision) => revision.Length > 8 ? revision[..8] : revision;
}

public enum SyncOutcome
{
    /// <summary>Nothing to do: both sides agree.</summary>
    InSync = 0,
    /// <summary>The local copy was newer and was uploaded.</summary>
    Uploaded,
    /// <summary>The stored copy was newer and was pulled into the local cache.</summary>
    Downloaded,
    /// <summary>Both sides changed. Neither was overwritten.</summary>
    Conflict,
    /// <summary>The storage could not be reached; local content is untouched.</summary>
    StorageUnavailable,
    /// <summary>The stored blob failed its integrity or authentication check.</summary>
    RemoteCorrupt,
    /// <summary>The account is not verified, so nothing was sent.</summary>
    Blocked
}

public sealed record SyncItemResult(string Path, SyncOutcome Outcome, string Message);

public sealed record SyncRunReport(IReadOnlyList<SyncItemResult> Items, IReadOnlyList<SyncConflict> Conflicts)
{
    public int Count(SyncOutcome outcome) => Items.Count(item => item.Outcome == outcome);

    /// <summary>True when at least one item did not reach a clean synced/conflict result.</summary>
    public bool HasProblems => Items.Any(item =>
        item.Outcome is SyncOutcome.Blocked or SyncOutcome.StorageUnavailable or SyncOutcome.RemoteCorrupt);

    public string Summarize()
    {
        if (Items.Count == 0) return "没有要同步的内容。";

        var parts = new List<string>
        {
            $"上传 {Count(SyncOutcome.Uploaded)}",
            $"下载 {Count(SyncOutcome.Downloaded)}",
            $"冲突 {Count(SyncOutcome.Conflict)}",
            $"未变 {Count(SyncOutcome.InSync)}"
        };
        var blocked = Count(SyncOutcome.Blocked);
        var unavailable = Count(SyncOutcome.StorageUnavailable);
        var corrupt = Count(SyncOutcome.RemoteCorrupt);
        if (blocked > 0) parts.Add($"未执行 {blocked}");
        if (unavailable > 0) parts.Add($"存储不可用 {unavailable}");
        if (corrupt > 0) parts.Add($"远端损坏 {corrupt}");

        var summary = "同步结束：" + string.Join("，", parts) + "。";
        // Counts alone hid every failure: the UI showed "上传 0，下载 0" with no reason. Always append
        // the concrete reason for each non-clean outcome so a blocked/unreachable sync is actionable.
        foreach (var outcome in new[] { SyncOutcome.Blocked, SyncOutcome.StorageUnavailable, SyncOutcome.RemoteCorrupt })
        {
            var first = Items.FirstOrDefault(item => item.Outcome == outcome);
            if (first is not null && !string.IsNullOrWhiteSpace(first.Message))
                summary += " " + first.Message;
        }

        return summary;
    }
}

/// <summary>
/// The heart of the user's-storage sync, and the only place a session's content is turned into
/// something that leaves this machine.
///
/// Three rules are enforced here rather than in the UI:
/// 1. Nothing leaves unsealed. The sealing key is the vault's master key, so neither Supabase nor
///    the storage provider ever holds anything that can decrypt a record.
/// 2. A newer version wins only when the other side did not move. If both moved, both are kept.
/// 3. A failed upload or a missing network changes nothing locally: a user who edited their notes
///    on a train must not come back to a rolled-back note.
/// </summary>
public sealed class SyncEngine
{
    /// <summary>Format tag written into every record, so a different tool can tell what it is.</summary>
    public const string RecordFormat = "fairyai.sync.v1";

    private readonly IStorageConnector _storage;
    private readonly Func<DateTimeOffset> _clock;

    public SyncEngine(IStorageConnector storage, Func<DateTimeOffset>? clock = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public IStorageConnector Storage => _storage;

    /// <summary>
    /// A record's relative path inside the app namespace. <paramref name="space"/> separates the
    /// user's independent spaces (a device group), so two groups sharing one drive cannot collide.
    /// </summary>
    public static string PathFor(string space, string itemPath)
    {
        if (!SyncNamespace.IsSafeRelativePath(itemPath))
            throw new ArgumentException("条目路径不合法：" + itemPath, nameof(itemPath));

        var safeSpace = new string((space ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (safeSpace.Length == 0) safeSpace = "default";

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(itemPath))).ToLowerInvariant();
        return $"records/{safeSpace}/{hash[..2]}/{hash}.fairy";
    }

    /// <summary>Where a preserved copy of a losing side goes, next to the record it belongs to.</summary>
    public static string ConflictPathFor(string recordPath, string side) =>
        recordPath[..^".fairy".Length] + ".conflict-" + side + ".fairy";

    // ------------------------------------------------------------------ the index

    /// <summary>
    /// The index of what has been synced, kept encrypted at rest on the local disk. It is the only
    /// thing that makes "both sides changed" decidable, so it is stored apart from the records.
    /// </summary>
    public sealed class LocalIndex
    {
        public int Version { get; set; } = 1;
        public string Space { get; set; } = "default";
        public Dictionary<string, Entry> Entries { get; set; } = new(StringComparer.Ordinal);

        public sealed class Entry
        {
            public string Revision { get; set; } = "";
            public DateTimeOffset Modified { get; set; }
            public string RecordPath { get; set; } = "";
        }

        public string ToJson() => JsonSerializer.Serialize(this);

        public static LocalIndex FromJson(string json) =>
            JsonSerializer.Deserialize<LocalIndex>(json) ?? new LocalIndex();
    }

    // ------------------------------------------------------------------ the sealed record

    /// <summary>The sealed shape that lands in the user's storage. No key material is inside it.</summary>
    public sealed record StoredRecord(
        string Format,
        string Item,
        string Revision,
        DateTimeOffset Modified,
        string Nonce,
        string Tag,
        string Ciphertext,
        string Sha256)
    {
        public string ToJson() => JsonSerializer.Serialize(this);

        public static StoredRecord? FromJson(string json) => JsonSerializer.Deserialize<StoredRecord>(json);
    }

    /// <summary>
    /// Seals one item. The associated data binds the ciphertext to this vault, this item and this
    /// revision: a record copied onto another item, or edited in place, fails to open instead of
    /// decrypting into the wrong slot.
    /// </summary>
    public static StoredRecord Seal(byte[] masterKey, string vaultId, string itemPath,
        byte[] plaintext, string revision, DateTimeOffset modified)
    {
        var aad = AssociatedData(vaultId, itemPath, revision);
        var ciphertext = VaultCrypto.Seal(masterKey, plaintext, aad, out var nonce, out var tag);

        var hash = Convert.ToHexString(SHA256.HashData(plaintext)).ToLowerInvariant();
        return new StoredRecord(RecordFormat, itemPath, revision, modified,
            Convert.ToBase64String(nonce), Convert.ToBase64String(tag),
            Convert.ToBase64String(ciphertext), hash);
    }

    /// <summary>
    /// Opens a record. Throws <see cref="CryptographicException"/> when the tag does not verify and
    /// <see cref="InvalidDataException"/> when the record is not one of ours or the hash disagrees.
    /// </summary>
    public static byte[] Open(byte[] masterKey, string vaultId, StoredRecord record)
    {
        if (record.Format != RecordFormat)
            throw new InvalidDataException("不是仙灵的同步记录（format=" + record.Format + "）");

        if (!SyncNamespace.IsSafeRelativePath(record.Item))
            throw new InvalidDataException("记录里的条目路径不合法");

        var aad = AssociatedData(vaultId, record.Item, record.Revision);
        var plaintext = VaultCrypto.Open(masterKey,
            Convert.FromBase64String(record.Nonce),
            Convert.FromBase64String(record.Tag),
            Convert.FromBase64String(record.Ciphertext),
            aad);

        var hash = Convert.ToHexString(SHA256.HashData(plaintext)).ToLowerInvariant();
        if (!string.Equals(hash, record.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("记录内容与自己的校验和不一致");

        return plaintext;
    }

    private static byte[] AssociatedData(string vaultId, string itemPath, string revision) =>
        Encoding.UTF8.GetBytes(vaultId + "|" + itemPath + "|" + revision);

    // ------------------------------------------------------------------ one item

    /// <summary>
    /// Reconciles one item and reports what happened. <paramref name="local"/> and
    /// <paramref name="remote"/> describe the two sides; either may be absent. A pull is handed to
    /// <paramref name="pullSink"/>, which owns where decrypted content lands (this machine's sealed
    /// cache), so the engine itself never writes the user's data anywhere.
    /// </summary>
    public async Task<SyncItemResult> ReconcileAsync(
        string space,
        string itemPath,
        LocalVersion? local,
        RemoteVersion? remote,
        LocalIndex.Entry? lastSynced,
        byte[] masterKey,
        string vaultId,
        Action<string, StoredRecord, byte[]>? pullSink,
        CancellationToken cancellationToken = default)
    {
        var recordPath = PathFor(space, itemPath);

        if (local is null && remote is null)
            return new SyncItemResult(itemPath, SyncOutcome.InSync, "两边都没有这个条目。");

        if (remote is null && local is not null)
            return await PushAsync(itemPath, recordPath, local, masterKey, vaultId, cancellationToken)
                .ConfigureAwait(false);

        if (local is null && remote is not null)
            return Pull(itemPath, remote, masterKey, vaultId, pullSink);

        // Both sides exist. Compare each side against what was last agreed, not against the other:
        // without that baseline, two independent edits look like a tie that cannot be broken.
        var localChanged = lastSynced is null || local!.Revision != lastSynced.Revision;
        var remoteChanged = lastSynced is null || remote!.Record.Revision != lastSynced.Revision;

        if (!localChanged && !remoteChanged)
            return new SyncItemResult(itemPath, SyncOutcome.InSync, "两边都没有改动。");

        if (localChanged && !remoteChanged)
            return await PushAsync(itemPath, recordPath, local!, masterKey, vaultId, cancellationToken)
                .ConfigureAwait(false);

        if (!localChanged && remoteChanged)
            return Pull(itemPath, remote!, masterKey, vaultId, pullSink);

        if (local!.Revision == remote!.Record.Revision)
        {
            // Same revision on both sides: the same edit arrived twice (another device synced it),
            // which is agreement, not a conflict.
            return new SyncItemResult(itemPath, SyncOutcome.InSync, "两边是同一次修改。");
        }

        // Both moved, differently. Keep both, and never touch the local plaintext.
        var preserved = ConflictPathFor(recordPath, "remote");
        try
        {
            await _storage.WriteAsync(preserved,
                Encoding.UTF8.GetBytes(remote.Record.ToJson()), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            return new SyncItemResult(itemPath, SyncOutcome.StorageUnavailable,
                "要保留冲突副本时存储不可用，本地内容没动：" + ex.Message);
        }

        var conflict = new SyncConflict(itemPath, local.Revision, remote.Record.Revision,
            local.Modified, remote.Record.Modified, preserved);
        return new SyncItemResult(itemPath, SyncOutcome.Conflict, conflict.Describe());
    }

    private async Task<SyncItemResult> PushAsync(string itemPath, string recordPath, LocalVersion local,
        byte[] masterKey, string vaultId, CancellationToken cancellationToken)
    {
        var record = Seal(masterKey, vaultId, itemPath, local.Plaintext, local.Revision, local.Modified);

        try
        {
            await _storage.WriteAsync(recordPath,
                Encoding.UTF8.GetBytes(record.ToJson()), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            // The local copy is untouched: the user keeps editing, and the next run retries.
            return new SyncItemResult(itemPath, SyncOutcome.StorageUnavailable,
                "上传失败，本地内容没动：" + ex.Message);
        }

        return new SyncItemResult(itemPath, SyncOutcome.Uploaded, "已上传（加密后写入）。");
    }

    private static SyncItemResult Pull(string itemPath, RemoteVersion remote, byte[] masterKey,
        string vaultId, Action<string, StoredRecord, byte[]>? pullSink)
    {
        try
        {
            var plaintext = Open(masterKey, vaultId, remote.Record);
            pullSink?.Invoke(itemPath, remote.Record, plaintext);
            return new SyncItemResult(itemPath, SyncOutcome.Downloaded, "已下载（在本机解密）。");
        }
        catch (CryptographicException)
        {
            return new SyncItemResult(itemPath, SyncOutcome.RemoteCorrupt,
                "存储上这条记录验签失败，没有覆盖本地内容。可能是别的保险库写的，或文件被改过。");
        }
        catch (InvalidDataException ex)
        {
            return new SyncItemResult(itemPath, SyncOutcome.RemoteCorrupt,
                "存储上这条记录不能用：" + ex.Message);
        }
    }

    // ------------------------------------------------------------------ full run

    /// <summary>
    /// Syncs a whole space. Local items come from the caller (it owns the data), remote items are
    /// read from the connector, and the index is the third party that makes conflicts decidable.
    /// </summary>
    public async Task<SyncRunReport> RunAsync(
        string space,
        IReadOnlyList<LocalVersion> localItems,
        LocalIndex index,
        byte[] masterKey,
        string vaultId,
        IStorageConnector? storage = null,
        CancellationToken cancellationToken = default,
        Action<string, StoredRecord, byte[]>? pullSink = null)
    {
        var connector = storage ?? _storage;
        var results = new List<SyncItemResult>();
        var conflicts = new List<SyncConflict>();

        IReadOnlyList<string> remotePaths;
        try
        {
            remotePaths = await connector.ListAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            return new SyncRunReport(
                localItems.Select(item => new SyncItemResult(item.Path, SyncOutcome.StorageUnavailable,
                    "存储不可用，本地内容保留：" + ex.Message)).ToArray(),
                Array.Empty<SyncConflict>());
        }

        var remote = new Dictionary<string, RemoteVersion>(StringComparer.Ordinal);
        var expectedPrefix = "records/" + SafeSpace(space) + "/";
        foreach (var path in remotePaths)
        {
            if (!path.StartsWith(expectedPrefix, StringComparison.Ordinal)) continue;
            if (path.Contains(".conflict-", StringComparison.Ordinal)) continue;

            try
            {
                var bytes = await connector.ReadAsync(path, cancellationToken).ConfigureAwait(false);
                if (bytes is null) continue;
                var record = StoredRecord.FromJson(Encoding.UTF8.GetString(bytes));
                if (record is null) continue;
                remote[record.Item] = new RemoteVersion(record);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException
                                           or JsonException or UnauthorizedAccessException)
            {
                results.Add(new SyncItemResult(path, SyncOutcome.RemoteCorrupt,
                    "存储上有一条记录读不出来：" + ex.Message));
            }
        }

        var all = new HashSet<string>(localItems.Select(item => item.Path), StringComparer.Ordinal);
        foreach (var path in remote.Keys) all.Add(path);

        foreach (var path in all.OrderBy(p => p, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var local = localItems.FirstOrDefault(item => item.Path == path);
            var stored = remote.TryGetValue(path, out var r) ? r : null;
            index.Entries.TryGetValue(path, out var lastSynced);

            var result = await ReconcileAsync(space, path, local, stored, lastSynced, masterKey, vaultId,
                pullSink, cancellationToken).ConfigureAwait(false);
            results.Add(result);

            switch (result.Outcome)
            {
                case SyncOutcome.Conflict:
                    conflicts.Add(new SyncConflict(path, local!.Revision, stored!.Record.Revision,
                        local.Modified, stored.Record.Modified,
                        ConflictPathFor(PathFor(space, path), "remote")));
                    break;

                case SyncOutcome.Uploaded:
                    index.Entries[path] = new LocalIndex.Entry
                    {
                        Revision = local!.Revision,
                        Modified = local.Modified,
                        RecordPath = PathFor(space, path)
                    };
                    break;

                case SyncOutcome.Downloaded:
                    index.Entries[path] = new LocalIndex.Entry
                    {
                        Revision = stored!.Record.Revision,
                        Modified = stored.Record.Modified,
                        RecordPath = PathFor(space, path)
                    };
                    break;

                case SyncOutcome.InSync:
                    // Same content on both sides: remember the revision so the next run can tell
                    // "unchanged" from "changed".
                    var revision = local?.Revision ?? stored!.Record.Revision;
                    index.Entries[path] = new LocalIndex.Entry
                    {
                        Revision = revision,
                        Modified = local?.Modified ?? stored!.Record.Modified,
                        RecordPath = PathFor(space, path)
                    };
                    break;
            }
        }

        return new SyncRunReport(results, conflicts);
    }

    private static string SafeSpace(string space) =>
        new string((space ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()) is { Length: > 0 } s
            ? s : "default";

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException;
}

/// <summary>One side's version of an item: the plaintext plus the identity used to compare it.</summary>
public sealed record LocalVersion(string Path, string Revision, DateTimeOffset Modified, byte[] Plaintext);

/// <summary>The other side's version, as it sits in the user's storage (still sealed).</summary>
public sealed class RemoteVersion
{
    public RemoteVersion(SyncEngine.StoredRecord record) => Record = record;

    public SyncEngine.StoredRecord Record { get; }
}