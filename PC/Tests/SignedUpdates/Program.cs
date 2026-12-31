using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyAiAssistant.Services;
using System.Security.Cryptography;

var now = DateTimeOffset.UtcNow;
using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var publicKey = PublicKeyBlob(signingKey);

static string PublicKeyBlob(ECDsa key)
{
    var parameters = key.ExportParameters(includePrivateParameters: false);
    var blob = new byte[SignedUpdateManifest.PublicKeyBytes];
    blob[0] = 0x04;
    parameters.Q.X!.CopyTo(blob, 1);
    parameters.Q.Y!.CopyTo(blob, 33);
    return Convert.ToBase64String(blob);
}

static string Sign(ECDsa key, byte[] message) => Convert.ToBase64String(
    key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}
byte[] Canonical(JsonNode node, string? omit = null)
{
    using var document = JsonDocument.Parse(node.ToJsonString());
    return SignedUpdateManifest.Canonical(document.RootElement, omit);
}
void SignEnvelope(JsonObject envelope, ECDsa? key = null)
{
    envelope["signature"] = Sign(key ?? signingKey, Canonical(envelope["manifest"]!));
}
JsonObject Envelope(long sequence = 2, string version = "2.1.0", DateTimeOffset? expires = null, ECDsa? key = null,
    string? sha256 = null, string? url = null, bool includeUbuntu = false, string? ubuntuSha256 = null, string? ubuntuUrl = null)
{
    var release = new JsonObject
    {
        ["platform"] = "windows", ["version"] = version,
        ["url"] = url ?? "https://downloads.fairyai.com/FairyAI.exe", ["sha256"] = sha256 ?? new string('a', 64)
    };
    release["signature"] = Sign(key ?? signingKey, Canonical(release));
    var releases = new JsonArray(release);
    if (includeUbuntu)
    {
        var ubuntu = new JsonObject
        {
            ["platform"] = "ubuntu", ["version"] = version,
            ["url"] = ubuntuUrl ?? "https://downloads.fairyai.com/FairyAI-Linux-2.1.0-linux-x64.tar.gz",
            ["sha256"] = ubuntuSha256 ?? new string('c', 64)
        };
        ubuntu["signature"] = Sign(key ?? signingKey, Canonical(ubuntu));
        releases.Add(ubuntu);
    }
    var manifest = new JsonObject
    {
        ["schemaVersion"] = 1, ["sequence"] = sequence,
        ["issuedAt"] = now.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
        ["expiresAt"] = (expires ?? now.AddDays(1)).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
        ["releases"] = releases
    };
    var envelope = new JsonObject { ["manifest"] = manifest };
    SignEnvelope(envelope, key);
    return envelope;
}
byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());
HttpResponseMessage BytesResponse(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
HttpResponseMessage RedirectResponse(string location)
{
    var response = new HttpResponseMessage(HttpStatusCode.Found);
    response.Headers.Location = new Uri(location, UriKind.Absolute);
    return response;
}
void Reject(JsonObject envelope, string name)
{
    var rejected = false;
    try { SignedUpdateManifest.Verify(Bytes(envelope), publicKey, now); }
    catch (Exception) { rejected = true; }
    Assert(rejected, name);
}
var valid = Envelope();
Assert(SignedUpdateManifest.Verify(Bytes(valid), publicKey, now).WindowsVersion == "2.1.0", "a real signature validates");
valid["releases"] = new JsonArray(new JsonObject { ["version"] = "999.0" });
Assert(SignedUpdateManifest.Verify(Bytes(valid), publicKey, now).WindowsVersion == "2.1.0", "ignore unsigned top-level releases");
var tampered = Envelope();
tampered["manifest"]!["sequence"] = 3;
Reject(tampered, "envelope tamper");
tampered = Envelope();
tampered["manifest"]!["releases"]![0]!["version"] = "9.0.0";
SignEnvelope(tampered);
Reject(tampered, "entry tamper even with valid envelope signature");
Reject(Envelope(expires: now.AddMinutes(-1)), "expired");
tampered = Envelope();
tampered["manifest"]!["issuedAt"] = now.AddMinutes(2).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
SignEnvelope(tampered);
Reject(tampered, "future issuance");
Reject(Envelope(expires: now.AddDays(91)), "excess lifetime");
using (var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)) Reject(Envelope(key: wrongKey), "wrong key");
tampered = Envelope();
tampered["manifest"]!["releases"]![0]!["url"] = "http://downloads.fairyai.com/app.exe";
SignEnvelope(tampered);
Reject(tampered, "unsafe release URL");
tampered = Envelope(sequence: SignedUpdateManifest.MaxSequence + 1);
Reject(tampered, "unsafe integer");
try
{
    using var duplicate = SignedUpdateManifest.Parse(Encoding.UTF8.GetBytes("{\"a\":1,\"a\":2}"));
    throw new Exception("duplicate JSON accepted");
}
catch (InvalidDataException) { checks++; }
using (var canonicalDocument = JsonDocument.Parse("{\"z\":\"汉字<&/\",\"a\":1}"))
    Assert(Encoding.UTF8.GetString(SignedUpdateManifest.Canonical(canonicalDocument.RootElement)) == "{\"a\":1,\"z\":\"汉字<&/\"}", "JS-compatible string canonicalization");
