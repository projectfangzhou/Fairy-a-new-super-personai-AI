using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace FairyAI_Android.Services;

public sealed record UpdateDownloadProgress(long BytesReceived, long? TotalBytes);

public sealed record UpdateDownloadOutcome(string Path, long Bytes, bool Reused);

public sealed class UpdateDownloadException : Exception
{
    public UpdateDownloadException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Downloads a verified update APK. Everything here is plain BCL so the same code runs in the
/// net8.0 test project: HTTPS only, redirects followed by hand (every hop re-validated), streamed
/// to a temporary file while hashing, size-capped, and only renamed into place after the SHA-256
/// matches. Android installation (FileProvider / Intent) deliberately lives outside this file.
/// </summary>
public sealed class UpdateDownloader : IDisposable
{
    public const long MaxApkBytes = 300L * 1024 * 1024;
    public const int MaxRedirects = 5;

    /// <summary>Per-hop limit for the server to send response headers; a stalled proxy must fail visibly.</summary>
    public static readonly TimeSpan ResponseHeadersTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Longest silence tolerated while reading the body; a stalled connection must not hang forever.</summary>
    public static readonly TimeSpan ReadIdleTimeout = TimeSpan.FromSeconds(60);

    private const int BufferSize = 64 * 1024;
    private const long ProgressStep = 256 * 1024;

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly long _maxBytes;
    private readonly TimeSpan _responseHeadersTimeout;
    private readonly TimeSpan _readIdleTimeout;

