using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FairyAI_Android.Services;

// The update signature scheme uses the platform's ECDSA P-256 rather than a third-party Ed25519
// library, so the fixtures sign with the same primitive the verifier uses.
var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var publicKey = PublicKeyBlob(key);

static string PublicKeyBlob(ECDsa signer)
{
    var parameters = signer.ExportParameters(includePrivateParameters: false);
    var blob = new byte[65];
    blob[0] = 0x04;
    parameters.Q.X!.CopyTo(blob, 1);
    parameters.Q.Y!.CopyTo(blob, 33);
    return Convert.ToBase64String(blob);
}

static string FindRepoRoot()
{
    var current = new DirectoryInfo(AppContext.BaseDirectory);
    while (current is not null)
    {
        if (File.Exists(Path.Combine(current.FullName, "Android", "Resources", "Raw", "updates.json")) &&
            File.Exists(Path.Combine(current.FullName, "PC", "Installer", "updates.json")))
            return current.FullName;
        current = current.Parent;
    }
    throw new InvalidOperationException("Repository root not found from " + AppContext.BaseDirectory);
}

var now = DateTimeOffset.UtcNow;
var issued = now.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
var expires = now.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
var checks = 0;
var jsonOptions = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    checks++;
    Console.WriteLine("PASS: " + name);
}
string Sign(byte[] message) => Convert.ToBase64String(key.SignData(
    message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
// Fixtures are serialized in protocol order independently of production Canonical().
byte[] Envelope(long sequence = 5, string version = "2.0.0", string? expiration = null,
    bool badRelease = false, bool badEnvelope = false, string platform = "android",
    string? releaseUrl = null, string? releaseSha256 = null)
{
    var release = new SortedDictionary<string, object>
    {
        ["platform"] = platform, ["version"] = version, ["url"] = releaseUrl ?? "https://github.com/releases/app.apk",
        ["sha256"] = releaseSha256 ?? new string('a', 64)
    };
    release["signature"] = badRelease ? Convert.ToBase64String(new byte[64]) : Sign(JsonSerializer.SerializeToUtf8Bytes(release));
    var manifest = new SortedDictionary<string, object>
    {
        ["schemaVersion"] = 1, ["sequence"] = sequence, ["issuedAt"] = issued,
        ["expiresAt"] = expiration ?? expires, ["releases"] = new[] { release }
    };
    return JsonSerializer.SerializeToUtf8Bytes(new
    {
        manifest,
        signature = badEnvelope ? Convert.ToBase64String(new byte[64]) : Sign(JsonSerializer.SerializeToUtf8Bytes(manifest, jsonOptions))
    });
}
HttpResponseMessage JsonResponse(byte[] body, HttpStatusCode status = HttpStatusCode.OK)
{
    var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
    response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
    return response;
}
HttpResponseMessage ApkResponse(byte[] body, long? declaredLength = null)
{
    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
    if (declaredLength is { } length) response.Content.Headers.ContentLength = length;
    return response;
}
HttpResponseMessage RedirectResponse(string location)
{
    var response = new HttpResponseMessage(HttpStatusCode.Found);
    response.Headers.Location = new Uri(location);
    return response;
}
void Reject(byte[] data, string name, string? verificationKey = null)
{
    try { SignedUpdateManifest.Verify(data, verificationKey ?? publicKey, now); }
    catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException or ArgumentException)
    { Assert(true, name); return; }
    throw new Exception("Accepted invalid fixture: " + name);
}

// ── Manifest signature protocol ────────────────────────────────────────────────────────────────
// A signature is 64 bytes (P1363 r‖s) and verifies against the key that produced it.
Assert(Convert.FromBase64String(Sign([])).Length == SignedUpdateManifest.SignatureBytes, "signatures are P1363 r||s");
Assert(Convert.FromBase64String(publicKey).Length == SignedUpdateManifest.PublicKeyBytes, "public keys are 0x04||X||Y");
using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256))
{
    var message = Encoding.UTF8.GetBytes("self-check");
    var signature = key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    Assert(other.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation) == false,
        "a signature does not verify under another key");
    Assert(key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
        "a signature verifies under its own key");
}
var verified = SignedUpdateManifest.Verify(Envelope(), publicKey, now);
Assert(verified.AndroidVersion == "2.0.0" && verified.AndroidUrl == "https://github.com/releases/app.apk" &&
       verified.AndroidSha256 == new string('a', 64),
    "real release and envelope signatures expose android version, url and sha256");
var windowsOnly = SignedUpdateManifest.Verify(Envelope(platform: "windows"), publicKey, now);
Assert(windowsOnly.AndroidVersion is null && windowsOnly.AndroidUrl is null && windowsOnly.AndroidSha256 is null,
    "windows-only manifest exposes no android release");