Assert(SignedUpdateService.IsNewer("2.0.0", "2.0.0.0") == false, "normalized version equality");
Assert(SignedUpdateService.IsNewer("2.1.0", "2.0.0.0") == true, "newer version");
Assert(SignedUpdateService.IsNewer("2.1.0-preview", "2.0") == true, "prerelease compares by its core version");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0-alpha.1") == true, "alpha.2 is newer than alpha.1");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.10", "3.0.0-alpha.2") == true, "numeric prerelease identifiers compare numerically");
Assert(SignedUpdateService.IsNewer("3.0.0-beta.1", "3.0.0-alpha.9") == true, "beta is newer than alpha");
Assert(SignedUpdateService.IsNewer("3.0.0", "3.0.0-rc.1") == true, "stable is newer than its prerelease");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.2", "3.0.0") == false, "prerelease is older than stable");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.01", "3.0.0-alpha.1") is null, "numeric prerelease leading zero fails closed");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.1", "3.0.0-alpha.1") == false, "same prerelease is not newer");
Assert(SignedUpdateService.IsNewer("3.0.0-alpha.1", "3.0.0.0") == false, "manifest alpha.1 is not newer than the assembly's 3.0.0.0");
Assert(SignedUpdateService.CheckInterval == TimeSpan.FromHours(6), "six-hour interval");

// ── Public label 仙灵  alpha 3 vs the technical update version ─────────────────────────────────
Assert(ProductVersion.Display == "仙灵  alpha 3" && ProductVersion.Display.Split(' ').Length == 4 &&
       ProductVersion.Display.Contains("仙灵  alpha ", StringComparison.Ordinal),
    "the public label is 仙灵  alpha 3 with the two spaces required by the product owner");
Assert(ProductVersion.DisplayFor(ProductVersion.Technical) == ProductVersion.Display,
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

// The shipped UI and installer must show the public label, while the update service and package
// names keep the technical SemVer. This is a source-coupled check because the WPF window reads the
// label at runtime; it fails if someone reintroduces `v{technical}` in the visible strings.
static string RepoRoot()
{
    foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
    {
        var directory = new DirectoryInfo(Path.GetFullPath(start));
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PC", "Installer", "FairyAI_Setup.iss")) &&
                File.Exists(Path.Combine(directory.FullName, "PC", "Services", "ProductVersion.cs")) &&
                File.Exists(Path.Combine(directory.FullName, "PC", "Directory.Build.props")))
                return directory.FullName;
            directory = directory.Parent;
        }
    }
    throw new Exception("repository root not found");
}
var root = RepoRoot();
var pcProps = File.ReadAllText(Path.Combine(root, "PC", "Directory.Build.props"));
Assert(pcProps.Contains("<Version>3.0.0-alpha.3</Version>", StringComparison.Ordinal) &&
       pcProps.Contains("<InformationalVersion>仙灵  alpha 3</InformationalVersion>", StringComparison.Ordinal) &&
       pcProps.Contains("<IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>", StringComparison.Ordinal),
    "PC props show the public label 仙灵  alpha 3 in file properties while keeping technical Version 3.0.0-alpha.3");
Assert(ProductVersion.Technical == "3.0.0-alpha.3" &&
       pcProps.Contains($"<Version>{ProductVersion.Technical}</Version>", StringComparison.Ordinal) &&
       pcProps.Contains("<AssemblyVersion>3.0.0.0</AssemblyVersion>", StringComparison.Ordinal),
    "the update comparison constant is the technical SemVer 3.0.0-alpha.3, distinct from AssemblyVersion 3.0.0.0");
var appSource = File.ReadAllText(Path.Combine(root, "PC", "App.xaml.cs"));
var windowSource = File.ReadAllText(Path.Combine(root, "PC", "Windows", "UpdateWindow.xaml.cs"));
Assert(appSource.Contains("ProductVersion.DisplayFor(version)", StringComparison.Ordinal) &&
       appSource.Contains("new SignedUpdateService(ProductVersion.Technical)", StringComparison.Ordinal) &&
       appSource.Contains("LogEvent(\"APP_START\", $\"{ProductVersion.Display} started\")", StringComparison.Ordinal) &&
       windowSource.Contains("ProductVersion.DisplayFor(service.CurrentVersion)", StringComparison.Ordinal) &&
       windowSource.Contains("ProductVersion.DisplayFor(available)", StringComparison.Ordinal),
    "PC notifications, update window and audit log show the public label, while the update service receives the technical version");
Assert(!windowSource.Contains("v{service.CurrentVersion}", StringComparison.Ordinal) &&
       !windowSource.Contains("v{available}", StringComparison.Ordinal) &&
       !windowSource.Contains("当前版本 v", StringComparison.Ordinal),
    "the update window no longer prefixes the public version with v or shows the raw technical version");
var installerSource = File.ReadAllText(Path.Combine(root, "PC", "Installer", "FairyAI_Setup.iss"));
Assert(installerSource.Contains("#define MyAppVersion \"仙灵  alpha 3\"", StringComparison.Ordinal) &&
       installerSource.Contains("#define MyAppTechnicalVersion \"3.0.0-alpha.3\"", StringComparison.Ordinal) &&
       installerSource.Contains("OutputBaseFilename=FairyAI_Setup_{#MyAppTechnicalVersion}{#BuildSuffix}", StringComparison.Ordinal),
    "the Windows installer displays 仙灵  alpha 3 while keeping the technical asset name");
