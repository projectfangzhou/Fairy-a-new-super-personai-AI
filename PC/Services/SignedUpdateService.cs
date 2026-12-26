using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services;

public sealed class SignedUpdateService : IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private readonly string _directory;
    private readonly string _currentVersion;
    private readonly string _trustedKey;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private Task? _loop;
    private string? _notifiedVersion;
    private int _disposed;
    public event Action<string>? UpdateAvailable;
    public string Status { get; private set; } = "disabled";

    public SignedUpdateService(string currentVersion, string? directory = null, HttpMessageHandler? handler = null,
        string? trustedKey = null)
    {
        _currentVersion = currentVersion;
        _trustedKey = trustedKey ?? PinnedUpdateKey.Base64;
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FairyAI");
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { Timeout = TimeSpan.FromSeconds(15) };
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
            if (manifest.WindowsVersion is null) { Status = "current"; return; }
            var newer = IsNewer(manifest.WindowsVersion, _currentVersion);
            Status = newer is null ? "uncomparable" : newer.Value ? "available" : "current";
            if (newer == true && _notifiedVersion != manifest.WindowsVersion)
            {
                UpdateAvailable?.Invoke(manifest.WindowsVersion);
                _notifiedVersion = manifest.WindowsVersion;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _stop.IsCancellationRequested) { throw; }
        catch (Exception) { Status = "error"; }
        finally { _checkLock.Release(); }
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
    }
}
