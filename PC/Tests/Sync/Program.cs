using System.IO;
using System.Security.Cryptography;
using System.Text;
using MyAiAssistant.Services.Account;
using MyAiAssistant.Services.Sync;
using MyAiAssistant.Services.Vault;

namespace Sync.Tests;

/// <summary>
/// The end-to-end encrypted sync, checked against a real connector that writes real bytes.
///
/// The checks that matter are the ones a user would notice only after it was too late: a record
/// readable in the storage folder, a conflict that silently dropped one side, an offline run that
/// rolled the index back, an unverified account that uploaded anyway.
/// </summary>
internal static class Program
{
    private const string Password = "a vault password that is long enough";

    private static int _checks;

    private static int Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            SealedRecordsAreOpaque(root);
            CreateAndUnlock(root);
            EndToEndThroughTheVault(root);
            ConflictsKeepBothSides(root);
            OfflineRunsChangeNothing(root);
            UnverifiedAccountsSendNothing(root);
            NamespaceIsNotACheatCode(root);
            WebDavSpeaksTheRightMethods(root);
            ExportAndDeleteAreSeparate(root);

            Console.WriteLine($"All {_checks} sync checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ------------------------------------------------------------------ 1

    private static void SealedRecordsAreOpaque(string root)
    {
        var key = VaultCrypto.RandomBytes(VaultCrypto.KeyBytes);
        var plaintext = Encoding.UTF8.GetBytes("这是一次对话：帮我把窗口关掉。");
        var record = SyncEngine.Seal(key, "vault-1", "sessions/1.json", plaintext, "rev-1", DateTimeOffset.UtcNow);

        Check(record.Format == SyncEngine.RecordFormat, "the record carries the format tag");
        Check(!record.ToJson().Contains("窗口"), "the record JSON does not contain the plaintext");
        Check(record.Nonce.Length > 0 && record.Tag.Length > 0, "the record has a nonce and a tag");

        var opened = SyncEngine.Open(key, "vault-1", record);
        Check(Encoding.UTF8.GetString(opened) == Encoding.UTF8.GetString(plaintext), "the record opens back to the content");

        // A record moved onto another item must fail, not decrypt into the wrong slot.
        var moved = record with { Item = "sessions/2.json" };
        Check(Throws<CryptographicException>(() => SyncEngine.Open(key, "vault-1", moved)),
            "a record replay onto another item fails its tag");

        // A different vault's key must fail too.
        var otherKey = VaultCrypto.RandomBytes(VaultCrypto.KeyBytes);
        Check(Throws<CryptographicException>(() => SyncEngine.Open(otherKey, "vault-1", record)),
            "another vault's key cannot open this record");

        // An edited revision is a different associated data, so it fails.
        var edited = record with { Revision = "rev-2" };
        Check(Throws<CryptographicException>(() => SyncEngine.Open(key, "vault-1", edited)),
            "changing the revision breaks the tag");

        // And a foreign format is refused with an explanation, not a crash.
        var foreign = record with { Format = "someone.else.v1" };
        Check(Throws<InvalidDataException>(() => SyncEngine.Open(key, "vault-1", foreign)),
            "a foreign format is refused");
    }

    // ------------------------------------------------------------------ 2

    private static void CreateAndUnlock(string root)
    {
        var vault = VaultSession.Create(Password, out var recoveryKey, iterations: 120_000);
        var headerPath = Path.Combine(root, "vault.header.json");
        File.WriteAllText(headerPath, vault.Header.ToJson());

        var reopened = VaultHeader.FromJson(vault.Header.ToJson());
        var unlocked = VaultSession.Unlock(reopened, Password);
        Check(unlocked.Header.VaultId == vault.Header.VaultId, "the vault id survives save and unlock");

        var wrong = ThrowsVault(() => VaultSession.Unlock(reopened, "definitely not the password"));
        Check(wrong.Failure == VaultFailure.WrongKeyMaterial, "a wrong password is refused as wrong material");

        var byRecovery = VaultSession.Unlock(VaultHeader.FromJson(vault.Header.ToJson()), recoveryKey);
        Check(byRecovery.Header.VaultId == vault.Header.VaultId, "the recovery key unlocks the same vault");
    }

    // ------------------------------------------------------------------ 3

    private static void EndToEndThroughTheVault(string root)
    {
        var storageDir = Path.Combine(root, "drive");
        var cloud = new LocalFolderConnector(storageDir);
        var cache = Path.Combine(root, "cache-a");
        var vault = VaultSession.Create(Password, out _, iterations: 120_000);

        var deviceA = new VaultSyncService(vault, cloud, cache, () => true, FixedClock());
        deviceA.WriteLocal("sessions/chat-1.json", Bytes("聊天记录：第一版"));
        deviceA.WriteLocal("settings/appearance.json", Bytes("{\"theme\":\"Paper\"}"));

        var first = deviceA.RunAsync().GetAwaiter().GetResult();
        Check(first.Count(SyncOutcome.Uploaded) == 2, "both new items are uploaded on the first run");

        var stored = File.ReadAllText(Path.Combine(storageDir, "fairyai",
            SyncEngine.PathFor("default", "sessions/chat-1.json").Replace('/', Path.DirectorySeparatorChar)));
        Check(!stored.Contains("聊天记录"), "the bytes in the user's storage are not the plaintext");
        Check(stored.Contains(SyncEngine.RecordFormat), "the stored file says what format it is");
        Check(!stored.Contains("master"), "no key material is written next to the record");

        // A second device with the same vault pulls both.
        var cacheB = Path.Combine(root, "cache-b");
        var deviceB = new VaultSyncService(VaultSession.Unlock(VaultHeader.FromJson(vault.Header.ToJson()), Password),
            cloud, cacheB, () => true, FixedClock());
        var pulled = deviceB.RunAsync().GetAwaiter().GetResult();
        Check(pulled.Count(SyncOutcome.Downloaded) == 2, "the second device downloads what the first uploaded");

        var landed = deviceB.ReadLocalItem("sessions/chat-1.json");
        Check(landed is not null && Encoding.UTF8.GetString(landed.Plaintext) == "聊天记录：第一版",
            "the pulled content decrypts on the second device");

        // The local cache is sealed too.
        var cacheFile = Directory.GetFiles(Path.Combine(cacheB, "records"), "*.fairy", SearchOption.AllDirectories).First();
        Check(!File.ReadAllText(cacheFile).Contains("聊天记录"), "the local cache is encrypted, not plaintext");
    }

    // ------------------------------------------------------------------ 4

    private static void ConflictsKeepBothSides(string root)
    {
        var storageDir = Path.Combine(root, "drive-conflict");
        var cloud = new LocalFolderConnector(storageDir);
        var vault = VaultSession.Create(Password, out _, iterations: 120_000);

        var a = new VaultSyncService(vault, cloud, Path.Combine(root, "c-a"), () => true, FixedClock());
        a.WriteLocal("notes/1.md", Bytes("原始内容"));
        a.RunAsync().GetAwaiter().GetResult();

        var b = new VaultSyncService(VaultSession.Unlock(VaultHeader.FromJson(vault.Header.ToJson()), Password),
            cloud, Path.Combine(root, "c-b"), () => true, FixedClock());
        b.RunAsync().GetAwaiter().GetResult();

        // Both edit the same note in incompatible ways.
        a.WriteLocal("notes/1.md", Bytes("A 的版本"));
        b.WriteLocal("notes/1.md", Bytes("B 的版本"));

        var fromA = a.RunAsync().GetAwaiter().GetResult();
        Check(fromA.Count(SyncOutcome.Uploaded) == 1, "A uploads its edit");

        var fromB = b.RunAsync().GetAwaiter().GetResult();
        Check(fromB.Count(SyncOutcome.Conflict) == 1, "B's differing edit is a conflict, not an overwrite");
        Check(fromB.Conflicts.Count == 1, "the conflict is reported with both revisions");

        var conflict = fromB.Conflicts[0];
        Check(conflict.LocalRevision != conflict.RemoteRevision, "the two revisions differ");
        Check(conflict.PreservedAs.Contains(".conflict-"), "the other side is preserved under its own name");

        var preserved = cloud.ReadAsync(conflict.PreservedAs).GetAwaiter().GetResult();
        Check(preserved is not null, "the preserved copy really exists in the storage");

        var bStill = b.ReadLocalItem("notes/1.md");
        Check(bStill is not null && Encoding.UTF8.GetString(bStill.Plaintext) == "B 的版本",
            "the conflict leaves B's local content untouched");

        // A's content did not vanish either: it is the preserved copy.
        var record = SyncEngine.StoredRecord.FromJson(Encoding.UTF8.GetString(preserved!))!;
        Check(Encoding.UTF8.GetString(SyncEngine.Open(vault.MasterKey, vault.Header.VaultId, record)) == "A 的版本",
            "the preserved copy is A's version, decryptable with the vault key");
    }

    // ------------------------------------------------------------------ 5

    private static void OfflineRunsChangeNothing(string root)
    {
        var cache = Path.Combine(root, "c-offline");
        var vault = VaultSession.Create(Password, out _, iterations: 120_000);
        var service = new VaultSyncService(vault, new BrokenConnector(), cache, () => true, FixedClock());

        service.WriteLocal("notes/keep.md", Bytes("这段内容不能因为离线就消失"));
        var report = service.RunAsync().GetAwaiter().GetResult();
        Check(report.Count(SyncOutcome.StorageUnavailable) == 1, "a broken storage is reported per item");
        Check(report.Items[0].Message.Contains("本地内容"), "the message promises local content is kept");
        Check(report.HasProblems, "an unavailable storage marks the run as having problems");
        Check(report.Summarize().Contains("存储不可用 1") && report.Summarize().Contains("本地内容"),
            "the summary names the unavailable count and keeps the concrete reason");

        var still = service.ReadLocalItem("notes/keep.md");
        Check(still is not null && Encoding.UTF8.GetString(still.Plaintext) == "这段内容不能因为离线就消失",
            "the local content is still there after a failed run");

        Check(service.LoadIndex().Entries.Count == 0, "a failed run does not write an index");
    }

    // ------------------------------------------------------------------ 6

    private static void UnverifiedAccountsSendNothing(string root)
    {
        var storageDir = Path.Combine(root, "drive-unverified");
        var cloud = new LocalFolderConnector(storageDir);
        var vault = VaultSession.Create(Password, out _, iterations: 120_000);
        var service = new VaultSyncService(vault, cloud, Path.Combine(root, "c-unverified"),
            () => false, FixedClock());

        service.WriteLocal("sessions/1.json", Bytes("不该上传的内容"));
        var report = service.RunAsync().GetAwaiter().GetResult();

        Check(report.Count(SyncOutcome.Blocked) == 1, "an unverified account's items are blocked");
        Check(report.Items[0].Message.Contains("验证"), "the block explains the verification gate");
        Check(report.HasProblems && report.Summarize().Contains("未执行 1") && report.Summarize().Contains("验证"),
            "a blocked run is flagged and its summary explains the verification gate");
        Check(!Directory.Exists(Path.Combine(storageDir, "fairyai")), "nothing was written to the storage at all");
    }

    // ------------------------------------------------------------------ 7

    private static void NamespaceIsNotACheatCode(string root)
    {
        var storageDir = Path.Combine(root, "drive-ns");
        var cloud = new LocalFolderConnector(storageDir);

        Check(Throws<ArgumentException>(() => cloud.WriteAsync("../outside.txt", Bytes("x")).GetAwaiter().GetResult()),
            "a path climbing out of the namespace is refused");
        Check(Throws<ArgumentException>(() => cloud.WriteAsync("C:/Windows/evil.txt", Bytes("x")).GetAwaiter().GetResult()),
            "an absolute path is refused");
        Check(Throws<ArgumentException>(() => cloud.WriteAsync("ok/../../../x", Bytes("x")).GetAwaiter().GetResult()),
            "a nested climb is refused");

        Check(!SyncNamespace.IsSafeRelativePath("a/../../b"), "the predicate agrees that a climb is unsafe");
        Check(SyncNamespace.IsSafeRelativePath("sessions/2026/chat.json"), "a normal nested path is safe");

        // The folder it does use is exactly one level under the root.
        cloud.WriteAsync("a.txt", Bytes("hello")).GetAwaiter().GetResult();
        Check(File.Exists(Path.Combine(storageDir, "fairyai", "a.txt")), "files land under the fairyai folder");
        Check(!File.Exists(Path.Combine(storageDir, "a.txt")), "files never land at the root of the user's folder");

        // Listing only ever returns what is inside the namespace.
        File.WriteAllText(Path.Combine(storageDir, "unrelated.txt"), "someone else's file");
        var listed = cloud.ListAsync().GetAwaiter().GetResult();
        Check(listed.Count == 1 && listed[0] == "a.txt", "listing sees only the app namespace");
    }

    // ------------------------------------------------------------------ 8

    private static void WebDavSpeaksTheRightMethods(string root)
    {
        var handler = new RecordingHandler();
        var dav = new WebDavConnector("https://cloud.example/remote.php/dav/files/ada", "ada", "app-password",
            new HttpClient(handler));

        var probe = dav.ProbeAsync().GetAwaiter().GetResult();
        Check(probe.Reachable, "a 404 for the not-yet-created folder still means reachable");
        Check(probe.QuotaBytes is null, "WebDAV does not pretend to know the quota");
        Check(handler.Methods.Contains("PROPFIND"), "the probe uses PROPFIND");

        handler.Methods.Clear();
        dav.WriteAsync("records/default/ab/x.fairy", Bytes("sealed")).GetAwaiter().GetResult();
        Check(handler.Methods.Contains("PUT"), "writing uses PUT");
        Check(handler.RejectedPuts == 0, "a strict server never rejects a PUT for a missing parent collection");
        Check(handler.Methods.Count(m => m == "MKCOL") == 4,
            "writing creates fairyai, records, the space and the hash shard before the PUT");
        Check(handler.LastUri!.ToString().EndsWith("/fairyai/records/default/ab/x.fairy", StringComparison.Ordinal),
            "writing stays under the fairyai folder");
        Check(handler.LastAuthorization is not null && handler.LastAuthorization.StartsWith("Basic ", StringComparison.Ordinal),
            "credentials travel as basic auth, still over https");

        Check(dav.ReadAsync("records/default/ab/missing.fairy").GetAwaiter().GetResult() is null,
            "a 404 reads as 'no such object', not as an error");

        var listed = dav.ListAsync().GetAwaiter().GetResult();
        Check(handler.Methods.Contains("PROPFIND"), "listing uses PROPFIND");
        _ = listed;

        // A plain-http address is accepted by the connector (a LAN NAS may be http), but the
        // settings guard is what refuses it for a password.
        Check(!AccountSettings.TransportIsSafe("http://nas.lan/dav"), "http to a remote host is refused for credentials");
        Check(AccountSettings.TransportIsSafe("http://127.0.0.1:8080/dav"), "http to loopback is allowed");
    }

    // ------------------------------------------------------------------ 9

    private static void ExportAndDeleteAreSeparate(string root)
    {
        var storageDir = Path.Combine(root, "drive-export");
        var cloud = new LocalFolderConnector(storageDir);
        var vault = VaultSession.Create(Password, out _, iterations: 120_000);
        var service = new VaultSyncService(vault, cloud, Path.Combine(root, "c-export"), () => true, FixedClock());

        service.WriteLocal("notes/a.md", Bytes("导出内容 A"));
        service.WriteLocal("notes/b.md", Bytes("导出内容 B"));
        service.RunAsync().GetAwaiter().GetResult();

        var exportDir = Path.Combine(root, "export");
        var written = service.ExportDecrypted(exportDir);
        Check(written.Count == 2, "both items are exported");
        Check(File.ReadAllText(Path.Combine(exportDir, "notes", "a.md")) == "导出内容 A",
            "exported files are plaintext and keep their paths");

        var deleted = service.DeleteRemoteVaultAsync().GetAwaiter().GetResult();
        Check(deleted == 2, "deleting the vault removes exactly this space's records");
        Check(cloud.ReadAsync(SyncEngine.PathFor("default", "notes/a.md")).GetAwaiter().GetResult() is null,
            "the records are gone from the storage");

        var localLeft = service.ReadLocal();
        Check(localLeft.Count == 2, "deleting the remote vault does not delete the local cache");

        var cleared = service.ClearLocalCache();
        Check(cleared == 2 && service.ReadLocal().Count == 0, "clearing the cache is a separate, explicit action");
    }

    // ------------------------------------------------------------------ helpers

    private static Func<DateTimeOffset> FixedClock()
    {
        var now = new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
        return () => now;
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private sealed class BrokenConnector : IStorageConnector
    {
        public string DisplayName => "坏掉的存储";

        public Task WriteAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default) =>
            throw new IOException("网络不通");

        public Task<byte[]?> ReadAsync(string relativePath, CancellationToken cancellationToken = default) =>
            throw new IOException("网络不通");

        public Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken = default) =>
            throw new IOException("网络不通");

        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default) =>
            throw new IOException("网络不通");

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
            throw new IOException("网络不通");