Assert(!installerSource.Contains("AppVersion={#MyAppVersion}\nOutputBaseFilename=FairyAI_Setup_{#MyAppVersion}", StringComparison.Ordinal),
    "the installer asset name must not use the non-ASCII display label");
// PC and Android must trust the same release key, and it must be a P-256 point (65 bytes).
// The old value here was the retired 32-byte Ed25519 key, which silently could never verify.
Assert(Convert.FromBase64String(PinnedUpdateKey.Base64).Length == SignedUpdateManifest.PublicKeyBytes,
    "pinned key is a 65-byte P-256 public point");
Assert(PinnedUpdateKey.Base64 == "BOC16NmPzF7hwqzYd/N3zuLxxZ73WgnXg9jRhXfNJaKJRgtoqbXnDn2Qsfd3UXB43UAXjrdra8fviS8VAV8LMG4=",
    "pinned key matches the Android pin and the release signing key");
var directory = Path.Combine(Path.GetTempPath(), "fairyai-updates-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
// The fallback test below writes this next to the test binaries; never inherit a stale copy.
var bundledConfig = Path.Combine(AppContext.BaseDirectory, "updates.json");
if (File.Exists(bundledConfig)) File.Delete(bundledConfig);
try
{
    var handler = new FakeHandler { Body = Bytes(Envelope()) };
    using (var service = new SignedUpdateService("2.0.0", directory, handler, publicKey))
    {
        await service.CheckOnceAsync();
        Assert(service.Status == "disabled" && handler.Requests == 0, "unconfigured performs no network");
        await File.WriteAllTextAsync(Path.Combine(directory, "updates.json"), JsonSerializer.Serialize(new
        {
            manifest_url = "http://updates.fairyai.com/api/releases", public_key = publicKey
        }));
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && handler.Requests == 0, "HTTP config performs no network");
        await File.WriteAllTextAsync(Path.Combine(directory, "updates.json"), JsonSerializer.Serialize(new
        {
            manifest_url = "https://updates.fairyai.com/api/releases", public_key = publicKey
        }));
        var notifications = 0;
        service.UpdateAvailable += _ => notifications++;
        await service.CheckOnceAsync();
        Assert(service.Status == "available" && notifications == 1 && File.Exists(Path.Combine(directory, "updates-state.json")), "persist before notification");
        await service.CheckOnceAsync();
        Assert(service.Status == "available" && notifications == 1, "identical manifest accepted without repeat notice");
        handler.Body = Bytes(Envelope(sequence: 1));
        await service.CheckOnceAsync();
        Assert(service.Status == "error" && notifications == 1, "reject rollback");
        handler.Body = Bytes(Envelope(version: "2.2.0"));
        await service.CheckOnceAsync();
        Assert(service.Status == "error", "reject same sequence different digest");
        handler.Body = Bytes(Envelope(sequence: 3, version: "2.2.0"));
        await service.CheckOnceAsync();
        Assert(service.Status == "available" && notifications == 2, "higher sequence accepted");
        handler.Code = HttpStatusCode.Redirect;
        await service.CheckOnceAsync();
        Assert(service.Status == "error", "redirect rejected");
        handler.Code = HttpStatusCode.OK;
        handler.Body = new byte[SignedUpdateManifest.MaxBytes + 1];
        await service.CheckOnceAsync();
        Assert(service.Status == "error", "oversized response rejected");
    }
    using (var restarted = new SignedUpdateService("2.0.0", directory, new FakeHandler { Body = Bytes(Envelope()) }, publicKey))
    {
        await restarted.CheckOnceAsync();
        Assert(restarted.Status == "error", "rollback protection survives restart");
    }
    using (var replacementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
    {
        await File.WriteAllTextAsync(Path.Combine(directory, "updates.json"), JsonSerializer.Serialize(new
        {
            manifest_url = "https://updates.fairyai.com/api/releases",
            public_key = PublicKeyBlob(replacementKey)
        }));
        using var changedKey = new SignedUpdateService("2.0.0", directory,
            new FakeHandler { Body = Bytes(Envelope(sequence: 4, key: replacementKey)) },
            PublicKeyBlob(replacementKey));
        await changedKey.CheckOnceAsync();
        Assert(changedKey.Status == "error", "key rotation requires explicit state reset");
    }
    await File.WriteAllTextAsync(Path.Combine(directory, "updates.json"), JsonSerializer.Serialize(new
    {
        manifest_url = "https://updates.fairyai.com/api/releases", public_key = publicKey
    }));
    await File.WriteAllTextAsync(Path.Combine(directory, "updates-state.json"), "{}");
    using (var damaged = new SignedUpdateService("2.0.0", directory, new FakeHandler { Body = Bytes(Envelope(sequence: 4)) }, publicKey))
    {
        await damaged.CheckOnceAsync();
        Assert(damaged.Status == "error", "damaged state fails closed");
    }
    var blocking = new BlockingHandler();
    using (var canceled = new SignedUpdateService("2.0.0", directory, blocking, publicKey))
    {
        var pending = canceled.CheckOnceAsync();
        await blocking.Started.Task;
        canceled.Dispose();
        try { await pending; throw new Exception("cancellation ignored"); }
        catch (OperationCanceledException) { checks++; }
    }

    // The installer puts updates.json next to the exe; AppData is only an optional override.
    // No AppData config must fall back to the bundled config and still reach the network.
    var fallbackDirectory = Path.Combine(Path.GetTempPath(), "fairyai-updates-fallback-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(fallbackDirectory);
    try
    {
        var bundledHandler = new FakeHandler { Body = Bytes(Envelope(sequence: 1)) };
        await File.WriteAllTextAsync(bundledConfig, JsonSerializer.Serialize(new
        {
            manifest_url = "https://updates.fairyai.com/api/releases", public_key = publicKey
        }));
        using var fallback = new SignedUpdateService("2.0.0", fallbackDirectory, bundledHandler, publicKey);
        await fallback.CheckOnceAsync();
        Assert(fallback.Status == "available" && bundledHandler.Requests == 1, "bundled config is read when AppData has none");
        Assert(File.Exists(Path.Combine(fallbackDirectory, "updates-state.json")), "fallback still writes rollback state to AppData");
    }
    finally
    {
        if (File.Exists(bundledConfig)) File.Delete(bundledConfig);
        Directory.Delete(fallbackDirectory, true);
    }

    // Anyone able to write updates.json must not be able to swap the trust anchor.
    using (var attackerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
    {
        await File.WriteAllTextAsync(Path.Combine(directory, "updates.json"), JsonSerializer.Serialize(new
        {
            manifest_url = "https://updates.fairyai.com/api/releases",
            public_key = PublicKeyBlob(attackerKey)
        }));
        var pinHandler = new FakeHandler { Body = Bytes(Envelope(sequence: 9, key: attackerKey)) };
        using var pinned = new SignedUpdateService("2.0.0", directory, pinHandler, publicKey);
        await pinned.CheckOnceAsync();
        Assert(pinned.Status == "key-mismatch" && pinHandler.Requests == 0, "configured key must match the pinned key");
    }
}
finally { Directory.Delete(directory, true); }

// ---------------------------------------------------------------- automatic updates
// The check/verify tests above stop at "a newer version exists". These cover the rest of the
// user-visible promise: exposing the signed release, downloading it, hashing it, adopting or
// replacing a staged file, and never launching anything that failed verification.
var autoRoot = Path.Combine(Path.GetTempPath(), "fairyai-auto-update-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(autoRoot);
try
{
    var artifact = Encoding.UTF8.GetBytes("fairyai-installer-fixture-2.1.0");
    var artifactSha = Convert.ToHexString(SHA256.HashData(artifact)).ToLowerInvariant();
    const string artifactUrl = "https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/download/v2.1.0/FairyAI_Setup_2.1.0.exe";
    async Task ConfigureDir(string dir)
    {
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "updates.json"), JsonSerializer.Serialize(new
        {
            manifest_url = "https://updates.fairyai.com/api/releases", public_key = publicKey
        }));
    }
    byte[] ArtifactEnvelope(string sha, string url = artifactUrl) =>
        Bytes(Envelope(sequence: 10, version: "2.1.0", sha256: sha, url: url));

    // Preferences: default on, persist, damaged file falls back to the default.
    var prefsDir = Path.Combine(autoRoot, "prefs");
    Assert(UpdatePreferenceStore.Load(prefsDir).AutoUpdate, "auto-update defaults on");
    Assert(UpdatePreferenceStore.Save(prefsDir, new UpdatePreferences { AutoUpdate = false }), "auto-update preference saves");
    Assert(!UpdatePreferenceStore.Load(prefsDir).AutoUpdate, "auto-update preference round-trips");
    await File.WriteAllTextAsync(Path.Combine(prefsDir, UpdatePreferenceStore.FileName), "{ broken");
    Assert(UpdatePreferenceStore.Load(prefsDir).AutoUpdate, "damaged preference file falls back to default on");

    // Full auto path: check, download, verify, reuse, tamper refusal, re-download, exit install.
    var autoDir = Path.Combine(autoRoot, "auto");
    await ConfigureDir(autoDir);
    var autoUpdates = Path.Combine(autoRoot, "auto-updates");
    var autoManifest = new FakeHandler { Body = ArtifactEnvelope(artifactSha) };
    var autoDownload = new ScriptedHandler().Then(_ => BytesResponse(artifact)).Then(_ => BytesResponse(artifact));
    var readyVersions = new List<string>();
    var plans = new List<UpdateInstallPlan>();
    (bool Ok, string Message) Launcher(UpdateInstallPlan plan) { plans.Add(plan); return (true, "launched"); }
    using (var autoService = new SignedUpdateService("2.0.0", autoDir, autoManifest, publicKey, autoUpdates, autoDownload, Launcher))
    {
        Assert(autoService.AutoUpdate, "service starts with auto-update on");
        autoService.UpdateReady += version => readyVersions.Add(version);
        await autoService.CheckOnceAsync();
        Assert(autoService.Status == "available" && autoService.AvailableVersion == "2.1.0", "check exposes the available version");
        Assert(autoService.AvailableRelease is { } release && release.Url == new Uri(artifactUrl) &&
               release.Sha256 == artifactSha && release.Platform == "windows", "signed release URL and SHA-256 are exposed");
        Assert(autoService.DownloadState == "idle" && !autoService.IsReady && autoDownload.Requests == 0,
            "checking alone never downloads or marks ready");
        Assert(await autoService.DownloadAsync() && autoService.IsReady && autoService.DownloadState == "ready",
            "download verifies and stages the installer");
        Assert(autoService.ReadyPath == Path.Combine(autoUpdates, "FairyAI_Setup_2.1.0.exe") && File.Exists(autoService.ReadyPath),
            "staged installer lives under the update directory");
        Assert((await File.ReadAllBytesAsync(autoService.ReadyPath!)).SequenceEqual(artifact), "staged bytes equal the signed artifact");
        Assert(readyVersions.Count == 1 && readyVersions[0] == "2.1.0", "ready fires once");
        Assert(autoService.DownloadedBytes == artifact.Length && autoService.DownloadTotal == artifact.Length,
            "download counters reflect the staged file");
        Assert(await autoService.DownloadAsync() && autoDownload.Requests == 1 && readyVersions.Count == 1,
            "a verified staged file is reused without downloading again");
        Assert(!Directory.EnumerateFiles(autoUpdates, "*.part-*").Any(), "successful download leaves no partial file");

        // A file changed after download must never be launched. The first refusal resets the
        // latch, so a fresh verified download can still be installed later.
        await File.WriteAllBytesAsync(autoService.ReadyPath!, [1, 2, 3]);
        Assert(!autoService.TryStartInstall(relaunch: false, quiet: true, out var tamperedMessage),
            "a tampered staged installer is refused");
        Assert(tamperedMessage.Contains("校验失败", StringComparison.Ordinal) && plans.Count == 0,
            "tampered installer never reaches the launcher");
        Assert(await autoService.DownloadAsync() && autoService.IsReady, "a tampered staged file is replaced by a fresh verified download");
        Assert(autoDownload.Requests == 2 && (await File.ReadAllBytesAsync(autoService.ReadyPath!)).SequenceEqual(artifact),
            "redownload restores the signed bytes");
        Assert(readyVersions.Count == 1, "a replacement download for the same version does not repeat the ready notice");

        Assert(autoService.TryStartInstallOnExit(out var exitMessage), "exit install starts for a ready verified update: " + exitMessage);
        Assert(plans.Count == 1 && plans[0].InstallerPath == autoService.ReadyPath && !plans[0].Relaunch && plans[0].Quiet &&
               plans[0].WaitForProcessId == Environment.ProcessId && plans[0].LogPath == Path.Combine(autoUpdates, "install.log"),
            "exit install is silent, waits for this process, and does not relaunch");
        Assert(plans[0].AppPath == (Environment.ProcessPath ?? ""), "the install plan records the running app for a possible relaunch");
        Assert(!autoService.TryStartInstall(relaunch: true, quiet: false, out var secondMessage) && plans.Count == 1,
            "install starts at most once");
        Assert(!autoService.TryStartInstallOnExit(out _) && plans.Count == 1, "exit install does not double-start");
        autoService.AutoUpdate = false;
        Assert(!autoService.AutoUpdate && !UpdatePreferenceStore.Load(autoDir).AutoUpdate,
            "auto-update choice is persisted by the service");
    }

    // A verified installer left by an earlier run is adopted without touching the network.
    var adoptDir = Path.Combine(autoRoot, "adopt");
    await ConfigureDir(adoptDir);
    var adoptUpdates = Path.Combine(autoRoot, "adopt-updates");
    Directory.CreateDirectory(adoptUpdates);
    var adoptTarget = Path.Combine(adoptUpdates, "FairyAI_Setup_2.1.0.exe");
    await File.WriteAllBytesAsync(adoptTarget, artifact);
    var adoptManifest = new FakeHandler { Body = ArtifactEnvelope(artifactSha) };
    var adoptDownload = new ScriptedHandler();
    var adoptReady = 0;
    using (var adoptService = new SignedUpdateService("2.0.0", adoptDir, adoptManifest, publicKey, adoptUpdates, adoptDownload))
    {
        adoptService.UpdateReady += _ => adoptReady++;
        await adoptService.CheckOnceAsync();
        Assert(adoptService.Status == "available" && adoptService.IsReady && adoptReady == 1,
            "a pre-existing verified installer is adopted without a download");
        Assert(adoptDownload.Requests == 0, "adoption uses no network");
        Assert(await adoptService.DownloadAsync() && adoptDownload.Requests == 0, "adopted update is reusable");
    }

    // A same-named but wrong staged file is removed and replaced by a verified download.
    var replaceDir = Path.Combine(autoRoot, "replace");
    await ConfigureDir(replaceDir);
    var replaceUpdates = Path.Combine(autoRoot, "replace-updates");
    Directory.CreateDirectory(replaceUpdates);
    var replaceTarget = Path.Combine(replaceUpdates, "FairyAI_Setup_2.1.0.exe");
    await File.WriteAllBytesAsync(replaceTarget, Encoding.UTF8.GetBytes("stale-or-tampered-installer"));
    var replaceDownload = new ScriptedHandler().Then(_ => BytesResponse(artifact));
    using (var replaceService = new SignedUpdateService("2.0.0", replaceDir, new FakeHandler { Body = ArtifactEnvelope(artifactSha) },
               publicKey, replaceUpdates, replaceDownload))
    {
        await replaceService.CheckOnceAsync();
        Assert(!replaceService.IsReady && replaceService.DownloadState == "idle", "a staged file with the wrong hash is not adopted");
        Assert(await replaceService.DownloadAsync() && replaceService.IsReady && replaceDownload.Requests == 1,
            "the wrong staged file triggers a fresh verified download");
        Assert((await File.ReadAllBytesAsync(replaceTarget)).SequenceEqual(artifact), "the replacement file is the signed artifact");
    }

    // Automatic updates off: still checks, manual download and restart install work, exit does not install.
    var manualDir = Path.Combine(autoRoot, "manual");
    await ConfigureDir(manualDir);
    UpdatePreferenceStore.Save(manualDir, new UpdatePreferences { AutoUpdate = false });
    var manualUpdates = Path.Combine(autoRoot, "manual-updates");
    var manualManifest = new FakeHandler { Body = ArtifactEnvelope(artifactSha) };
    var manualDownload = new ScriptedHandler().Then(_ => BytesResponse(artifact));
    var manualPlans = new List<UpdateInstallPlan>();
    (bool Ok, string Message) ManualLauncher(UpdateInstallPlan plan) { manualPlans.Add(plan); return (true, "launched"); }
    using (var manualService = new SignedUpdateService("2.0.0", manualDir, manualManifest, publicKey, manualUpdates, manualDownload, ManualLauncher))
    {
        Assert(!manualService.AutoUpdate, "off preference is loaded by the service");
        await manualService.CheckOnceAsync();
        Assert(manualService.Status == "available" && manualService.AvailableVersion == "2.1.0" && !manualService.IsReady,
            "manual mode still checks and reports the available version");
        Assert(!manualService.TryStartInstallOnExit(out var skipMessage) && skipMessage.Contains("自动更新已关闭", StringComparison.Ordinal) &&
               manualPlans.Count == 0, "exit install stays off when auto-update is off");
        Assert(await manualService.DownloadAsync() && manualService.IsReady && manualDownload.Requests == 1,
            "manual download still works when auto-update is off");
        Assert(!manualService.TryStartInstallOnExit(out _) && manualPlans.Count == 0,
            "a manually downloaded update is not installed on exit when auto-update is off");
        Assert(manualService.TryStartInstall(relaunch: true, quiet: false, out _) && manualPlans.Count == 1 &&
               manualPlans[0].Relaunch && !manualPlans[0].Quiet, "restart-and-install is an explicit action and relaunches");
    }

    // Linux branch of the shared service, simulated on Windows. The ubuntu entry is selected,
    // the tar.gz is staged and verified, and neither exit nor an explicit request may install it.
    var linuxArtifact = Encoding.UTF8.GetBytes("fairyai-linux-tar-fixture-2.1.0");
    var linuxSha = Convert.ToHexString(SHA256.HashData(linuxArtifact)).ToLowerInvariant();
    const string linuxUrl = "https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/download/v2.1.0/FairyAI-Linux-2.1.0-linux-x64.tar.gz";
    var linuxDir = Path.Combine(autoRoot, "linux");
    await ConfigureDir(linuxDir);
    var linuxUpdates = Path.Combine(autoRoot, "linux-updates");
    var linuxManifest = new FakeHandler
    {
        Body = Bytes(Envelope(sequence: 21, version: "2.1.0", includeUbuntu: true, ubuntuSha256: linuxSha, ubuntuUrl: linuxUrl))
    };
    var linuxDownload = new ScriptedHandler().Then(_ => BytesResponse(linuxArtifact));
    var linuxPlans = new List<UpdateInstallPlan>();
    (bool Ok, string Message) LinuxLauncher(UpdateInstallPlan plan) { linuxPlans.Add(plan); return (true, "launched"); }
    using (var linuxService = new SignedUpdateService("2.0.0", linuxDir, linuxManifest, publicKey, linuxUpdates, linuxDownload, LinuxLauncher, linuxPlatform: true))
    {
        await linuxService.CheckOnceAsync();
        Assert(linuxService.Status == "available" && linuxService.AvailableVersion == "2.1.0", "simulated Linux compares the ubuntu entry");
        Assert(linuxService.AvailableRelease is { Platform: "ubuntu" } linuxRelease && linuxRelease.Url == new Uri(linuxUrl) &&
               linuxRelease.Sha256 == linuxSha, "simulated Linux exposes the ubuntu URL and SHA-256");
        Assert(await linuxService.DownloadAsync() && linuxService.IsReady && linuxDownload.Requests == 1,
            "simulated Linux stages the verified tar.gz");
        Assert(linuxService.ReadyPath == Path.Combine(linuxUpdates, "FairyAI-Linux-2.1.0-linux-x64.tar.gz"),
            "Linux staging path is the tar.gz name");
        Assert(!linuxService.TryStartInstallOnExit(out var linuxExit) && linuxExit.Contains("不自动安装", StringComparison.Ordinal) &&
               linuxPlans.Count == 0, "Linux never starts the installer on exit");
        Assert(!linuxService.TryStartInstall(relaunch: true, quiet: false, out var linuxManual) &&
               linuxManual.Contains("不自动安装", StringComparison.Ordinal) && linuxPlans.Count == 0,
            "Linux refuses even an explicit in-app install");
    }
    // A manifest without an ubuntu entry cannot update a Linux client.
    var noUbuntuDir = Path.Combine(autoRoot, "linux-no-ubuntu");
    await ConfigureDir(noUbuntuDir);
    using (var noUbuntu = new SignedUpdateService("2.0.0", noUbuntuDir, new FakeHandler { Body = Bytes(Envelope(sequence: 22, version: "2.1.0")) },
               publicKey, Path.Combine(autoRoot, "linux-no-ubuntu-updates"), new ScriptedHandler(), linuxPlatform: true))
    {
        await noUbuntu.CheckOnceAsync();
        Assert(noUbuntu.Status == "current" && noUbuntu.AvailableRelease is null, "a manifest without an ubuntu entry offers nothing to Linux");
    }

    // Downloader redirect/hash/size guards, independent of the service.
    var dlDir = Path.Combine(autoRoot, "downloader");
    Directory.CreateDirectory(dlDir);
    var redirectHandler = new ScriptedHandler()
        .Then(_ => RedirectResponse("https://objects.githubusercontent.com/fixture-asset?x=1"))
        .Then(_ => BytesResponse(artifact));
    using (var redirectHttp = new HttpClient(redirectHandler) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "redirected.exe");
        var outcome = await UpdateDownloader.DownloadAsync(redirectHttp, new Uri(artifactUrl), artifactSha, target);
        Assert(outcome.Ok && outcome.Path == target && (await File.ReadAllBytesAsync(target)).SequenceEqual(artifact),
            "a public HTTPS redirect is followed and the final bytes are hash-verified");
        Assert(redirectHandler.Requests == 2 && redirectHandler.SeenUrls[1] == "https://objects.githubusercontent.com/fixture-asset?x=1",
            "the downloader follows the Location it was given");
        Assert(UpdateDownloader.FileMatchesSha256(target, artifactSha) && !UpdateDownloader.FileMatchesSha256(target, new string('b', 64)),
            "staged hash check accepts the manifest value and rejects tampering");
    }

    var unsafeHandler = new ScriptedHandler().Then(_ => RedirectResponse("http://objects.githubusercontent.com/fixture"));
    using (var unsafeHttp = new HttpClient(unsafeHandler) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "unsafe.exe");
        var outcome = await UpdateDownloader.DownloadAsync(unsafeHttp, new Uri(artifactUrl), artifactSha, target);
        Assert(!outcome.Ok && outcome.ErrorCode == "unsafe-redirect" && !File.Exists(target),
            "a non-HTTPS redirect is refused and leaves no file");
    }

    var loopHandler = new ScriptedHandler();
    for (var i = 0; i < 6; i++) loopHandler.Then(_ => RedirectResponse("https://github.com/next"));
    using (var loopHttp = new HttpClient(loopHandler) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "loop.exe");
        var outcome = await UpdateDownloader.DownloadAsync(loopHttp, new Uri(artifactUrl), artifactSha, target);
        Assert(!outcome.Ok && outcome.ErrorCode == "redirect-limit" && loopHandler.Requests == 6 && !File.Exists(target),
            "redirect loops are bounded and leave no file");
    }

    using (var bigHttp = new HttpClient(new ScriptedHandler().Then(_ => BytesResponse(artifact))) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "big.exe");
        var outcome = await UpdateDownloader.DownloadAsync(bigHttp, new Uri(artifactUrl), artifactSha, target, maxBytes: 8);
        Assert(!outcome.Ok && outcome.ErrorCode == "too-large" && !File.Exists(target), "an oversized artifact is refused before writing");
    }

    using (var mismatchHttp = new HttpClient(new ScriptedHandler().Then(_ => BytesResponse(artifact))) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "mismatch.exe");
        var outcome = await UpdateDownloader.DownloadAsync(mismatchHttp, new Uri(artifactUrl), new string('b', 64), target);
        Assert(!outcome.Ok && outcome.ErrorCode == "hash-mismatch" && !File.Exists(target) &&
               !Directory.EnumerateFiles(dlDir, "*.part-*").Any(), "a hash mismatch is discarded and never becomes a staged file");
    }

    using (var networkHttp = new HttpClient(new ScriptedHandler().Then(_ => throw new HttpRequestException("offline"))) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "offline.exe");
        var outcome = await UpdateDownloader.DownloadAsync(networkHttp, new Uri(artifactUrl), artifactSha, target);
        Assert(!outcome.Ok && outcome.ErrorCode == "network" && !File.Exists(target), "a network failure is reported as a failed download");
    }

    using (var slowHttp = new HttpClient(new StallingHandler(TimeSpan.FromMilliseconds(400))) { Timeout = Timeout.InfiniteTimeSpan })
    {
        var target = Path.Combine(dlDir, "slow.exe");
        var outcome = await UpdateDownloader.DownloadAsync(slowHttp, new Uri(artifactUrl), artifactSha, target,
            responseHeadersTimeout: TimeSpan.FromMilliseconds(50));
        Assert(!outcome.Ok && outcome.ErrorCode == "timeout" && !File.Exists(target),
            "a server that never sends headers times out with a clear error instead of hanging");
    }

    using (var cancelHttp = new HttpClient(new ScriptedHandler()) { Timeout = Timeout.InfiniteTimeSpan })
    using (var canceled = new CancellationTokenSource())
    {
        canceled.Cancel();
        var target = Path.Combine(dlDir, "canceled.exe");
        var wasCanceled = false;
        try { await UpdateDownloader.DownloadAsync(cancelHttp, new Uri(artifactUrl), artifactSha, target, cancellationToken: canceled.Token); }
        catch (OperationCanceledException) { wasCanceled = true; }
        Assert(wasCanceled && !File.Exists(target), "cancellation aborts the download and leaves no file");
    }

    // Installer helper script: silent, per-user, waits for the old PID, relaunches only on demand.
    var manualScript = UpdateInstaller.BuildScript(new UpdateInstallPlan(
        @"C:\Users\me\AppData\Local\FairyAI\Updates\FairyAI_Setup_2.1.0.exe",
        @"C:\Users\me\AppData\Local\Programs\仙灵\MyAiAssistant.exe",
        @"C:\Users\me\AppData\Local\FairyAI\Updates\install.log", 4242, Relaunch: true, Quiet: false));
    Assert(manualScript.Contains("WaitForExit(20000)", StringComparison.Ordinal) && manualScript.Contains("WaitForExit(600000)", StringComparison.Ordinal) &&
           manualScript.Contains("Get-Process -Id 4242", StringComparison.Ordinal),
        "the helper waits for the old process and caps the installer wait");
    Assert(manualScript.Contains("-arguments '/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP-'", StringComparison.Ordinal) &&
           !manualScript.Contains("/VERYSILENT", StringComparison.Ordinal),
        "restart-and-install shows installer progress without prompts");
    Assert(manualScript.Contains("System.Diagnostics.Process", StringComparison.Ordinal) && !manualScript.Contains("Start-Process", StringComparison.Ordinal),
        "the helper uses Process.Start rather than Start-Process (which blocks in a hidden session)");
    Assert(manualScript.Contains("if ($exitCode -eq 0 -and $true)", StringComparison.Ordinal) &&
           manualScript.Contains("Start-UpdateProcess -file 'C:\\Users\\me\\AppData\\Local\\Programs\\仙灵\\MyAiAssistant.exe' -arguments '' -workingDirectory 'C:\\Users\\me\\AppData\\Local\\Programs\\仙灵'", StringComparison.Ordinal),
        "the app is relaunched only after a successful install");
    Assert(manualScript.Contains("Remove-Item -LiteralPath $PSCommandPath", StringComparison.Ordinal) &&
           manualScript.Contains("'update failed: '", StringComparison.Ordinal), "the helper logs failures and removes itself");
    var quietScript = UpdateInstaller.BuildScript(new UpdateInstallPlan(@"C:\X\setup.exe", @"C:\X\app.exe", @"C:\X\install.log", 1,
        Relaunch: false, Quiet: true));
    Assert(quietScript.Contains("-arguments '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP-'", StringComparison.Ordinal) &&
           quietScript.Contains("if ($exitCode -eq 0 -and $false)", StringComparison.Ordinal),
        "exit install is fully silent and never relaunches");
    Assert(UpdateInstaller.BuildScript(new UpdateInstallPlan(@"C:\it's\setup.exe", @"C:\it's\app.exe", @"C:\it's\install.log", 1,
        Relaunch: false, Quiet: true)).Contains(@"'C:\it''s\setup.exe'", StringComparison.Ordinal), "single quotes in paths are escaped");
    Assert(!UpdateInstaller.TryLaunch(new UpdateInstallPlan(@"C:\missing\setup.exe", @"C:\app.exe", Path.Combine(dlDir, "install.log"), 1, false, true)).Ok,
        "the launcher refuses a missing installer without spawning a helper");
    var notExe = Path.Combine(dlDir, "not-an-installer.txt");
    await File.WriteAllTextAsync(notExe, "x");
    Assert(!UpdateInstaller.TryLaunch(new UpdateInstallPlan(notExe, @"C:\app.exe", Path.Combine(dlDir, "install.log"), 1, false, true)).Ok,
        "the launcher refuses a non-executable update file");
}
finally { Directory.Delete(autoRoot, true); }

