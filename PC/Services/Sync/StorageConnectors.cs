using System.IO;
using System.Net.Http;

namespace MyAiAssistant.Services.Sync;

/// <summary>
/// Where encrypted records go: the user's own storage, never ours. A connector only ever touches
/// the one directory the user pointed it at, and it can only see that directory's contents — there
/// is no "list my drive" call here, because scanning the user's other files is forbidden.
/// </summary>
public interface IStorageConnector
{
    /// <summary>Human name for the UI, e.g. "本地目录" or "WebDAV · Nextcloud".</summary>
    string DisplayName { get; }

    /// <summary>
    /// Writes one object under <c>fairyai/&lt;relativePath&gt;</c>. Creates the folder on demand.
    /// </summary>
    Task WriteAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>Reads one object. Null when it does not exist (a new vault, or a deleted record).</summary>
    Task<byte[]?> ReadAsync(string relativePath, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken = default);

    Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default);

    /// <summary>Every object this connector holds under the app's namespace, relative to it.</summary>
    Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>What the storage says about itself, in the UI's words. Never throws.</summary>
    Task<StorageProbe> ProbeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// What a connector can and cannot do, said plainly. <see cref="QuotaBytes"/> is null when the
/// storage cannot report one — a project rule, not an inconvenience: the checklist says never to
/// promise every drive reports the same thing.
/// </summary>
public sealed record StorageProbe(bool Reachable, long? QuotaBytes, long? FreeBytes, string Message)
{
    public static StorageProbe Unreachable(string why) => new(false, null, null, why);
}

/// <summary>
/// The app's namespace inside the user's storage. One fixed folder, so the engine can never read
/// or write a file the user did not put there for it.
/// </summary>
public static class SyncNamespace
{
    public const string Folder = "fairyai";

    /// <summary>Rejects anything that could climb out of the namespace.</summary>
    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Contains("..")) return false;
        if (path.StartsWith('/') || path.StartsWith('\\')) return false;
        if (path.Contains(':')) return false;
        if (path.Length > 512) return false;
        return path.Split('/', '\\').All(part => part.Length > 0 && part != ".");
    }

    public static string Absolute(string root, string relativePath) =>
        Path.Combine(root, Folder, relativePath.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
}

/// <summary>
/// A folder the user chose (typically one their own cloud client already syncs). The engine cannot
/// tell whether that client is running, so the probe says exactly that instead of claiming a
/// network check it did not perform.
/// </summary>
public sealed class LocalFolderConnector : IStorageConnector
{
    private readonly string _root;

    public LocalFolderConnector(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("没有选择目录", nameof(root));
        _root = Path.GetFullPath(root);
    }

    public string DisplayName => "本地目录";

    public string Root => _root;

    public Task WriteAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default)
    {
        Guard(relativePath);
        var target = SyncNamespace.Absolute(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        // Write beside the target and move it into place: a crash halfway through must not leave a
        // half file where the next sync will read it as the truth.
        var staging = target + ".partial";
        File.WriteAllBytes(staging, content);
        File.Move(staging, target, overwrite: true);
        return Task.CompletedTask;
    }

    public Task<byte[]?> ReadAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        Guard(relativePath);
        var target = SyncNamespace.Absolute(_root, relativePath);
        return Task.FromResult(File.Exists(target) ? File.ReadAllBytes(target) : null);
    }

    public Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        Guard(relativePath);
        return Task.FromResult(File.Exists(SyncNamespace.Absolute(_root, relativePath)));
    }

    public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        Guard(relativePath);
        var target = SyncNamespace.Absolute(_root, relativePath);
        if (File.Exists(target)) File.Delete(target);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine(_root, SyncNamespace.Folder);
        if (!Directory.Exists(folder))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult<IReadOnlyList<string>>(files);
    }

    public Task<StorageProbe> ProbeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(_root, SyncNamespace.Folder));
            var drive = new DriveInfo(Path.GetPathRoot(_root)!);
            return Task.FromResult(new StorageProbe(true, drive.TotalSize, drive.AvailableFreeSpace,
                "目录可写。容量取自这个磁盘，剩余空间由你自己的同步客户端决定。"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Task.FromResult(StorageProbe.Unreachable("目录不可写：" + ex.Message));
        }
    }

    private static void Guard(string relativePath)
    {
        if (!SyncNamespace.IsSafeRelativePath(relativePath))
            throw new ArgumentException("路径越出仙灵专用目录：" + relativePath, nameof(relativePath));
    }
}

/// <summary>
/// WebDAV, which is what Nextcloud, ownCloud and most NAS boxes speak. Only the standard methods
/// are used (GET/PUT/DELETE/PROPFIND/MKCOL), so it works against the vendor's own documented
/// interface rather than a private one.
/// </summary>
public sealed class WebDavConnector : IStorageConnector
{
    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _userName;
    private readonly string _password;

    public WebDavConnector(string baseUrl, string userName, string password, HttpClient? http = null)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
            throw new ArgumentException("WebDAV 地址不是合法 URL", nameof(baseUrl));
        _base = baseUri.ToString().EndsWith('/') ? baseUri : new Uri(baseUri + "/");
        _userName = userName;
        _password = password;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public string DisplayName => "WebDAV";

    private Uri ObjectUri(string relativePath) =>
        new(_base, SyncNamespace.Folder + "/" + relativePath.TrimStart('/'));

    private Uri FolderUri() => new(_base, SyncNamespace.Folder + "/");

    private Uri CollectionUri(string relativeFolder) =>
        new(_base, SyncNamespace.Folder + "/" + relativeFolder.Trim('/') + "/");