    public UpdateDownloader(HttpMessageHandler? handler = null, long maxBytes = MaxApkBytes,
        TimeSpan? responseHeadersTimeout = null, TimeSpan? readIdleTimeout = null)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _maxBytes = maxBytes;
        _responseHeadersTimeout = responseHeadersTimeout ?? ResponseHeadersTimeout;
        _readIdleTimeout = readIdleTimeout ?? ReadIdleTimeout;
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        })
        { Timeout = Timeout.InfiniteTimeSpan };
        _ownsHttpClient = true;
    }

    internal UpdateDownloader(HttpClient httpClient, long maxBytes,
        TimeSpan? responseHeadersTimeout = null, TimeSpan? readIdleTimeout = null)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _http = httpClient;
        _maxBytes = maxBytes;
        _responseHeadersTimeout = responseHeadersTimeout ?? ResponseHeadersTimeout;
        _readIdleTimeout = readIdleTimeout ?? ReadIdleTimeout;
        _ownsHttpClient = false;
    }

    public static string StagingDirectory(string appDataDirectory) => Path.Combine(appDataDirectory, "updates");

    /// <summary>
    /// Where a verified APK for <paramref name="version"/> with <paramref name="sha256"/> is staged.
    /// The name carries the digest prefix so two manifests can never share a file, and the full
    /// digest is still re-checked before any reuse.
    /// </summary>
    public static string StagedPath(string appDataDirectory, string version, string sha256)
    {
        if (string.IsNullOrEmpty(sha256) || !Regex.IsMatch(sha256, @"\A[a-f0-9]{64}\z"))
            throw new ArgumentException("A lowercase SHA-256 digest is required.", nameof(sha256));
        return Path.Combine(StagingDirectory(appDataDirectory),
            "FairyAI-Android-" + SafeVersion(version) + "-" + sha256[..16] + ".apk");
    }

    private static string SafeVersion(string version)
    {
        var safe = new string(version.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
        return safe.Length == 0 ? "update" : safe;
    }

    /// <summary>True only when the staged file exists, fits the size cap and hashes to the manifest digest.</summary>
    public static async Task<bool> HasValidFileAsync(string path, string sha256, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(path) || !Regex.IsMatch(sha256, @"\A[a-f0-9]{64}\z")) return false;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxApkBytes) return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var actual = await HashStreamAsync(stream, cancellationToken).ConfigureAwait(false);
            return string.Equals(actual, sha256, StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static async Task<string> HashStreamAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
            hash.AppendData(buffer, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// Downloads and verifies the APK. A previously staged file that already matches the digest is
    /// reused without touching the network. On any failure (bad hash, wrong size, cancellation,
    /// unsafe redirect, HTTP error) no ready file and no temporary file is left behind.
    /// </summary>
    public async Task<UpdateDownloadOutcome> DownloadAsync(string url, string version, string sha256, string directory,
        IProgress<UpdateDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(sha256) || !Regex.IsMatch(sha256, @"\A[a-f0-9]{64}\z"))
            throw new UpdateDownloadException("更新清单没有给出有效的 SHA-256 校验值，已停止下载。");

        // Validate the URL before touching the filesystem or the network. (The manifest verifier
        // already applies SafeUrl to the signed release URL; this keeps the downloader safe alone.)
        Uri current;
        try { current = SignedUpdateManifest.SafeUrl(url); }
        catch (InvalidDataException ex)
        {
            throw new UpdateDownloadException("更新下载地址不安全：只允许不带凭据的公网 HTTPS 地址。", ex);
        }

        var finalPath = StagedPath(directory, version, sha256);
        var finalDirectory = Path.GetDirectoryName(finalPath)!;
        Directory.CreateDirectory(finalDirectory);

        if (await HasValidFileAsync(finalPath, sha256, cancellationToken).ConfigureAwait(false))
        {
            var length = new FileInfo(finalPath).Length;
            progress?.Report(new UpdateDownloadProgress(length, length));
            return new UpdateDownloadOutcome(finalPath, length, Reused: true);
        }

        // A damaged leftover must not survive next to a freshly verified file.
        try { if (File.Exists(finalPath)) File.Delete(finalPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var temporary = Path.Combine(finalDirectory,
            "." + Path.GetFileName(finalPath) + "." + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using var response = await SendFollowingRedirectsAsync(current, cancellationToken).ConfigureAwait(false);
            var total = response.Content.Headers.ContentLength;
            if (total > _maxBytes)
                throw new UpdateDownloadException($"安装包超过大小上限（{FormatLimit(_maxBytes)}），已停止下载。");

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[BufferSize];
            long received = 0;
            long reported = -1;
            void Report(bool force)
            {
                if (!force && received - reported < ProgressStep) return;
                reported = received;
                progress?.Report(new UpdateDownloadProgress(received, total));
            }

            Report(true);
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    while (true)
                    {
                        // Reset the idle timer before every read: data trickling in keeps the
                        // download alive, a silent connection fails with a readable error.
                        readTimeout.CancelAfter(_readIdleTimeout);
                        int read;
                        try
                        {
                            read = await source.ReadAsync(buffer.AsMemory(), readTimeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new UpdateDownloadException("下载超时：长时间没有收到数据，已停止。");
                        }
                        if (read == 0) break;
                        received += read;
                        if (received > _maxBytes)
                            throw new UpdateDownloadException($"安装包超过大小上限（{FormatLimit(_maxBytes)}），已停止下载。");
                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        Report(false);
                    }
                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                if (total is { } expectedLength && received != expectedLength)
                    throw new UpdateDownloadException("下载不完整：收到的字节数与服务器声明的大小不一致，已丢弃。");

                Report(true);
                var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actual, sha256, StringComparison.Ordinal))
                    throw new UpdateDownloadException("下载的安装包 SHA-256 与签名清单不一致，已丢弃，不会安装。");
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Same directory on the same volume: the rename is the commit point, so a reader never
            // sees a half-written file at the final path.
            File.Move(temporary, finalPath, overwrite: true);
            progress?.Report(new UpdateDownloadProgress(received, received));
            return new UpdateDownloadOutcome(finalPath, received, Reused: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (UpdateDownloadException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new UpdateDownloadException("下载更新失败：" + Describe(ex), ex);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<HttpResponseMessage> SendFollowingRedirectsAsync(Uri start, CancellationToken cancellationToken)
    {
        var current = start;
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            // The header wait is bounded per hop; the body read has its own idle timer below.
            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerTimeout.CancelAfter(_responseHeadersTimeout);
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new UpdateDownloadException("下载服务器长时间没有响应，已停止等待。");
            }

            if (!IsRedirect(response.StatusCode))
            {
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    var status = (int)response.StatusCode;
                    response.Dispose();
                    throw new UpdateDownloadException($"下载更新失败：服务器返回 HTTP {status}。");
                }
                return response;
            }

            var from = current;
            var location = response.Headers.Location;
            response.Dispose();
            if (location is null)
                throw new UpdateDownloadException("下载更新失败：服务器返回了没有目标地址的重定向。");
            if (redirects >= MaxRedirects)
                throw new UpdateDownloadException($"重定向次数过多（超过 {MaxRedirects} 次），已停止下载。");

            Uri next;
            try
            {
                var absolute = location.IsAbsoluteUri ? location.AbsoluteUri : new Uri(from, location).AbsoluteUri;
                next = SignedUpdateManifest.SafeUrl(absolute);
            }
            catch (InvalidDataException ex)
            {
                throw new UpdateDownloadException("更新下载重定向地址不安全：只允许不带凭据的公网 HTTPS 地址。", ex);
            }
            current = next;
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static string FormatLimit(long bytes) => bytes % (1024L * 1024) == 0
        ? $"{bytes / (1024L * 1024)} MB"
        : $"{bytes / 1024} KB";

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException => "网络请求失败，请检查网络后重试。",
        IOException => "网络中断或读写安装包文件失败。",
        OperationCanceledException => "下载超时或已取消。",
        _ => "请检查网络后重试。",
    };

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }
}