Console.WriteLine($"PASS: {checks} signed-update checks");

sealed class FakeHandler : HttpMessageHandler
{
    public byte[] Body { get; set; } = [];
    public HttpStatusCode Code { get; set; } = HttpStatusCode.OK;
    public int Requests { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        if (request.Headers.Authorization is not null) throw new Exception("Unexpected credentials");
        var response = new HttpResponseMessage(Code) { Content = new ByteArrayContent(Body) };
        response.Content.Headers.ContentType = new("application/json");
        return Task.FromResult(response);
    }
}
sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _steps = new();
    public int Requests { get; private set; }
    public List<string> SeenUrls { get; } = new();
    public ScriptedHandler Then(Func<HttpRequestMessage, HttpResponseMessage> step) { _steps.Enqueue(step); return this; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Requests++;
        SeenUrls.Add(request.RequestUri?.AbsoluteUri ?? "");
        if (_steps.Count == 0) throw new InvalidOperationException("unexpected HTTP request " + request.RequestUri);
        return Task.FromResult(_steps.Dequeue()(request));
    }
}
sealed class StallingHandler : HttpMessageHandler
{
    private readonly TimeSpan _delay;
    public StallingHandler(TimeSpan delay) => _delay = delay;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        await Task.Delay(_delay, token);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
    }
}
sealed class BlockingHandler : HttpMessageHandler
{
    public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Started.TrySetResult(true);
        await Task.Delay(Timeout.Infinite, token);
        throw new InvalidOperationException();
    }
}
