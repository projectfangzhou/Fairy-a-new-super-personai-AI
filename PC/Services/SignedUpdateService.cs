using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services;

/// <summary>
/// Checks the signed update manifest and, when asked, stages a verified installer for the
/// update window or for install-on-exit. The trust anchor is the key compiled into this
/// build (PinnedUpdateKey), never the key named by the user-writable updates.json. Downloading
/// and installing are deliberately separate steps: only bytes whose SHA-256 matches the signed
/// manifest are ever marked ready, and only a ready file is ever handed to the installer.
/// </summary>
public sealed class SignedUpdateService : IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private readonly string _directory;
    private readonly string _updateDirectory;
    private readonly string _currentVersion;
    private readonly string _trustedKey;
    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;
    private readonly Func<UpdateInstallPlan, (bool Ok, string Message)> _installLauncher;
    private readonly UpdatePreferences _preferences;
    private readonly bool _isLinux;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly SemaphoreSlim _downloadLock = new(1, 1);
    private readonly object _gate = new();
    private Task? _loop;
    private string? _notifiedVersion;
    private int _disposed;
    private string _status = "disabled";
    private UpdateRelease? _available;
    private string? _readyPath;
    private string? _readyVersion;
    private string? _downloadError;
    private string _downloadState = "idle";
    private long _downloadedBytes;
    private long? _downloadTotal;
    private string? _readyNotifiedVersion;
    private int _installStarted;

    public event Action<string>? UpdateAvailable;
    public event Action<string>? UpdateReady;
    /// <summary>Raised after any observable state change. The update window polls instead of
    /// relying on this for progress, so a slow handler cannot stall a download.</summary>
    public event Action? Changed;

    public SignedUpdateService(string currentVersion, string? directory = null, HttpMessageHandler? handler = null,
        string? trustedKey = null, string? updateDirectory = null, HttpMessageHandler? downloadHandler = null,
        Func<UpdateInstallPlan, (bool Ok, string Message)>? installLauncher = null, bool? linuxPlatform = null)
    {
        _currentVersion = currentVersion;
        // The PC app and Linux shell share this service; the optional override lets tests on
        // Windows exercise the Linux (ubuntu release / tar.gz staging) branch deterministically.
        _isLinux = linuxPlatform ?? OperatingSystem.IsLinux();
        _trustedKey = trustedKey ?? PinnedUpdateKey.Base64;
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FairyAI");
        _updateDirectory = updateDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FairyAI", "Updates");
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { Timeout = TimeSpan.FromSeconds(15) };
        // Downloads can take minutes; the 15-second manifest timeout must not apply. Redirects
        // are followed by UpdateDownloader itself, which validates every hop.
        _downloadHttp = new HttpClient(downloadHandler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _installLauncher = installLauncher ?? UpdateInstaller.TryLaunch;
        _preferences = UpdatePreferenceStore.Load(_directory);
    }

    public string CurrentVersion => _currentVersion;

    public string Status
    {
        get { lock (_gate) return _status; }
        private set
        {
            bool changed;
            lock (_gate) { changed = !string.Equals(_status, value, StringComparison.Ordinal); _status = value; }
            if (changed) RaiseChanged();
        }
    }

    /// <summary>The newer release the last successful check found, or null when current.</summary>
    public UpdateRelease? AvailableRelease { get { lock (_gate) return _available; } }
    public string? AvailableVersion { get { lock (_gate) return _available?.Version; } }
    /// <summary>"idle" | "downloading" | "ready" | "failed".</summary>
    public string DownloadState { get { lock (_gate) return _downloadState; } }
    public string? ReadyPath { get { lock (_gate) return _readyPath; } }
    public string? DownloadError { get { lock (_gate) return _downloadError; } }
    public long DownloadedBytes { get { lock (_gate) return _downloadedBytes; } }
    public long? DownloadTotal { get { lock (_gate) return _downloadTotal; } }
    public bool IsDownloading => DownloadState == "downloading";
    public bool IsReady => DownloadState == "ready" && !string.IsNullOrEmpty(ReadyPath);
    /// <summary>True once the install helper has been started (from the window or on exit).</summary>
    public bool InstallStarted => Volatile.Read(ref _installStarted) != 0;

    /// <summary>Automatic check/download/install-on-exit. Off still allows manual download in
    /// the update window and still shows the "new version" notice.</summary>
    public bool AutoUpdate
    {
        get { lock (_gate) return _preferences.AutoUpdate; }
        set
        {
            bool changed;
            lock (_gate)
            {
                if (_preferences.AutoUpdate == value) return;
                _preferences.AutoUpdate = value;
                UpdatePreferenceStore.Save(_directory, _preferences);
                changed = true;
            }
            if (changed) RaiseChanged();
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        _loop ??= Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(CheckInterval);
            do { await CheckOnceAsync(_stop.Token).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var token = linked.Token;
        await _checkLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            linked.CancelAfter(TimeSpan.FromSeconds(15));
            // The installer bundles the config next to the exe so installing never has to write
            // into the user's AppData (security software may block an unsigned installer there).
            // A user-writable copy in %APPDATA%\FairyAI still wins when present; the pinned key is
            // compiled into the build, so moving the config file does not weaken the trust anchor.
            var configPath = Path.Combine(_directory, "updates.json");
            if (!File.Exists(configPath))
            {
                var bundled = Path.Combine(AppContext.BaseDirectory, "updates.json");
                if (!File.Exists(bundled)) { Status = "disabled"; return; }
                configPath = bundled;
            }
            using var config = SignedUpdateManifest.Parse(await ReadFileAsync(configPath, token).ConfigureAwait(false));
            var root = config.RootElement;
            SignedUpdateManifest.Exact(root, "manifest_url", "public_key");
            var url = SignedUpdateManifest.Text(root.GetProperty("manifest_url"));
            var publicKey = SignedUpdateManifest.Text(root.GetProperty("public_key"));
            if (url.Length == 0 || publicKey.Length == 0) { Status = "disabled"; return; }
            // The config file is user-writable; only the key compiled into this build is trusted.
            if (!string.Equals(publicKey.Trim(), _trustedKey, StringComparison.Ordinal)) { Status = "key-mismatch"; return; }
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
            // The shared service runs on Windows (PC) and Linux (preview shell). Each platform
            // compares and downloads only its own signed release entry.
            var platformVersion = _isLinux ? manifest.UbuntuVersion : manifest.WindowsVersion;
            if (platformVersion is null) { ClearAvailability(); Status = "current"; return; }
            var newer = IsNewer(platformVersion, _currentVersion);
            if (newer != true)
            {
                ClearAvailability();
                Status = newer is null ? "uncomparable" : "current";
                return;
            }
            var release = _isLinux ? manifest.UbuntuRelease : manifest.WindowsRelease;
            if (release is null)
            {
                // A manifest naming a version without a usable signed release is not something we
                // can download; fail closed instead of guessing a URL.
                ClearAvailability();
                Status = "uncomparable";
                return;
            }
            lock (_gate) { _available = release; }
            Status = "available";
            await AdoptStagedAsync(release, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_notifiedVersion != release.Version)
            {
                _notifiedVersion = release.Version;
                UpdateAvailable?.Invoke(release.Version);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _stop.IsCancellationRequested) { throw; }
        catch (Exception) { Status = "error"; }
        finally { _checkLock.Release(); }
    }

    /// <summary>
    /// Downloads the available installer, streaming it to the per-user update directory, and
    /// marks it ready only once its SHA-256 matches the signed manifest. Safe to call when an
    /// identical verified file is already staged: it reuses it without another network request.
    /// </summary>
    public async Task<bool> DownloadAsync(CancellationToken cancellationToken = default)
    {
        UpdateRelease? release;
        lock (_gate) release = _available;
        if (release is null) return false;
        await _downloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate) release = _available;
            if (release is null) return false;
            var target = StagedPath(release);
            if (await Task.Run(() => UpdateDownloader.FileMatchesSha256(target, release.Sha256), cancellationToken).ConfigureAwait(false))
            {
                MarkReady(release, target);
                return true;
            }

            lock (_gate)
            {
                _downloadState = "downloading";
                _downloadError = null;
                _downloadedBytes = 0;
                _downloadTotal = null;
                _readyPath = null;
                _readyVersion = null;
            }
            RaiseChanged();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
            // Hard cap for the whole transfer; UpdateDownloader additionally refuses to wait more
            // than 60 seconds for response headers, so a stalled server fails with a clear error.
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            var lastRaised = 0L;
            // Progress<T> captures the caller's context, so when the window starts a download the
            // byte counters are updated on the UI thread; the UI also polls the snapshot, so
            // Changed is throttled to about once per MiB.
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                bool raise;
                lock (_gate)
                {
                    _downloadedBytes = p.Bytes;
                    _downloadTotal = p.Total;
                    raise = p.Bytes - lastRaised >= 1024 * 1024 || p.Total is > 0 && p.Bytes >= p.Total;
                    if (raise) lastRaised = p.Bytes;
                }
                if (raise) RaiseChanged();
            });
            var outcome = await UpdateDownloader.DownloadAsync(_downloadHttp, release.Url, release.Sha256, target,
                progress, timeout.Token, UpdateDownloader.DefaultMaxBytes).ConfigureAwait(false);
            if (!outcome.Ok)
            {
                lock (_gate)
                {
                    if (SameRelease(_available, release))
                    {
                        _downloadState = "failed";
                        _downloadError = outcome.Message;
                        _readyPath = null;
                        _readyVersion = null;
                    }
                }
                RaiseChanged();
                return false;
            }

            bool stillWanted;
            lock (_gate)
            {
                stillWanted = SameRelease(_available, release);
                if (!stillWanted)
                {
                    _downloadError = "检查到了新的清单，已丢弃这次下载。";
                    if (_downloadState == "downloading") _downloadState = "idle";
                }
            }
            if (!stillWanted)
            {
                try { if (File.Exists(target)) File.Delete(target); } catch (Exception) { }
                RaiseChanged();
                return false;
            }
            MarkReady(release, target);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _stop.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (_downloadState == "downloading")
                {
                    _downloadState = "idle";
                    _downloadError = "下载已取消。";
                }
            }
            RaiseChanged();
            if (_stop.IsCancellationRequested) return false;
            throw;
        }
        catch (Exception)
        {
            lock (_gate)
            {
                if (_downloadState == "downloading")
                {
                    _downloadState = "failed";
                    _downloadError = "下载更新时发生错误。";
                }
            }
            RaiseChanged();
            return false;
        }
        finally { _downloadLock.Release(); }
    }

    /// <summary>
    /// Starts the detached installer helper. The caller must shut the app down afterwards; the
    /// helper waits for this PID and then runs the installer silently. <paramref name="relaunch"/>
    /// asks the helper to start the app again after a successful install. A ready file is hashed
    /// again here: a file changed after download is never executed.
    /// </summary>
    public bool TryStartInstall(bool relaunch, bool quiet, out string message)
    {
        UpdateRelease? release;
        string? readyPath;
        string? readyVersion;
        lock (_gate) { release = _available; readyPath = _readyPath; readyVersion = _readyVersion; }
        if (release is null || string.IsNullOrEmpty(readyPath) || readyVersion != release.Version)
        {
            message = "没有已下载并通过校验的更新。";
            return false;
        }
        if (_isLinux)
        {
            // Linux gets the verified archive staged, but replacing a running install is a
            // manual step in this preview; the service never unpacks or overwrites anything.
            message = "Linux 预览版不自动安装；请退出后解压替换（更新已下载到 " + readyPath + "）。";
            return false;
        }
        if (Interlocked.CompareExchange(ref _installStarted, 1, 0) != 0)
        {
            message = "更新安装已经启动。";
            return false;
        }
        var appPath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MyAiAssistant.exe");
        var plan = new UpdateInstallPlan(readyPath, appPath, Path.Combine(_updateDirectory, "install.log"),
            Environment.ProcessId, relaunch, quiet);
        try
        {
            if (!File.Exists(readyPath) || !UpdateDownloader.FileMatchesSha256(readyPath, release.Sha256))
            {
                Interlocked.Exchange(ref _installStarted, 0);
                message = "安装包校验失败，已拒绝运行。请重新下载更新。";
                return false;
            }
            var (ok, launchMessage) = _installLauncher(plan);
            if (!ok)
            {
                Interlocked.Exchange(ref _installStarted, 0);
                message = launchMessage;
                return false;
            }
            message = launchMessage;
            return true;
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _installStarted, 0);
            message = "无法启动更新安装：" + ex.Message;
            return false;
        }
    }

    /// <summary>Called from App.OnExit. Installs silently without relaunching when the user left
    /// automatic updates on; the next launch is then the new version. Never installs when the
    /// user turned automatic updates off.</summary>
    public bool TryStartInstallOnExit(out string message)
    {
        bool auto;
        lock (_gate) auto = _preferences.AutoUpdate;
        if (!auto)
        {
            message = "自动更新已关闭，退出时不安装。";
            return false;
        }
        return TryStartInstall(relaunch: false, quiet: true, out message);
    }

    private void MarkReady(UpdateRelease release, string path)
    {
        long length = 0;
        try { length = new FileInfo(path).Length; } catch (Exception) { }
        bool notify;
        lock (_gate)
        {
            _readyPath = path;
            _readyVersion = release.Version;
            _downloadState = "ready";
            _downloadError = null;
            _downloadedBytes = length;
            _downloadTotal = length;
            notify = _readyNotifiedVersion != release.Version;
            if (notify) _readyNotifiedVersion = release.Version;
        }
        TryCleanupOldInstallers(path);
        RaiseChanged();
        if (notify) UpdateReady?.Invoke(release.Version);
    }

    private async Task AdoptStagedAsync(UpdateRelease release, CancellationToken token)
    {
        var target = StagedPath(release);
        if (!File.Exists(target)) return;
        var matches = await Task.Run(() => UpdateDownloader.FileMatchesSha256(target, release.Sha256), token).ConfigureAwait(false);
        if (matches)
        {
            MarkReady(release, target);
            return;
        }
        // A same-named file with the wrong hash is not a usable download; remove it so the
        // download path starts clean instead of trusting a stale or tampered file.
        try { File.Delete(target); } catch (Exception) { }
    }

    private void ClearAvailability()
    {
        lock (_gate)
        {
            _available = null;
            _readyPath = null;
            _readyVersion = null;
            _downloadError = null;
            _downloadedBytes = 0;
            _downloadTotal = null;
            if (_downloadState != "downloading")
            {
                _downloadState = "idle";
                _readyNotifiedVersion = null;
            }
        }
    }

    private string StagedPath(UpdateRelease release) => Path.Combine(_updateDirectory, _isLinux
        ? "FairyAI-Linux-" + release.Version + "-linux-x64.tar.gz"
        : "FairyAI_Setup_" + release.Version + ".exe");

    private void TryCleanupOldInstallers(string keepPath)
    {
        try
        {
            if (!Directory.Exists(_updateDirectory)) return;
            var keep = Path.GetFullPath(keepPath);
            var pattern = _isLinux ? "FairyAI-Linux-*.tar.gz" : "FairyAI_Setup_*.exe";
            foreach (var file in Directory.EnumerateFiles(_updateDirectory, pattern))
            {
                try
                {
                    if (!string.Equals(Path.GetFullPath(file), keep, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
                }
                catch (Exception) { /* a locked old installer is not worth failing the update over */ }
            }
        }
        catch (Exception) { }
    }

    private static bool SameRelease(UpdateRelease? left, UpdateRelease right) =>
        left is not null && left.Version == right.Version && left.Sha256 == right.Sha256 && left.Url == right.Url;

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch (Exception) { }
    }

    // SemVer-shaped: 2-4 numeric parts, optional -prerelease. Build metadata is not part of
    // the comparison and is rejected here so the manifest stays canonical.
    private static readonly Regex VersionPattern = new(
        @"\A(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:\.(?<revision>\d+))?(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Compares a manifest version with the running app. Numeric parts compare like Version;
    /// when they are equal, 3.0.0-alpha.1 &lt; 3.0.0-alpha.2 &lt; 3.0.0-beta.1 &lt; 3.0.0.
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
        var path = Path.Combine(_directory, "updates-state.json");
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _http.Dispose();
        _downloadHttp.Dispose();
    }
}
