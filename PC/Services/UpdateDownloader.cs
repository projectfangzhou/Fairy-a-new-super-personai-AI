using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services;

public sealed record UpdateDownloadProgress(long Bytes, long? Total);

public sealed record UpdateDownloadOutcome(bool Ok, string? Path, string ErrorCode, string Message);

/// <summary>
/// Downloads one update artifact and verifies it against the SHA-256 from a signed manifest.
/// The URL comes from the manifest but is never trusted on its own: redirects are followed
/// manually, every hop must be a public HTTPS URL, and the bytes are only moved into place
/// after the hash matches. A redirect cannot substitute content because the hash is pinned
/// by the manifest signature; refusing non-HTTPS hops keeps a leaked URL from downgrading.
/// </summary>
public static class UpdateDownloader
{
    public const long DefaultMaxBytes = 512L * 1024 * 1024;
    public const int MaxRedirects = 5;
    /// <summary>How long the server may take to send response headers (per hop). A stalled proxy
    /// or network must fail visibly instead of leaving the update "downloading" for half an hour.</summary>
    public static readonly TimeSpan ResponseHeadersTimeout = TimeSpan.FromSeconds(60);
    private const int BufferSize = 80 * 1024;

    public static async Task<UpdateDownloadOutcome> DownloadAsync(
        HttpClient http,
        Uri url,
        string expectedSha256,
        string targetPath,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        long maxBytes = DefaultMaxBytes,
        TimeSpan? responseHeadersTimeout = null)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (!Regex.IsMatch(expectedSha256, @"\A[a-f0-9]{64}\z"))
            return new(false, null, "bad-hash", "清单中的 SHA-256 格式无效。");

        string? partial = null;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if (string.IsNullOrEmpty(directory)) return new(false, null, "bad-target", "更新保存目录无效。");
            Directory.CreateDirectory(directory);
            partial = targetPath + ".part-" + Guid.NewGuid().ToString("N");

            Uri current = url;
            try { current = SignedUpdateManifest.SafeUrl(url.AbsoluteUri); }
            catch (Exception) { return new(false, null, "unsafe-url", "下载地址不是允许的公网 HTTPS 地址。"); }

            HttpResponseMessage? response = null;
            try
            {
                for (var hops = 0; ; hops++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, current);
                    request.Headers.Accept.ParseAdd("application/octet-stream");
                    using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    headerTimeout.CancelAfter(responseHeadersTimeout ?? ResponseHeadersTimeout);
                    try
                    {
                        response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        return new(false, null, "timeout", "下载服务器长时间没有响应，已停止等待。");
                    }

                    if (IsRedirect(response.StatusCode))
                    {
                        var location = response.Headers.Location;
                        response.Dispose();
                        response = null;
                        if (location is null) return new(false, null, "bad-redirect", "下载服务器返回了缺少地址的重定向。");
                        if (hops >= MaxRedirects) return new(false, null, "redirect-limit", "下载重定向次数过多。");
                        Uri next;
                        try { next = location.IsAbsoluteUri ? location : new Uri(current, location); }
                        catch (Exception) { return new(false, null, "bad-redirect", "下载重定向地址无效。"); }
                        try { current = SignedUpdateManifest.SafeUrl(next.AbsoluteUri); }
                        catch (Exception) { return new(false, null, "unsafe-redirect", "下载被重定向到了非 HTTPS 或非公网地址。"); }
                        continue;
                    }

                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        var code = (int)response.StatusCode;
                        return new(false, null, "http-" + code, $"下载服务器返回 HTTP {code}。");
                    }

                    var declared = response.Content.Headers.ContentLength;
                    if (declared is > 0 && declared > maxBytes)
                        return new(false, null, "too-large", "更新文件超过允许的大小。");

                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                    await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[BufferSize];
                        long bytes = 0;
                        int read;
                        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            bytes += read;
                            if (bytes > maxBytes) return new(false, null, "too-large", "更新文件超过允许的大小。");
                            hash.AppendData(buffer, 0, read);
                            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            progress?.Report(new(bytes, declared is > 0 ? declared : null));
                        }
                        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                        file.Flush(true);
                    }

                    var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                    if (!string.Equals(actual, expectedSha256, StringComparison.Ordinal))
                        return new(false, null, "hash-mismatch", "下载文件的 SHA-256 与签名清单不一致，已丢弃。");

                    File.Move(partial, targetPath, true);
                    partial = null;
                    progress?.Report(new(new FileInfo(targetPath).Length, new FileInfo(targetPath).Length));
                    return new(true, targetPath, "", "更新已下载并通过 SHA-256 校验。");
                }
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (HttpRequestException) { return new(false, null, "network", "下载更新时网络不可用。"); }
        catch (UnauthorizedAccessException) { return new(false, null, "io", "没有权限写入更新目录。"); }
        catch (IOException) { return new(false, null, "io", "写入更新文件时出错（磁盘空间或占用）。"); }
        catch (Exception) { return new(false, null, "error", "下载更新时发生错误。"); }
        finally
        {
            if (partial is not null)
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch (Exception) { }
            }
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
        or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>SHA-256 of a staged file, compared without keeping the whole file in memory.</summary>
    public static bool FileMatchesSha256(string path, string expectedSha256)
    {
        try
        {
            if (!Regex.IsMatch(expectedSha256, @"\A[a-f0-9]{64}\z")) return false;
            using var stream = File.OpenRead(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferSize];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) hash.AppendData(buffer, 0, read);
            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            return string.Equals(actual, expectedSha256, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