Reject(Envelope(badRelease: true), "bad release signature despite valid envelope");
Reject(Envelope(badEnvelope: true), "bad envelope signature");
Reject(Envelope(expiration: now.AddSeconds(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")), "expired manifest");
Reject(Envelope(), "wrong public key", PublicKeyBlob(ECDsa.Create(ECCurve.NamedCurves.nistP256)));
var tampered = JsonNode.Parse(Envelope())!;
tampered["manifest"]!["releases"]![0]!["version"] = "9.0.0";
Reject(Encoding.UTF8.GetBytes(tampered.ToJsonString()), "tampered version");
Reject(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Envelope()).Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1")), "duplicate fields");
Reject(new byte[SignedUpdateManifest.MaxBytes + 1], "oversized envelope");

// ── SemVer: identical rules to the PC client ───────────────────────────────────────────────────
Assert(SignedUpdateService.IsNewer("1.2", "1.2.0") == false && SignedUpdateService.IsNewer("1.3", "1.2.0") == true,
    "numeric version comparison");
Assert(SignedUpdateService.IsNewer("2.0.0", "2.0.0.0") == false && SignedUpdateService.IsNewer("2.1.0", "2.0.0.0") == true,
    "four-part numeric versions compare like Version");
Assert(SignedUpdateService.IsNewer("2.0-beta", "1.0") == true && SignedUpdateService.IsNewer("2.1.0-preview", "2.0") == true,
    "prerelease compares by its core version");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0-alpha.1") == true, "alpha.2 is newer than alpha.1");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.10", "3.0.0-alpha.2") == true,
    "numeric prerelease identifiers compare numerically (alpha.10 > alpha.2)");
Assert(SignedUpdateService.IsNewer("3.0.0-beta.1", "3.0.0-alpha.9") == true, "beta is newer than alpha");
Assert(SignedUpdateService.IsNewer("3.0.0", "3.0.0-rc.1") == true, "stable is newer than its prerelease");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0") == false, "prerelease is older than stable");
var versionChain = new[] { "3.0.0-alpha.1", "3.0.0-alpha.2", "3.0.0-alpha.10", "3.0.0-beta.1", "3.0.0" };
Assert(versionChain.Zip(versionChain.Skip(1), (older, newer) =>
        SignedUpdateService.IsNewer(newer, older) == true && SignedUpdateService.IsNewer(older, newer) == false).All(x => x),
    "alpha.1 < alpha.2 < alpha.10 < beta.1 < stable");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.01", "3.0.0-alpha.1") is null,
    "numeric prerelease leading zero fails closed");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.1", "3.0.0-alpha.01") is null,
    "leading-zero current version fails closed");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.1", "3.0.0-alpha.1") == false, "same prerelease is not newer");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.1", "3.0.0.0") == false &&
       SignedUpdateService.IsNewer("3.0.0.0", "3.0.0-alpha.1") == true,
    "three-part stable equals four-part stable and beats prerelease");
Assert(SignedUpdateService.IsNewer("not-a-version", "3.0.0") is null &&
       SignedUpdateService.IsNewer("3.0.0", "??") is null &&
       SignedUpdateService.IsNewer("3", "3.0.0") is null &&
       SignedUpdateService.IsNewer("3.0.0+build.1", "3.0.0") is null &&
       SignedUpdateService.IsNewer("", "3.0.0") is null,
    "unparseable versions fail closed");
Assert(SignedUpdateService.CheckInterval == TimeSpan.FromHours(6), "six hour foreground interval");

// ── Public label 仙灵  alpha 3 vs the technical update version ─────────────────────────────────
Assert(ProductVersion.Display == "仙灵  alpha 3" && ProductVersion.Display.Split(' ').Length == 4 &&
       ProductVersion.Display.Contains("仙灵  alpha ", StringComparison.Ordinal),
    "the public label is 仙灵  alpha 3 with the two spaces required by the product owner");
Assert(ProductVersion.DisplayFor("3.0.0-alpha.3") == ProductVersion.Display,
    "the technical version maps to the public label");
Assert(ProductVersion.DisplayFor("3.0.0-alpha.2") == "仙灵  alpha 2" &&
       ProductVersion.DisplayFor("3.0.0-alpha.10") == "仙灵  alpha 10",
    "older and future alphas map to the same public form, not the retired V3.0.0");
Assert(ProductVersion.DisplayFor(null) == "" && ProductVersion.DisplayFor("3.0.0") == "3.0.0",
    "empty and stable versions do not get a made-up alpha label");
Assert(SignedUpdateService.IsNewer(ProductVersion.Display, "3.0.0-alpha.2") is null,
    "the display label cannot order updates, which is why the service gets the technical version");
Assert(SignedUpdateService.IsNewer(ProductVersion.Technical, "3.0.0-alpha.2") == true,
    "alpha.3 is offered to an alpha.2 client through the technical version");

// ── Bundled config + embedded pinned trust anchor ──────────────────────────────────────────────
var repoRoot = FindRepoRoot();
var mauiSource = File.ReadAllText(Path.Combine(repoRoot, "Android", "MauiProgram.cs"));
Assert(mauiSource.Contains("ProductVersion.Technical", StringComparison.Ordinal) &&
       !mauiSource.Contains("AppInfo.Current.VersionString", StringComparison.Ordinal),
    "the update service gets the technical version, never the display versionName");