        public Task<StorageProbe> ProbeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(StorageProbe.Unreachable("网络不通"));
    }

    /// <summary>
    /// Answers like an RFC 4918 WebDAV server and records what it was asked. Unlike the old
    /// always-201 fake, PUT/MKCOL require the parent collection to exist — the case that broke
    /// real Nextcloud/Apache servers and that the previous tests could not see.
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HashSet<string> _collections = new(StringComparer.Ordinal)
        {
            "/remote.php/dav/files/ada/"
        };

        public List<string> Methods { get; } = new();

        public Uri? LastUri { get; private set; }

        public string? LastAuthorization { get; private set; }

        public int RejectedPuts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Methods.Add(request.Method.Method);
            LastUri = request.RequestUri;
            LastAuthorization = request.Headers.TryGetValues("Authorization", out var values)
                ? values.FirstOrDefault()
                : null;

            var path = request.RequestUri!.AbsolutePath;

            if (request.Method.Method == "PROPFIND")
            {
                if (!_collections.Contains(path))
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));

                var xml = "<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\">" +
                          "<d:response><d:href>/remote.php/dav/files/ada/fairyai/</d:href>" +
                          "<d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>" +
                          "<d:response><d:href>/remote.php/dav/files/ada/fairyai/records/default/ab/x.fairy</d:href>" +
                          "<d:propstat><d:prop><d:resourcetype/></d:prop></d:propstat></d:response>" +
                          "</d:multistatus>";
                var multi = new HttpResponseMessage((System.Net.HttpStatusCode)207)
                {
                    Content = new StringContent(xml, Encoding.UTF8, "application/xml")
                };
                return Task.FromResult(multi);
            }

            if (request.Method.Method == "MKCOL")
            {
                if (_collections.Contains(path))
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.MethodNotAllowed));
                if (!_collections.Contains(ParentOf(path)))
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict));
                _collections.Add(path);
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Created));
            }

            if (request.Method == HttpMethod.Put)
            {
                if (!_collections.Contains(ParentOf(path)))
                {
                    RejectedPuts++;
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict));
                }
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Created));
            }

            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));

            if (request.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Created));
        }

        private static string ParentOf(string collectionOrObjectPath)
        {
            var trimmed = collectionOrObjectPath.TrimEnd('/');
            var slash = trimmed.LastIndexOf('/');
            return slash < 0 ? "/" : trimmed[..(slash + 1)];
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static VaultException ThrowsVault(Action action)
    {
        try { action(); }
        catch (VaultException ex) { return ex; }
        throw new Exception("expected a VaultException");
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new Exception(name);
    }
}