    private HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrEmpty(_userName))
        {
            var token = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes(_userName + ":" + _password));
            request.Headers.TryAddWithoutValidation("Authorization", "Basic " + token);
        }
        return request;
    }

    public async Task WriteAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default)
    {
        if (!SyncNamespace.IsSafeRelativePath(relativePath))
            throw new ArgumentException("路径越出仙灵专用目录", nameof(relativePath));

        await EnsureFolderAsync(cancellationToken).ConfigureAwait(false);

        // RFC 4918 servers (Nextcloud, Apache mod_dav) reject a PUT whose parent collection does not
        // exist with 409. The connector used to create only fairyai/ and then PUT
        // records/<space>/<xx>/<hash>.fairy, which failed against every strict server. Create each
        // parent collection in order; the operation is idempotent (405 means it already exists).
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var parent = "";
        for (var i = 0; i < segments.Length - 1; i++)
        {
            parent = parent.Length == 0 ? segments[i] : parent + "/" + segments[i];
            await EnsureCollectionAsync(CollectionUri(parent), cancellationToken).ConfigureAwait(false);
        }

        using var request = Request(HttpMethod.Put, ObjectUri(relativePath));
        request.Content = new ByteArrayContent(content);
        request.Content.Headers.ContentType = new("application/octet-stream");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException("WebDAV 写入失败：HTTP " + (int)response.StatusCode);
    }

    public async Task<byte[]?> ReadAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        if (!SyncNamespace.IsSafeRelativePath(relativePath))
            throw new ArgumentException("路径越出仙灵专用目录", nameof(relativePath));

        using var request = Request(HttpMethod.Get, ObjectUri(relativePath));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new IOException("WebDAV 读取失败：HTTP " + (int)response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        using var request = Request(HttpMethod.Head, ObjectUri(relativePath));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
        if (!response.IsSuccessStatusCode)
            throw new IOException("WebDAV 探测失败：HTTP " + (int)response.StatusCode);
        return true;
    }

    public async Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        if (!SyncNamespace.IsSafeRelativePath(relativePath))
            throw new ArgumentException("路径越出仙灵专用目录", nameof(relativePath));

        using var request = Request(HttpMethod.Delete, ObjectUri(relativePath));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound && !response.IsSuccessStatusCode)
            throw new IOException("WebDAV 删除失败：HTTP " + (int)response.StatusCode);
    }

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        var request = Request(new HttpMethod("PROPFIND"), FolderUri());
        request.Headers.TryAddWithoutValidation("Depth", "infinity");
        request.Content = new StringContent(
            "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>",
            System.Text.Encoding.UTF8, "application/xml");

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return Array.Empty<string>();
        if (!response.IsSuccessStatusCode)
            throw new IOException("WebDAV 列目录失败：HTTP " + (int)response.StatusCode);

        var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var prefix = FolderUri().AbsolutePath;
        var results = new List<string>();

        foreach (var href in Hrefs(xml))
        {
            var path = Uri.UnescapeDataString(href);
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var relative = path[prefix.Length..].TrimEnd('/');
            if (relative.Length == 0) continue;
            if (relative.EndsWith("/", StringComparison.Ordinal)) continue;
            if (relative.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) continue;
            results.Add(relative);
        }

        return results.Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
    }

    public async Task<StorageProbe> ProbeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = Request(new HttpMethod("PROPFIND"), FolderUri());
            request.Headers.TryAddWithoutValidation("Depth", "0");
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new StorageProbe(true, null, null, "还没建过仙灵目录，第一次同步时会自动创建。");
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                || response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return StorageProbe.Unreachable("服务器拒绝了这个账号的访问（HTTP " + (int)response.StatusCode + "）。");
            if (!response.IsSuccessStatusCode)
                return StorageProbe.Unreachable("服务器回了 HTTP " + (int)response.StatusCode + "。");

            return new StorageProbe(true, null, null,
                "可以访问。WebDAV 通常不报告容量，空间以你的网盘账户为准。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return StorageProbe.Unreachable("连不上这个地址：" + ex.GetType().Name + "。");
        }
    }

    private Task EnsureFolderAsync(CancellationToken cancellationToken) =>
        EnsureCollectionAsync(FolderUri(), cancellationToken);

    /// <summary>Creates one collection if it does not exist yet. 405 means it is already there.</summary>
    private async Task EnsureCollectionAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var exists = Request(new HttpMethod("PROPFIND"), uri);
        exists.Headers.TryAddWithoutValidation("Depth", "0");
        using var response = await _http.SendAsync(exists, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return;

        using var create = Request(new HttpMethod("MKCOL"), uri);
        using var created = await _http.SendAsync(create, cancellationToken).ConfigureAwait(false);
        if (created.StatusCode != System.Net.HttpStatusCode.MethodNotAllowed && !created.IsSuccessStatusCode)
            throw new IOException("WebDAV 建目录失败：HTTP " + (int)created.StatusCode);
    }

    private static IEnumerable<string> Hrefs(string xml)
    {
        var index = 0;
        while (true)
        {
            var start = xml.IndexOf("<d:href>", index, StringComparison.OrdinalIgnoreCase);
            var startAlt = xml.IndexOf("<href>", index, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || (startAlt >= 0 && startAlt < start)) start = startAlt;
            if (start < 0) yield break;

            var open = xml.IndexOf('>', start);
            if (open < 0) yield break;
            var close = xml.IndexOf("</", open, StringComparison.OrdinalIgnoreCase);
            if (close < 0) yield break;

            yield return xml[(open + 1)..close].Trim();
            index = close + 2;
        }
    }
}