var androidProps = File.ReadAllText(Path.Combine(repoRoot, "Android", "Directory.Build.props"));
Assert(androidProps.Contains("<ApplicationDisplayVersion>仙灵  alpha 3</ApplicationDisplayVersion>", StringComparison.Ordinal) &&
       androidProps.Contains("<ApplicationVersion>3000003</ApplicationVersion>", StringComparison.Ordinal) &&
       androidProps.Contains("<Version>3.0.0-alpha.3</Version>", StringComparison.Ordinal),
    "Android carries the public versionName 仙灵  alpha 3 and increasing internal versionCode 3000003");
var androidAppSource = File.ReadAllText(Path.Combine(repoRoot, "Android", "App.xaml.cs"));
var androidSettingsSource = File.ReadAllText(Path.Combine(repoRoot, "Android", "Pages", "SettingsPage.xaml.cs"));
Assert(androidAppSource.Contains("ProductVersion.DisplayFor(version)", StringComparison.Ordinal) &&
       androidSettingsSource.Contains("ProductVersion.DisplayFor(_updates.CurrentVersion)", StringComparison.Ordinal),
    "Android dialogs and the settings card show the public label, not the raw technical version");
using (var bundled = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repoRoot, "Android", "Resources", "Raw", "updates.json"))))
using (var pcConfig = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repoRoot, "PC", "Installer", "updates.json"))))
{
    var bundledRoot = bundled.RootElement;
    var pcRoot = pcConfig.RootElement;
    Assert(SignedUpdateManifest.Text(bundledRoot.GetProperty("manifest_url")) == SignedUpdateManifest.Text(pcRoot.GetProperty("manifest_url")) &&
           SignedUpdateManifest.Text(bundledRoot.GetProperty("public_key")) == SignedUpdateManifest.Text(pcRoot.GetProperty("public_key")),
        "bundled Android updates.json matches PC/Installer/updates.json");
    Assert(SignedUpdateManifest.Text(bundledRoot.GetProperty("manifest_url")) == "https://projectark-fairy.de5.net/update-manifest.json",
        "bundled manifest_url points at the release manifest");
    Assert(SignedUpdateManifest.Text(bundledRoot.GetProperty("public_key")) == PinnedUpdateKey.Base64,
        "bundled public_key matches the pinned Android update key");
    Assert(SignedUpdateManifest.DecodeBase64(PinnedUpdateKey.Base64, SignedUpdateManifest.PublicKeyBytes).Length == 65,
        "pinned Android update key is a P-256 public point");
}

// ── Downloader constants ───────────────────────────────────────────────────────────────────────
Assert(UpdateDownloader.MaxApkBytes == 300L * 1024 * 1024 && UpdateDownloader.MaxRedirects == 5 &&
       UpdateDownloader.ResponseHeadersTimeout == TimeSpan.FromSeconds(60) &&
       UpdateDownloader.ReadIdleTimeout == TimeSpan.FromSeconds(60),
    "download limits match the update spec (300 MB, 5 redirects, 60 s header/read stall limits)");

