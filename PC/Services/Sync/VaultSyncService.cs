using System.IO;
using System.Security.Cryptography;
using System.Text;
using MyAiAssistant.Services.Vault;

namespace MyAiAssistant.Services.Sync;

/// <summary>
/// The last mile between the vault's master key and <see cref="SyncEngine"/>: it knows where the
/// records live on this machine, how the index is sealed, and it refuses to do any of it for an
/// account that has not confirmed its address.
///
/// Everything the engine writes goes through this class, so "an unverified account never uploads"
/// is one condition in one file instead of a rule every call site has to remember.
/// </summary>
public sealed class VaultSyncService
{
    private readonly VaultSession _vault;
    private readonly IStorageConnector _storage;
    private readonly string _localRoot;
    private readonly Func<bool> _maySync;
    private readonly Func<DateTimeOffset> _clock;

    public VaultSyncService(VaultSession vault, IStorageConnector storage, string localRoot,
        Func<bool> maySync, Func<DateTimeOffset>? clock = null)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _localRoot = localRoot;
        _maySync = maySync ?? (() => false);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string Space { get; init; } = "default";

    /// <summary>
    /// The vault's sealing key, which is what makes the records unreadable to the storage provider.
    /// Taken from the unlock every time, so a vault that was locked mid-sync fails loudly instead of
    /// sealing with a zeroed key.
    /// </summary>
    private byte[] VaultKey => _vault.MasterKey;



    private string RecordsFolder => Path.Combine(_localRoot, "records", Space);

    private string IndexPath => Path.Combine(_localRoot, "sync-index-" + Space + ".dat");

    // ------------------------------------------------------------------ local side

    /// <summary>
    /// Writes an item locally, sealed, so the cache on this machine is encrypted too (the checklist
    /// says the local cache is encrypted; leaving it open would quietly undo that).
    /// </summary>
    public void WriteLocal(string itemPath, byte[] plaintext)
    {
        if (!SyncNamespace.IsSafeRelativePath(itemPath))
            throw new ArgumentException("条目路径不合法：" + itemPath, nameof(itemPath));

        WriteLocal(itemPath, plaintext, NewRevision(plaintext), _clock());
    }

    private void WriteLocal(string itemPath, byte[] plaintext, string revision, DateTimeOffset modified)
    {
        var record = SyncEngine.Seal(VaultKey, _vault.Header.VaultId, itemPath, plaintext,
            revision, modified);

        Directory.CreateDirectory(Path.GetDirectoryName(LocalFile(itemPath))!);
        var target = LocalFile(itemPath);
        var staging = target + ".partial";
        File.WriteAllText(staging, record.ToJson(), new UTF8Encoding(false));
        File.Move(staging, target, overwrite: true);
    }

    /// <summary>Every locally cached item, decrypted for the caller. A corrupt file is skipped, not fatal.</summary>
    public IReadOnlyList<LocalVersion> ReadLocal()
    {
        LastSkipped = null;
        var items = new List<LocalVersion>();
        if (!Directory.Exists(RecordsFolder)) return items;

        foreach (var file in Directory.GetFiles(RecordsFolder, "*.fairy", SearchOption.AllDirectories))
        {
            try
            {
                var record = System.Text.Json.JsonSerializer.Deserialize<SyncEngine.StoredRecord>(
                    File.ReadAllText(file, Encoding.UTF8));
                if (record is null) continue;
                var plaintext = SyncEngine.Open(VaultKey, _vault.Header.VaultId, record);
                items.Add(new LocalVersion(record.Item, record.Revision, record.Modified, plaintext));
            }
            catch (Exception ex) when (ex is IOException or CryptographicException
                                           or System.Text.Json.JsonException or InvalidDataException
                                           or FormatException)
            {
                // One broken cache file must not stop the rest of the user's data from syncing.
                LastSkipped ??= file;
            }
        }

        return items;
    }

    /// <summary>Set when the last <see cref="ReadLocal"/> had to skip a file, so the UI can say so.</summary>
    public string? LastSkipped { get; private set; }

    public LocalVersion? ReadLocalItem(string itemPath)
    {
        var file = LocalFile(itemPath);
        if (!File.Exists(file)) return null;

        var record = System.Text.Json.JsonSerializer.Deserialize<SyncEngine.StoredRecord>(
            File.ReadAllText(file, Encoding.UTF8));
        if (record is null) return null;
        var plaintext = SyncEngine.Open(VaultKey, _vault.Header.VaultId, record);
        return new LocalVersion(record.Item, record.Revision, record.Modified, plaintext);
    }

    // ------------------------------------------------------------------ index

