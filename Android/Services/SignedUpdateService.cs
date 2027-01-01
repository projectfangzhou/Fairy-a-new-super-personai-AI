using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FairyAI_Android.Services;

public sealed record UpdateFailure(string Version, string Message);

/// <summary>
/// Android's update checker/downloader. The trust anchor is <see cref="PinnedUpdateKey"/> compiled
/// into the build; updates.json (bundled in the APK, or overridden in AppData) only supplies the
/// manifest URL and the public key that must match the pinned one. Rollback state stays under AppData.
///
/// Checking is pure BCL and testable in the net8.0 test project. APK installation is NOT here:
/// Android does not allow silent installs, so <see cref="IUpdateInstaller"/> hands the verified file
/// to the system installer after the user confirms.
/// </summary>
public sealed class SignedUpdateService : IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private const string ConfigFileName = "updates.json";
    private const string StateFileName = "updates-state.json";
    private const string PrefsFileName = "updates-prefs.json";

    private readonly string _directory;
    private readonly string _currentVersion;
    private readonly string _trustedKey;
    private readonly Func<CancellationToken, Task<byte[]?>>? _bundledConfig;
    private readonly HttpClient _http;
    private readonly UpdateDownloader _downloader;
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly SemaphoreSlim _downloadLock = new(1, 1);
    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _foreground;
    private string? _notifiedVersion;
    private string? _readyNotifiedVersion;
    private bool _disposed;
    private bool _autoUpdateEnabled;
    private bool _isChecking;
    private bool _isDownloading;

    public string CurrentVersion => _currentVersion;

    /// <summary>Result of the last check: disabled, key-mismatch, available, current, uncomparable or error.</summary>
    public string Status { get; private set; } = "disabled";

    public bool HasChecked { get; private set; }
    public bool IsChecking => _isChecking;
    public bool IsDownloading => _isDownloading;

    /// <summary>Defaults to on; persisted in AppData so the settings switch survives a restart.</summary>
    public bool AutoUpdateEnabled => _autoUpdateEnabled;

    public string? AvailableVersion { get; private set; }
    public string? AvailableUrl { get; private set; }
    public string? AvailableSha256 { get; private set; }

    /// <summary>Set only after a downloaded APK matched the signed manifest's SHA-256.</summary>
    public string? ReadyVersion { get; private set; }
    public string? ReadyPath { get; private set; }

    /// <summary>Human-readable reason for the last check/download failure; null when all is well.</summary>
    public string? LastError { get; private set; }

    public long DownloadReceivedBytes { get; private set; }
    public long? DownloadTotalBytes { get; private set; }
    public double? DownloadProgressFraction => DownloadTotalBytes is > 0
        ? Math.Clamp((double)DownloadReceivedBytes / DownloadTotalBytes.Value, 0d, 1d)
        : null;

    public bool IsReady => ReadyPath is not null && ReadyVersion is not null;

    /// <summary>
    /// Re-hashes the staged APK against the signed manifest immediately before installation.
    /// The download already verified it; this closes the gap between "staged" and "handed to the
    /// system installer" so a file that was replaced on disk is not installed silently.
    /// </summary>
    public async Task<bool> VerifyReadyAsync(CancellationToken cancellationToken = default)
    {
        var path = ReadyPath;
        var sha256 = AvailableSha256;
        if (path is null || sha256 is null || !File.Exists(path)) return false;
        return await UpdateDownloader.HasValidFileAsync(path, sha256, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Drops a staged APK that failed its pre-install hash check so it must be downloaded again.</summary>
    public void DiscardReady()
    {
        if (ReadyPath is null && ReadyVersion is null) return;
        ReadyPath = null;
        ReadyVersion = null;
        LastError = "更新安装包校验失败，请重新下载。";
        RaiseStateChanged();
    }

    /// <summary>A newer version passed signature verification and is waiting to be downloaded or installed.</summary>
    public event EventHandler<string>? UpdateAvailable;

    /// <summary>A verified APK is staged and the user may install it. Raised once per version per process.</summary>
    public event EventHandler<string>? UpdateReady;

    /// <summary>An automatic download failed; manual downloads throw instead so the UI can report them once.</summary>
    public event EventHandler<UpdateFailure>? AutoDownloadFailed;

    /// <summary>Any observable state change (status, candidate, ready file, busy flags, auto-update switch).</summary>
    public event EventHandler? StateChanged;

    public event EventHandler<UpdateDownloadProgress>? DownloadProgress;

    public SignedUpdateService(string currentVersion, string directory, HttpMessageHandler? handler = null,
        string? trustedKey = null, Func<CancellationToken, Task<byte[]?>>? bundledConfig = null,
        long maxDownloadBytes = UpdateDownloader.MaxApkBytes)
    {
        _currentVersion = currentVersion;
        _directory = directory;
        _trustedKey = trustedKey ?? PinnedUpdateKey.Base64;
        _bundledConfig = bundledConfig;
        _autoUpdateEnabled = ReadAutoUpdatePreference(directory);
        var effectiveHandler = handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        };
        // The manifest check carries its own 15 s deadline; the APK download may legitimately take
        // minutes, so the shared client itself has no overall timeout (cancellation stops both).
        _http = new HttpClient(effectiveHandler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _downloader = new UpdateDownloader(_http, maxDownloadBytes);
    }

    public void StartForeground()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_foreground is not null) return;
            var source = new CancellationTokenSource();
            _foreground = source;
            _ = Task.Run(() => RunAsync(source));
        }
    }

    public void StopForeground()
    {
        lock (_lifecycleLock)
        {
            _foreground?.Cancel();
            _foreground = null;
        }
    }

    private async Task RunAsync(CancellationTokenSource source)
    {
        try
        {
            using var timer = new PeriodicTimer(CheckInterval);
            // One pass checks and, when auto-update is on, downloads in the same pass. If the app is
            // backgrounded mid-download the token cancels it (temp file removed) and the next
            // foreground pass starts over; an already verified file is reused.
            do { await CheckAndDownloadAsync(source.Token).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(source.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_foreground, source)) _foreground = null;
                source.Dispose();
            }
        }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        await _checkLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _isChecking = true;
            RaiseStateChanged();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            try
            {
                // The APK bundles updates.json as a MauiAsset; AppData may override it. Neither copy
                // is a trust anchor: the public key must still equal the one compiled into the build.
                var configPath = Path.Combine(_directory, ConfigFileName);
                byte[]? configBytes;
                if (File.Exists(configPath))
                    configBytes = await ReadFileAsync(configPath, token).ConfigureAwait(false);
                else
                    configBytes = _bundledConfig is null ? null : await _bundledConfig(token).ConfigureAwait(false);
                if (configBytes is null || configBytes.Length == 0)
                {
                    Status = "disabled";
                    LastError = null;
                    ClearCandidate();
                    RaiseStateChanged();
                    return;
                }

                using var config = SignedUpdateManifest.Parse(configBytes);
                var root = config.RootElement;
                SignedUpdateManifest.Exact(root, "manifest_url", "public_key");
                var url = SignedUpdateManifest.Text(root.GetProperty("manifest_url"));
                var publicKey = SignedUpdateManifest.Text(root.GetProperty("public_key"));
                if (url.Length == 0 || publicKey.Length == 0)
                {
                    Status = "disabled";
                    LastError = null;
                    ClearCandidate();
                    RaiseStateChanged();
                    return;
                }
                // The config file is user-writable; only the key compiled into this build is trusted.
                if (!string.Equals(publicKey.Trim(), _trustedKey, StringComparison.Ordinal))
                {
                    Status = "key-mismatch";
                    LastError = "更新配置中的公钥与本应用固定的公钥不一致，已停止更新检查。";
                    ClearCandidate();
                    RaiseStateChanged();
                    return;
                }
                var uri = SignedUpdateManifest.SafeUrl(url);
                SignedUpdateManifest.DecodeBase64(publicKey, SignedUpdateManifest.PublicKeyBytes);

                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json" ||
                    response.Content.Headers.ContentLength > SignedUpdateManifest.MaxBytes)
                    throw new InvalidDataException("Invalid update response.");
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var bytes = await ReadBoundedAsync(stream, token).ConfigureAwait(false);
                var manifest = SignedUpdateManifest.Verify(bytes, publicKey, DateTimeOffset.UtcNow);
                Remember(manifest, publicKey, token);
                token.ThrowIfCancellationRequested();
                if (manifest.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidDataException("Manifest expired during check.");

                if (manifest.AndroidVersion is null || manifest.AndroidUrl is null || manifest.AndroidSha256 is null)
                {
                    // No Android release in this manifest: nothing to offer or install.
                    Status = "current";
                    LastError = null;
                    ClearCandidate();
                    CleanupStaged(null);
                    RaiseStateChanged();
                    return;
                }

                var newer = IsNewer(manifest.AndroidVersion, _currentVersion);
                if (newer is null)
                {
                    Status = "uncomparable";
                    LastError = $"无法比较版本号：当前版本 {_currentVersion}，清单版本 {manifest.AndroidVersion}。";
                    ClearCandidate();
                    RaiseStateChanged();
                    return;
                }
                if (newer == false)
                {
                    Status = "current";
                    LastError = null;
                    ClearCandidate();
                    CleanupStaged(null);
                    RaiseStateChanged();
                    return;
                }

                Status = "available";
                LastError = null;
                AvailableVersion = manifest.AndroidVersion;
                AvailableUrl = manifest.AndroidUrl;
                AvailableSha256 = manifest.AndroidSha256;

                var staged = UpdateDownloader.StagedPath(_directory, manifest.AndroidVersion, manifest.AndroidSha256);
                CleanupStaged(staged);
                if (await UpdateDownloader.HasValidFileAsync(staged, manifest.AndroidSha256, token).ConfigureAwait(false))
                {
                    // Already downloaded in an earlier foreground pass/session: reuse it and prompt
                    // for installation instead of announcing a download that is not needed.
                    ReadyVersion = manifest.AndroidVersion;
                    ReadyPath = staged;
                    if (_readyNotifiedVersion != manifest.AndroidVersion)
                    {
                        _readyNotifiedVersion = manifest.AndroidVersion;
                        UpdateReady?.Invoke(this, manifest.AndroidVersion);
                    }
                }
                else
                {
                    ReadyVersion = null;
                    ReadyPath = null;
                    if (_notifiedVersion != manifest.AndroidVersion)
                    {
                        _notifiedVersion = manifest.AndroidVersion;
                        UpdateAvailable?.Invoke(this, manifest.AndroidVersion);
                    }
                }
                RaiseStateChanged();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Status = "error";
                LastError = DescribeCheckFailure(ex);
                RaiseStateChanged();
            }
            finally
            {
                _isChecking = false;
                if (!cancellationToken.IsCancellationRequested) HasChecked = true;
                RaiseStateChanged();
            }
        }
        finally { _checkLock.Release(); }
    }

    /// <summary>
    /// One foreground pass: check, then auto-download when the switch is on and a newer version is
    /// available. Failures never escape (the foreground loop must keep running); the UI is told
    /// through <see cref="AutoDownloadFailed"/>.
    /// </summary>
    public async Task CheckAndDownloadAsync(CancellationToken cancellationToken = default)
    {
        await CheckOnceAsync(cancellationToken).ConfigureAwait(false);
        if (!_autoUpdateEnabled || Status != "available" || AvailableVersion is null || IsReady) return;
        try
        {
            await DownloadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (UpdateDownloadException ex)
        {
            AutoDownloadFailed?.Invoke(this, new UpdateFailure(AvailableVersion ?? "", ex.Message));
        }
    }

    /// <summary>
    /// Downloads and verifies the available update. Throws <see cref="UpdateDownloadException"/> with
    /// a readable message on failure (manual callers report it); cancellation throws
    /// <see cref="OperationCanceledException"/> and leaves no partial file behind.
    /// </summary>
    public async Task DownloadAsync(CancellationToken cancellationToken = default)
    {
        await _downloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Read the candidate only after taking the lock: another check may have replaced it
            // while this caller was waiting, and downloading the stale version would be wasted work.
            var version = AvailableVersion;
            var url = AvailableUrl;
            var sha256 = AvailableSha256;
            if (version is null || url is null || sha256 is null)
                throw new InvalidOperationException("还没有通过签名校验的新版本可下载，请先检查更新。");

            // Another pass or tap may have finished while this one waited for the lock.
            if (ReadyPath is not null && ReadyVersion == version && File.Exists(ReadyPath)) return;
            // The staged file was removed from under us (e.g. by the user or system cleanup): clear
            // the stale ready state and download it again.
            if (ReadyPath is not null && !File.Exists(ReadyPath))
            {
                ReadyPath = null;
                ReadyVersion = null;
            }

            _isDownloading = true;
            DownloadReceivedBytes = 0;
            DownloadTotalBytes = null;
            LastError = null;
            RaiseStateChanged();
            try
            {
                // A plain synchronous relay: state is updated before DownloadAsync returns, instead
                // of via Progress<T> which would post back to a captured UI context asynchronously.
                var progress = new ProgressRelay(update =>
                {
                    DownloadReceivedBytes = update.BytesReceived;
                    DownloadTotalBytes = update.TotalBytes;
                    DownloadProgress?.Invoke(this, update);
                });
                var outcome = await _downloader.DownloadAsync(url, version, sha256,
                    _directory, progress, cancellationToken).ConfigureAwait(false);

                DownloadReceivedBytes = outcome.Bytes;
                DownloadTotalBytes = outcome.Bytes;
                LastError = null;
                // If a newer manifest appeared while this download ran, do not announce the older
                // artifact as "ready": the next check picks the newer candidate and cleans this file.
                if (AvailableVersion == version && AvailableSha256 == sha256)
                {
                    ReadyVersion = version;
                    ReadyPath = outcome.Path;
                    if (_readyNotifiedVersion != version)
                    {
                        _readyNotifiedVersion = version;
                        UpdateReady?.Invoke(this, version);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                LastError = "下载已取消，未完成的文件已清理。";
                throw;
            }
            catch (UpdateDownloadException ex)
            {
                LastError = ex.Message;
                throw;
            }
            catch (Exception ex)
            {
                LastError = "下载更新失败：" + ex.Message;
                throw new UpdateDownloadException(LastError, ex);
            }
            finally
            {
                _isDownloading = false;
                RaiseStateChanged();
            }
        }
        finally { _downloadLock.Release(); }
    }

    /// <summary>Persists the auto-update switch (default on). Writes atomically; reverts on I/O failure.</summary>
    public void SetAutoUpdate(bool enabled)
    {
        if (_autoUpdateEnabled == enabled) return;
        var previous = _autoUpdateEnabled;
        _autoUpdateEnabled = enabled;
        try
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, PrefsFileName);
            var temporary = Path.Combine(_directory, "." + PrefsFileName + "." + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new { auto_update = enabled }));
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        catch
        {
            _autoUpdateEnabled = previous;
            RaiseStateChanged();
            throw;
        }
        RaiseStateChanged();
    }

    private static bool ReadAutoUpdatePreference(string directory)
    {
        try
        {
            var path = Path.Combine(directory, PrefsFileName);
            if (!File.Exists(path)) return true;
            using var document = SignedUpdateManifest.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("auto_update", out var value) &&
                value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return value.GetBoolean();
        }
        catch { }
        // Missing or unreadable preference: auto-update is on by default. (It only downloads a
        // manifest-verified APK; installation still needs an explicit user confirmation.)
        return true;
    }

    private void ClearCandidate()
    {
        AvailableVersion = null;
        AvailableUrl = null;
        AvailableSha256 = null;
        ReadyVersion = null;
        ReadyPath = null;
        DownloadReceivedBytes = 0;
        DownloadTotalBytes = null;
    }

    /// <summary>
    /// Removes staged APKs that no longer belong to the candidate (e.g. left over after the update
    /// was installed) and any abandoned .part files. Skips silently when a download is in flight.
    /// </summary>
    private void CleanupStaged(string? keepPath)
    {
        try
        {
            if (!_downloadLock.Wait(0)) return;
            try
            {
                var folder = UpdateDownloader.StagingDirectory(_directory);
                if (!Directory.Exists(folder)) return;
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (keepPath is not null &&
                        string.Equals(Path.GetFullPath(file), Path.GetFullPath(keepPath), StringComparison.Ordinal)) continue;
                    try { File.Delete(file); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            finally { _downloadLock.Release(); }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // SemVer-shaped: 2-4 numeric parts, optional -prerelease. Build metadata is not part of
    // the comparison and is rejected here so the manifest stays canonical.
    private static readonly Regex VersionPattern = new(
        @"\A(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:\.(?<revision>\d+))?(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Compares a manifest version with the running app. Same rules as the PC client's
    /// SignedUpdateService: numeric parts compare like Version; when they are equal,
    /// 3.0.0-alpha.1 &lt; 3.0.0-alpha.2 &lt; 3.0.0-alpha.10 &lt; 3.0.0-beta.1 &lt; 3.0.0.
    /// Returns null for anything not understood, so new/odd version schemes fail closed.
    /// </summary>
    public static bool? IsNewer(string candidate, string current)
    {
        if (!TryParseVersion(candidate, out var leftCore, out var leftPre) ||
            !TryParseVersion(current, out var rightCore, out var rightPre)) return null;
        var byCore = leftCore.CompareTo(rightCore);
        if (byCore != 0) return byCore > 0;
        if (leftPre is null) return rightPre is not null;      // stable > prerelease
        if (rightPre is null) return false;                    // prerelease < stable
        return ComparePrerelease(leftPre, rightPre) > 0;
    }

    private static bool TryParseVersion(string text, out Version core, out string[]? prerelease)
    {
        core = new Version(0, 0, 0, 0);
        prerelease = null;
        var match = VersionPattern.Match(text);
        if (!match.Success) return false;
        if (!TryPart(match.Groups["major"].Value, out var major) ||
            !TryPart(match.Groups["minor"].Value, out var minor) ||
            !TryPart(match.Groups["patch"].Value, out var patch) ||
            !TryPart(match.Groups["revision"].Value, out var revision)) return false;
        core = new Version(major, minor, patch, revision);
        if (!match.Groups["pre"].Success) return true;
        var identifiers = match.Groups["pre"].Value.Split('.');
        foreach (var identifier in identifiers)
        {
            // SemVer forbids leading zeroes in numeric identifiers; reject rather than guess.
            if (identifier.Length == 0 || identifier.All(char.IsDigit) && identifier.Length > 1 && identifier[0] == '0')
                return false;
        }
        prerelease = identifiers;
        return true;
    }

    private static bool TryPart(string text, out int value)
    {
        if (text.Length == 0) { value = 0; return true; }
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static int ComparePrerelease(string[] left, string[] right)
    {
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            if (i >= left.Length) return -1;
            if (i >= right.Length) return 1;
            var a = left[i];
            var b = right[i];
            var aNumeric = a.All(char.IsDigit);
            var bNumeric = b.All(char.IsDigit);
            int compared;
            if (aNumeric && bNumeric)
            {
                // Leading zeroes are rejected above, so length then ordinal is numeric order.
                compared = a.Length.CompareTo(b.Length);
                if (compared == 0) compared = Math.Sign(string.CompareOrdinal(a, b));
            }
            else if (aNumeric != bNumeric) compared = aNumeric ? -1 : 1; // numeric < alphanumeric
            else compared = Math.Sign(string.CompareOrdinal(a, b));
            if (compared != 0) return compared;
        }
        return 0;
    }

    private void Remember(VerifiedUpdateManifest manifest, string publicKey, CancellationToken token)
    {
        Directory.CreateDirectory(_directory);
        // Exclusive access spans the read/compare/atomic replacement, including other app instances.
        using var stateLock = new FileStream(Path.Combine(_directory, "updates-state.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var path = Path.Combine(_directory, StateFileName);
        var fingerprint = Convert.ToHexString(SHA256.HashData(SignedUpdateManifest.DecodeBase64(publicKey, SignedUpdateManifest.PublicKeyBytes))).ToLowerInvariant();
        if (File.Exists(path))
        {
            using var old = SignedUpdateManifest.Parse(ReadFileAsync(path, token).GetAwaiter().GetResult());
            var root = old.RootElement;
            SignedUpdateManifest.Exact(root, "key", "sequence", "digest");
            var key = SignedUpdateManifest.Text(root.GetProperty("key"));
            var digest = SignedUpdateManifest.Text(root.GetProperty("digest"));
            var sequence = SignedUpdateManifest.Sequence(root.GetProperty("sequence"));
            if (!Regex.IsMatch(key, @"\A[a-f0-9]{64}\z") || !Regex.IsMatch(digest, @"\A[a-f0-9]{64}\z") || key != fingerprint ||
                manifest.Sequence < sequence || (manifest.Sequence == sequence && manifest.Digest != digest))
                throw new InvalidDataException("Rollback, key change or damaged update state.");
            if (manifest.Sequence == sequence) return;
        }
        var temporary = Path.Combine(_directory, ".updates-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { key = fingerprint, sequence = manifest.Sequence, digest = manifest.Digest });
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static async Task<byte[]> ReadFileAsync(string path, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        return await ReadBoundedAsync(file, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > SignedUpdateManifest.MaxBytes) throw new InvalidDataException("Update data is too large.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private static string DescribeCheckFailure(Exception ex) => ex switch
    {
        InvalidDataException => "更新信息校验失败（签名、版本或格式不正确）。",
        JsonException => "更新清单格式不正确。",
        HttpRequestException => "无法连接更新服务器，请检查网络后重试。",
        OperationCanceledException => "检查更新超时。",
        IOException => "读写更新文件失败。",
        _ => "检查更新失败。",
    };

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private sealed class ProgressRelay : IProgress<UpdateDownloadProgress>
    {
        private readonly Action<UpdateDownloadProgress> _onProgress;
        public ProgressRelay(Action<UpdateDownloadProgress> onProgress) => _onProgress = onProgress;
        public void Report(UpdateDownloadProgress value) => _onProgress(value);
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            StopForeground();
            _downloader.Dispose();
            _http.Dispose();
        }
    }
}