var directory = Path.Combine(Path.GetTempPath(), "signed-updates-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
var updatesDirectory = Path.Combine(directory, "updates");
var configPath = Path.Combine(directory, "updates.json");
var statePath = Path.Combine(directory, "updates-state.json");
var prefsPath = Path.Combine(directory, "updates-prefs.json");
const string manifestUrl = "https://github.com/updates.json";
const string apkUrl = "https://github.com/releases/app.apk";
try
{
    var notifications = 0;
    var readyNotifications = 0;
    var failedNotifications = 0;
    var autoFailures = new ConcurrentQueue<string>();
    var handler = new FakeHandler { Body = Envelope() };
    SignedUpdateService Create(HttpMessageHandler? transport = null, Func<CancellationToken, Task<byte[]?>>? bundled = null,
        long maxDownloadBytes = UpdateDownloader.MaxApkBytes)
    {
        var service = new SignedUpdateService("1.0.0", directory, transport ?? handler, publicKey, bundled, maxDownloadBytes);
        service.UpdateAvailable += (_, _) => Interlocked.Increment(ref notifications);
        service.UpdateReady += (_, _) => Interlocked.Increment(ref readyNotifications);
        service.AutoDownloadFailed += (_, failure) =>
        {
            Interlocked.Increment(ref failedNotifications);
            autoFailures.Enqueue(failure.Message);
        };
        return service;
    }
    async Task Configure(string url = manifestUrl, string? configuredKey = null) =>
        await File.WriteAllTextAsync(configPath, JsonSerializer.Serialize(new { manifest_url = url, public_key = configuredKey ?? publicKey }));

    using (var service = Create())
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "disabled" && handler.Calls == 0, "missing config never networks");
        await Configure("");
        await service.CheckOnceAsync();
        Assert(service.Status == "disabled" && handler.Calls == 0, "empty config never networks");
        await Configure("http://github.com/updates.json");
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && handler.Calls == 0, "unsafe config rejected before network");
        await Configure();
        await service.CheckOnceAsync();
        Assert(service.Status == "available" && notifications == 1, "verified update notifies");
        await service.CheckOnceAsync();
        Assert(notifications == 1, "same version notification deduplicated");
    }
    var savedState = await File.ReadAllTextAsync(statePath);
    async Task ErrorCase(byte[] body, string label, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json")
    {
        var transport = new FakeHandler { Body = body, ResponseStatus = status, MediaType = mediaType };
        using var service = Create(transport);
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && notifications == 1, label);
        Assert(await File.ReadAllTextAsync(statePath) == savedState, label + " preserves state");
    }
    await ErrorCase(Envelope(4), "rollback rejected after service restart");
    await ErrorCase(Envelope(5, "3.0.0"), "same sequence changed digest rejected");
    await ErrorCase(Envelope(6, badRelease: true), "invalid signature cannot advance state");
    await ErrorCase(Envelope(6), "redirect response rejected", HttpStatusCode.Redirect);
    await ErrorCase(Envelope(6), "wrong content type rejected", mediaType: "text/html");
    await ErrorCase(new byte[SignedUpdateManifest.MaxBytes + 1], "oversized response rejected");
    using (var service = Create(new FakeHandler { Body = Envelope(6, platform: "windows") }))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "current" && notifications == 1, "windows-only release never prompts Android");
    }
    await File.WriteAllTextAsync(statePath, "{}");
    using (var service = Create(new FakeHandler { Body = Envelope(7) }))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && notifications == 1, "corrupted state fails closed");
    }
    var foreignState = JsonNode.Parse(savedState)!;
    foreignState["key"] = new string('0', 64);
    await File.WriteAllTextAsync(statePath, foreignState.ToJsonString());
    using (var service = Create(new FakeHandler { Body = Envelope(7) }))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && notifications == 1, "persisted signing key change fails closed");
    }
    File.Delete(statePath);

    // Anyone able to write updates.json must not be able to swap the trust anchor.
    var attackerKey = PublicKeyBlob(ECDsa.Create(ECCurve.NamedCurves.nistP256));
    var callsBefore = handler.Calls;
    await Configure(configuredKey: attackerKey);
    using (var pinnedService = Create())
    {
        await pinnedService.CheckOnceAsync();
        Assert(pinnedService.Status == "key-mismatch" && handler.Calls == callsBefore,
            "configured key must match the pinned key");
    }
    await Configure();

    // ── Bundled updates.json is the config source; AppData overrides it; neither moves the anchor ──
    File.Delete(configPath);
    if (File.Exists(statePath)) File.Delete(statePath);
    var bundledConfig = JsonSerializer.SerializeToUtf8Bytes(new { manifest_url = manifestUrl, public_key = publicKey });
    var bundledTransport = new FakeHandler { Body = Envelope(20, "2.0.0") };
    using (var service = Create(bundledTransport, _ => Task.FromResult<byte[]?>(bundledConfig)))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "available" && bundledTransport.Calls == 1 && File.Exists(statePath),
            "bundled updates.json is used when AppData has none and still persists rollback state under AppData");
    }

    await Configure(configuredKey: attackerKey);
    var overrideTransport = new FakeHandler { Body = Envelope(21, "2.0.1") };
    using (var service = Create(overrideTransport, _ => Task.FromResult<byte[]?>(bundledConfig)))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "key-mismatch" && overrideTransport.Calls == 0,
            "AppData updates.json overrides the bundled config (and is still pinned)");
    }

    File.Delete(configPath);
    var attackerBundled = JsonSerializer.SerializeToUtf8Bytes(new { manifest_url = manifestUrl, public_key = attackerKey });
    var attackerTransport = new FakeHandler { Body = Envelope(21, "2.0.1") };
    using (var service = Create(attackerTransport, _ => Task.FromResult<byte[]?>(attackerBundled)))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "key-mismatch" && attackerTransport.Calls == 0,
            "bundled config cannot swap the pinned trust anchor");
    }

    var missingTransport = new FakeHandler { Body = Envelope(21, "2.0.1") };
    using (var service = Create(missingTransport, _ => Task.FromResult<byte[]?>(null)))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "disabled" && missingTransport.Calls == 0, "missing bundled config disables checks without networking");
    }

    var corruptTransport = new FakeHandler { Body = Envelope(21, "2.0.1") };
    using (var service = Create(corruptTransport, _ => Task.FromResult<byte[]?>(Encoding.UTF8.GetBytes("{not json"))))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && corruptTransport.Calls == 0, "corrupt bundled config fails closed");
    }
    await Configure();
    if (File.Exists(statePath)) File.Delete(statePath);

    // Foreground loop cancellation / resume (existing security assertions). Auto-update is switched
    // off for this section so the resumed pass only checks; the download tests below restore the
    // default-on preference. (Otherwise the resumed pass would race a background auto-download.)
    using (var preference = Create()) preference.SetAutoUpdate(false);
    var blocking = new FakeHandler { Block = true };
    using (var service = Create(blocking))
    {
        var baselineNotifications = notifications;
        service.StartForeground();
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.StartForeground();
        Assert(blocking.Calls == 1, "duplicate foreground activation keeps one loop");
        service.StopForeground();
        await blocking.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(notifications == baselineNotifications && !File.Exists(statePath),
            "background cancels HTTP without notification or persistence");
        blocking.Block = false;
        blocking.Body = Envelope(8);
        service.StartForeground();
        await blocking.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 100 && notifications == baselineNotifications; i++) await Task.Delay(20);
        Assert(notifications == baselineNotifications + 1, "foreground resume restarts checking");
        service.StopForeground();
    }
    File.Delete(prefsPath);

    // ── Download: 302 -> 200, streamed hash verification, staging, progress ─────────────────────
    var apkBytes = new byte[4096];
    for (var i = 0; i < apkBytes.Length; i++) apkBytes[i] = (byte)(i * 31 % 251);
    var apkSha = Convert.ToHexString(SHA256.HashData(apkBytes)).ToLowerInvariant();
    var staged200 = UpdateDownloader.StagedPath(directory, "2.0.0", apkSha);

    {
        var manifest = Envelope(sequence: 21, version: "2.0.0", releaseSha256: apkSha);
        var transport = new RouteHandler();
        transport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(manifest);
            if (url == apkUrl) return RedirectResponse("https://github.com/releases/redirected.apk");
            if (url == "https://github.com/releases/redirected.apk") return ApkResponse(apkBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        var progress = new List<UpdateDownloadProgress>();
        using (var service = Create(transport))
        {
            service.DownloadProgress += (_, p) => progress.Add(p);
            var beforeNotifications = notifications;
            var beforeReady = readyNotifications;
            var beforeFailed = failedNotifications;
            await service.CheckAndDownloadAsync();
            Assert(service.Status == "available" && notifications == beforeNotifications + 1,
                "302->200: check finds the signed android release");
            Assert(service.ReadyVersion == "2.0.0" && service.ReadyPath == staged200 && readyNotifications == beforeReady + 1,
                "302->200: verified APK is staged and announced ready");
            Assert(File.Exists(staged200) && (await File.ReadAllBytesAsync(staged200)).SequenceEqual(apkBytes),
                "302->200: staged file content matches the download");
            Assert(!service.IsDownloading && service.LastError is null && failedNotifications == beforeFailed,
                "302->200: download completes cleanly with auto-update on");
            Assert(transport.Urls.Count(u => u == apkUrl) == 1 &&
                   transport.Urls.Count(u => u == "https://github.com/releases/redirected.apk") == 1 &&
                   transport.Urls.IndexOf(apkUrl) < transport.Urls.IndexOf("https://github.com/releases/redirected.apk"),
                "302->200: redirect followed manually, target requested after the original URL");
            Assert(progress.Count > 0 && progress[^1].BytesReceived == apkBytes.Length &&
                   progress[^1].TotalBytes == apkBytes.Length,
                "302->200: progress reaches the final byte count");
        }

        // A new service instance (e.g. next app launch) adopts the verified staged APK: no APK
        // request, no "available" download announcement, and the install prompt fires once.
        var reuseTransport = new RouteHandler();
        reuseTransport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(manifest);
            if (url == apkUrl) return ApkResponse(apkBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(reuseTransport))
        {
            var beforeNotifications = notifications;
            var beforeReady = readyNotifications;
            await service.CheckOnceAsync();
            Assert(service.ReadyPath == staged200 && readyNotifications == beforeReady + 1 && notifications == beforeNotifications,
                "valid staged APK is adopted on check without announcing a download");
            Assert(reuseTransport.Calls == 1, "adopting a valid staged APK makes no APK request");
            await service.DownloadAsync();
            Assert(reuseTransport.Calls == 1 && readyNotifications == beforeReady + 1,
                "DownloadAsync reuses the valid staged APK without a second request or prompt");
        }
    }

    // ── Hash mismatch: temp file discarded, nothing ready, readable error ───────────────────────
    {
        var manifest = Envelope(sequence: 22, version: "2.0.1", releaseSha256: new string('b', 64));
        var transport = new RouteHandler();
        transport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(manifest);
            if (url == apkUrl) return ApkResponse(apkBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(transport))
        {
            var beforeFailed = failedNotifications;
            await service.CheckOnceAsync();
            UpdateDownloadException? error = null;
            try { await service.DownloadAsync(); }
            catch (UpdateDownloadException ex) { error = ex; }
            Assert(error is not null && error.Message.Contains("SHA-256"), "hash mismatch throws a readable error");
            Assert(service.ReadyPath is null && !service.IsReady && service.LastError is not null &&
                   service.LastError.Contains("SHA-256"),
                "hash mismatch never marks the update ready");
            Assert(!Directory.Exists(updatesDirectory) || !Directory.EnumerateFiles(updatesDirectory).Any(),
                "hash mismatch leaves no ready APK and no .part file");
            Assert(failedNotifications == beforeFailed,
                "manual download failure is not reported as an automatic failure (the card reports it)");
        }

        using (var service = Create(transport))
        {
            var beforeFailed = failedNotifications;
            await service.CheckAndDownloadAsync();
            Assert(failedNotifications == beforeFailed + 1 &&
                   autoFailures.LastOrDefault() is { } message && message.Contains("SHA-256"),
                "automatic download failure is reported once with the readable reason");
            Assert(service.Status == "available" && service.ReadyPath is null,
                "automatic download failure keeps the candidate available for a retry");
        }
    }

    // ── Redirect safety: http / localhost / loopback targets are never requested ────────────────
    {
        var manifest = Envelope(sequence: 23, version: "2.0.2", releaseSha256: apkSha);
        foreach (var (target, label) in new[]
                 {
                     ("http://github.com/releases/app.apk", "http"),
                     ("https://localhost/releases/app.apk", "localhost"),
                     ("https://127.0.0.1/releases/app.apk", "loopback IP"),
                 })
        {
            var transport = new RouteHandler();
            transport.Responder = request =>
            {
                var url = request.RequestUri!.ToString();
                if (url == manifestUrl) return JsonResponse(manifest);
                if (url == apkUrl) return RedirectResponse(target);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            };
            using var service = Create(transport);
            await service.CheckOnceAsync();
            UpdateDownloadException? error = null;
            try { await service.DownloadAsync(); }
            catch (UpdateDownloadException ex) { error = ex; }
            Assert(error is not null && error.Message.Contains("HTTPS"), $"redirect to {label} is rejected as unsafe");
            Assert(transport.Urls.Count(u => u != manifestUrl) == 1 && !transport.Urls.Contains(target),
                $"redirect to {label} never requests the unsafe target");
            Assert(service.ReadyPath is null && (!Directory.Exists(updatesDirectory) || !Directory.EnumerateFiles(updatesDirectory).Any()),
                $"redirect to {label} leaves no staged file");
        }
    }

    // ── Redirect limit: the sixth redirect is refused, exactly five are followed ────────────────
    {
        var tooMany = Envelope(sequence: 24, version: "2.0.4", releaseUrl: "https://github.com/r0", releaseSha256: apkSha);
        var transport = new RouteHandler();
        transport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(tooMany);
            var match = Regex.Match(url, @"\Ahttps://github\.com/r(\d+)\z");
            if (match.Success)
            {
                var index = int.Parse(match.Groups[1].Value);
                return RedirectResponse($"https://github.com/r{index + 1}");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(transport))
        {
            await service.CheckOnceAsync();
            UpdateDownloadException? error = null;
            try { await service.DownloadAsync(); }
            catch (UpdateDownloadException ex) { error = ex; }
            Assert(error is not null && error.Message.Contains("重定向次数过多"), "sixth redirect is refused");
            Assert(transport.Urls.Count(u => u.StartsWith("https://github.com/r", StringComparison.Ordinal)) == 6,
                "the sixth redirect target is never requested (r0..r5 only)");
        }

        var five = Envelope(sequence: 25, version: "2.0.5", releaseUrl: "https://github.com/c0", releaseSha256: apkSha);
        var fiveTransport = new RouteHandler();
        fiveTransport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(five);
            var match = Regex.Match(url, @"\Ahttps://github\.com/c(\d+)\z");
            if (!match.Success) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var index = int.Parse(match.Groups[1].Value);
            return index < 5 ? RedirectResponse($"https://github.com/c{index + 1}") : ApkResponse(apkBytes);
        };
        using (var service = Create(fiveTransport))
        {
            await service.CheckAndDownloadAsync();
            Assert(service.ReadyVersion == "2.0.5" && File.Exists(UpdateDownloader.StagedPath(directory, "2.0.5", apkSha)),
                "five redirects are followed and the APK is verified");
            Assert(fiveTransport.Urls.Count(u => u.StartsWith("https://github.com/c", StringComparison.Ordinal)) == 6,
                "exactly five redirects means six requests (c0..c5)");
        }
    }

    // ── Size cap: declared Content-Length and mid-stream overflow are both rejected ─────────────
    {
        var manifest = Envelope(sequence: 26, version: "2.0.6", releaseSha256: apkSha);
        var transport = new RouteHandler();
        transport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(manifest);
            if (url == apkUrl) return ApkResponse(apkBytes, declaredLength: UpdateDownloader.MaxApkBytes + 1);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(transport))
        {
            await service.CheckOnceAsync();
            UpdateDownloadException? error = null;
            try { await service.DownloadAsync(); }
            catch (UpdateDownloadException ex) { error = ex; }
            Assert(error is not null && error.Message.Contains("超过大小上限"), "declared Content-Length over 300 MB is rejected");
            Assert(service.ReadyPath is null && (!Directory.Exists(updatesDirectory) || !Directory.EnumerateFiles(updatesDirectory).Any()),
                "oversized declared response leaves no staged file");
        }

        var smallManifest = Envelope(sequence: 27, version: "2.0.7", releaseSha256: apkSha);
        var smallTransport = new RouteHandler();
        smallTransport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(smallManifest);
            if (url == apkUrl) return ApkResponse(apkBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(smallTransport, maxDownloadBytes: 1024))
        {
            await service.CheckOnceAsync();
            UpdateDownloadException? error = null;
            try { await service.DownloadAsync(); }
            catch (UpdateDownloadException ex) { error = ex; }
            Assert(error is not null && error.Message.Contains("超过大小上限"), "stream that exceeds the cap is stopped");
            Assert(service.ReadyPath is null && (!Directory.Exists(updatesDirectory) || !Directory.EnumerateFiles(updatesDirectory).Any()),
                "oversized stream leaves no staged APK and no .part file");
        }
    }

    // ── Cancellation: partial file removed, state not ready, flag cleared ──────────────────────
    {
        var manifest = Envelope(sequence: 28, version: "2.0.8", releaseSha256: apkSha);
        var blockingApk = new BlockingApkHandler(manifest, apkUrl);
        using (var service = Create(blockingApk))
        {
            await service.CheckOnceAsync();
            using var cancellation = new CancellationTokenSource();
            var download = service.DownloadAsync(cancellation.Token);
            await blockingApk.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            var cancelled = false;
            try { await download; }
            catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled, "cancelling a download throws OperationCanceledException");
            await blockingApk.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(!service.IsDownloading && service.ReadyPath is null, "cancelled download is not ready and clears the busy flag");
            Assert(service.LastError is not null && service.LastError.Contains("取消"), "cancelled download records a readable status");
            Assert(!Directory.Exists(updatesDirectory) || !Directory.EnumerateFiles(updatesDirectory).Any(),
                "cancelled download leaves no staged APK and no .part file");
        }
    }

    // ── Stalled downloads fail visibly instead of hanging "downloading" forever ─────────────────
    {
        var stalledHeaders = new BlockingApkHandler([], apkUrl);
        using var downloader = new UpdateDownloader(stalledHeaders, responseHeadersTimeout: TimeSpan.FromMilliseconds(150));
        var timeoutDirectory = Path.Combine(directory, "header-timeout");
        UpdateDownloadException? error = null;
        try { await downloader.DownloadAsync(apkUrl, "2.0.0", apkSha, timeoutDirectory); }
        catch (UpdateDownloadException ex) { error = ex; }
        Assert(error is not null && error.Message.Contains("没有响应"), "stalled response headers fail with a readable timeout");
        Assert(!Directory.Exists(Path.Combine(timeoutDirectory, "updates")) ||
               !Directory.EnumerateFiles(Path.Combine(timeoutDirectory, "updates")).Any(),
            "header timeout leaves no staged APK and no .part file");
    }
    {
        var stalling = new RouteHandler();
        stalling.Responder = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream(new byte[100])) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return response;
        };
        using var downloader = new UpdateDownloader(stalling, readIdleTimeout: TimeSpan.FromMilliseconds(150));
        var timeoutDirectory = Path.Combine(directory, "read-timeout");
        UpdateDownloadException? error = null;
        try { await downloader.DownloadAsync(apkUrl, "2.0.0", apkSha, timeoutDirectory); }
        catch (UpdateDownloadException ex) { error = ex; }
        Assert(error is not null && error.Message.Contains("长时间没有收到数据"), "stalled body read fails with a readable timeout");
        Assert(!Directory.Exists(Path.Combine(timeoutDirectory, "updates")) ||
               !Directory.EnumerateFiles(Path.Combine(timeoutDirectory, "updates")).Any(),
            "read timeout leaves no staged APK and no .part file");
    }

    // ── Auto-update preference: default on, persisted, off still allows manual check/download ───
    {
        using (var service = Create())
        {
            Assert(service.AutoUpdateEnabled, "auto-update defaults to on");
            service.SetAutoUpdate(false);
            Assert(!service.AutoUpdateEnabled && File.Exists(prefsPath), "auto-update preference is persisted under AppData");
        }
        using (var service = Create())
        {
            Assert(!service.AutoUpdateEnabled, "auto-update preference survives a restart");
        }

        var manualManifest = Envelope(sequence: 29, version: "2.0.9", releaseSha256: apkSha);
        var manualTransport = new RouteHandler();
        manualTransport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(manualManifest);
            if (url == apkUrl) return ApkResponse(apkBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(manualTransport))
        {
            var beforeAvailable = notifications;
            var beforeReady = readyNotifications;
            await service.CheckAndDownloadAsync();
            Assert(service.Status == "available" && notifications == beforeAvailable + 1 && service.ReadyPath is null,
                "auto-update off: the pass still finds and announces the new version");
            Assert(manualTransport.Urls.All(u => u == manifestUrl), "auto-update off: the foreground pass does not download");
            await service.DownloadAsync();
            var staged = UpdateDownloader.StagedPath(directory, "2.0.9", apkSha);
            Assert(service.ReadyPath == staged && File.Exists(staged) && readyNotifications == beforeReady + 1,
                "auto-update off: manual download still verifies and becomes ready");
            service.SetAutoUpdate(true);
            Assert(service.AutoUpdateEnabled, "auto-update can be switched back on");
        }

        var autoManifest = Envelope(sequence: 30, version: "2.1.0", releaseSha256: apkSha);
        var autoTransport = new RouteHandler();
        autoTransport.Responder = request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == manifestUrl) return JsonResponse(autoManifest);
            if (url == apkUrl) return ApkResponse(apkBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        using (var service = Create(autoTransport))
        {
            await service.CheckAndDownloadAsync();
            var staged = UpdateDownloader.StagedPath(directory, "2.1.0", apkSha);
            Assert(service.ReadyVersion == "2.1.0" && service.ReadyPath == staged && File.Exists(staged),
                "auto-update on: a foreground pass downloads and verifies without a manual tap");
            Assert(autoTransport.Urls.Count(u => u == apkUrl) == 1, "auto-update on: the APK is fetched once per pass");

            // The install prompt re-hashes the staged file before opening the system installer.
            var stagedBytes = await File.ReadAllBytesAsync(staged);
            var tamperedStaged = new byte[stagedBytes.Length + 1];
            Array.Copy(stagedBytes, tamperedStaged, stagedBytes.Length);
            tamperedStaged[^1] = 0x5A;
            await File.WriteAllBytesAsync(staged, tamperedStaged);
            Assert(!await service.VerifyReadyAsync(), "pre-install re-hash rejects a staged APK replaced after download");
            await File.WriteAllBytesAsync(staged, stagedBytes);
            Assert(await service.VerifyReadyAsync(), "pre-install re-hash accepts the original signed APK");
            await File.WriteAllBytesAsync(staged, tamperedStaged);
            service.DiscardReady();
            Assert(!service.IsReady && service.ReadyPath is null && service.LastError is not null,
                "a failed pre-install hash check discards the staged update so it cannot be installed");
        }
        Assert(File.Exists(prefsPath), "auto-update preference file exists after re-enabling");
    }

    // ── Downloader-level reuse and initial-URL validation (no network on unsafe input) ─────────
    {
        var reuseDirectory = Path.Combine(directory, "downloader-reuse");
        var stagedPath = UpdateDownloader.StagedPath(reuseDirectory, "2.0.0", apkSha);
        Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
        await File.WriteAllBytesAsync(stagedPath, apkBytes);
        using var counting = new CountingHandler();
        using var downloader = new UpdateDownloader(counting);
        var progress = new List<UpdateDownloadProgress>();
        var outcome = await downloader.DownloadAsync(apkUrl, "2.0.0", apkSha, reuseDirectory, new SyncProgress(progress.Add));
        Assert(outcome.Reused && outcome.Path == stagedPath && outcome.Bytes == apkBytes.Length && counting.Calls == 0,
            "downloader reuses an already hash-valid staged APK without touching the network");
        Assert(progress.Count > 0 && progress[^1].BytesReceived == apkBytes.Length && progress[^1].TotalBytes == apkBytes.Length,
            "reused APK reports completion progress");
    }
    {
        using var counting = new CountingHandler();
        using var downloader = new UpdateDownloader(counting);
        UpdateDownloadException? error = null;
        try
        {
            await downloader.DownloadAsync("http://github.com/releases/app.apk", "2.0.0", apkSha,
                Path.Combine(directory, "unsafe-url"));
        }
        catch (UpdateDownloadException ex) { error = ex; }
        Assert(error is not null && error.Message.Contains("HTTPS") && counting.Calls == 0,
            "downloader rejects a non-HTTPS URL before any request");
    }
}
finally { Directory.Delete(directory, true); }
Console.WriteLine($"All {checks} checks passed.");