    public SyncEngine.LocalIndex LoadIndex()
    {
        IndexError = null;
        if (!File.Exists(IndexPath)) return new SyncEngine.LocalIndex { Space = Space };

        try
        {
            var (nonce, tag, ciphertext) = VaultCrypto.Unpack(File.ReadAllBytes(IndexPath));
            var plaintext = VaultCrypto.Open(VaultKey, nonce, tag, ciphertext, IndexAad);
            var index = SyncEngine.LocalIndex.FromJson(Encoding.UTF8.GetString(plaintext));
            index.Space = Space;
            return index;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException
                                       or System.Text.Json.JsonException or InvalidDataException
                                       or FormatException)
        {
            // A broken index is not a reason to re-upload everything blindly: start from empty, so
            // the next run compares each side against "never synced" and keeps both on a conflict.
            IndexError = "同步索引读不出来（" + ex.GetType().Name + "），这次按「从未同步过」处理，冲突会保留双方。";
            return new SyncEngine.LocalIndex { Space = Space };
        }
    }

    public string? IndexError { get; private set; }

    public void SaveIndex(SyncEngine.LocalIndex index)
    {
        Directory.CreateDirectory(_localRoot);
        var plaintext = Encoding.UTF8.GetBytes(index.ToJson());
        var ciphertext = VaultCrypto.Seal(VaultKey, plaintext, IndexAad, out var nonce, out var tag);
        File.WriteAllBytes(IndexPath, VaultCrypto.Pack(nonce, tag, ciphertext));
    }

    private byte[] IndexAad => Encoding.UTF8.GetBytes("index|" + Space);

    // ------------------------------------------------------------------ sync

    /// <summary>
    /// Runs one sync. When the account has not confirmed its address, nothing is sent and the
    /// report says why, item by item — a greyed button is not an explanation.
    /// </summary>
    public async Task<SyncRunReport> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!_maySync())
        {
            var local = ReadLocal();
            return new SyncRunReport(
                local.Select(item => new SyncItemResult(item.Path, SyncOutcome.Blocked,
                    "账号未登录、登录已过期或邮箱未验证，这次没有向你的存储发送任何内容。")).ToArray(),
                Array.Empty<SyncConflict>());
        }

        var index = LoadIndex();
        var engine = new SyncEngine(_storage, _clock);

        // A pull has to land in this machine's encrypted cache before the caller sees it, so the
        // engine is told where to put it. The path is carried on the engine's callback per item.
        var report = await engine.RunAsync(Space, ReadLocal(), index, VaultKey,
            _vault.Header.VaultId, _storage, cancellationToken, PullSink).ConfigureAwait(false);

        // Only a run that actually reached the storage may rewrite the index: an offline run must
        // not erase the baseline that makes the next run's conflict detection correct.
        if (report.Items.Any(item => item.Outcome != SyncOutcome.StorageUnavailable))
            SaveIndex(index);

        return report;
    }

    /// <summary>Writes a decrypted record into the encrypted local cache, sealed with its own revision.</summary>
    private void PullSink(string itemPath, SyncEngine.StoredRecord record, byte[] plaintext)
    {
        var revision = string.IsNullOrEmpty(record.Revision) ? NewRevision(plaintext) : record.Revision;
        WriteLocal(itemPath, plaintext, revision, record.Modified);
    }

    // ------------------------------------------------------------------ export / delete

    /// <summary>
    /// Writes every locally cached item, decrypted, into a folder the user picked. This is the
    /// export the checklist requires: the content is theirs, so they can take it out in the clear.
    /// </summary>
    public IReadOnlyList<string> ExportDecrypted(string destination)
    {
        Directory.CreateDirectory(destination);
        var written = new List<string>();

        foreach (var item in ReadLocal())
        {
            var target = Path.Combine(destination, item.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, item.Plaintext);
            written.Add(target);
        }

        return written;
    }

    /// <summary>
    /// Deletes the user's encrypted records from their own storage. Irreversible, and deliberately
    /// separate from deleting the account: the caller must have asked twice.
    /// </summary>
    public async Task<int> DeleteRemoteVaultAsync(CancellationToken cancellationToken = default)
    {
        var paths = await _storage.ListAsync(cancellationToken).ConfigureAwait(false);
        var mine = paths.Where(path => path.StartsWith("records/" + Space + "/", StringComparison.Ordinal))
            .ToArray();

        foreach (var path in mine)
            await _storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);

        return mine.Length;
    }

    /// <summary>Clears the encrypted local cache. Separate from sign-out on purpose.</summary>
    public int ClearLocalCache()
    {
        if (!Directory.Exists(RecordsFolder)) return 0;
        var files = Directory.GetFiles(RecordsFolder, "*.fairy", SearchOption.AllDirectories);
        foreach (var file in files) File.Delete(file);
        if (File.Exists(IndexPath)) File.Delete(IndexPath);
        return files.Length;
    }

    private string LocalFile(string itemPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(itemPath))).ToLowerInvariant();
        return Path.Combine(RecordsFolder, hash[..2], hash + ".fairy");
    }

    /// <summary>
    /// A revision that identifies the content, not the moment. Two devices that make the same edit
    /// get the same revision, which is how the engine tells agreement from a conflict.
    /// </summary>
    private static string NewRevision(byte[] plaintext) =>
        Convert.ToHexString(SHA256.HashData(plaintext)).ToLowerInvariant()[..32];
}