sealed class FakeHandler : HttpMessageHandler
{
    public byte[] Body { get; set; } = [];
    public HttpStatusCode ResponseStatus { get; set; } = HttpStatusCode.OK;
    public string MediaType { get; set; } = "application/json";
    public volatile bool Block;
    public int Calls;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        Entered.TrySetResult();
        if (Block)
        {
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
        }
        var response = new HttpResponseMessage(ResponseStatus) { Content = new ByteArrayContent(Body) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(MediaType);
        Completed.TrySetResult();
        return response;
    }
}

/// <summary>Routes requests by URL so one handler can serve both the manifest and the APK.</summary>
sealed class RouteHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
        _ => new HttpResponseMessage(HttpStatusCode.NotFound);
    public int Calls;
    public List<string> Urls { get; } = new();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        lock (Urls) Urls.Add(request.RequestUri!.ToString());
        return Task.FromResult(Responder(request));
    }
}

/// <summary>Serves the manifest, then blocks the APK request until the caller cancels.</summary>
sealed class BlockingApkHandler : HttpMessageHandler
{
    private readonly byte[] _manifest;
    private readonly string _apkUrl;
    public BlockingApkHandler(byte[] manifest, string apkUrl)
    {
        _manifest = manifest;
        _apkUrl = apkUrl;
    }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int ApkRequests;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.ToString() == _apkUrl)
        {
            Interlocked.Increment(ref ApkRequests);
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
        }
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_manifest) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return response;
    }
}

/// <summary>Counts calls and always fails; used to prove a code path never touched the network.</summary>
sealed class CountingHandler : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}

sealed class SyncProgress : IProgress<UpdateDownloadProgress>
{
    private readonly Action<UpdateDownloadProgress> _report;
    public SyncProgress(Action<UpdateDownloadProgress> report) => _report = report;
    public void Report(UpdateDownloadProgress value) => _report(value);
}

/// <summary>Returns a few prefix bytes, then stalls until the read token is cancelled.</summary>
sealed class StallingStream : Stream
{
    private readonly byte[] _prefix;
    private int _offset;
    public StallingStream(byte[] prefix) => _prefix = prefix;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_offset < _prefix.Length)
        {
            var count = Math.Min(buffer.Length, _prefix.Length - _offset);
            _prefix.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return count;
        }
        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        return 0;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
