using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MyAiAssistant.Services;
using MyAiAssistant.Services.AgentControl;
using MyAiAssistant.Services.Permissions;

// Exercises the phone-facing LAN endpoints through the real TCP HTTP server (not a Kestrel
// stand-in): /announce, /pair, /summary, /desk, /desk/answer, /notes/sync, /send, /sync/config.
// It also calls the server through this machine's LAN address, which is what the phone does;
// the old HttpListener implementation could only bind localhost without an admin URL ACL.

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

var workspace = Path.Combine(Path.GetTempPath(), "fairyai-lanpair-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);

try
{
    var config = new SyncConfig
    {
        Enabled = true,
        EnableLan = true,
        DeviceName = "TEST-PC",
        FileServerPort = 0,
        PairingCode = ConfigManager.HashPairingCode("123456"),
        SummarySyncEnabled = true,
        PairControlEnabled = true,
        NotesSyncEnabled = true,
    };

    var tokens = new PairedDeviceTokens(Path.Combine(workspace, "tokens"));
    var notes = new NoteService(Path.Combine(workspace, "notes.json"));
    var center = new AgentControlCenter();

    using var service = new LanSyncService(tokens, () => config)
    {
        SummarySource = () => new[]
        {
            new TaskSummary("t1", "整理 D:\\Dev\\客户报价\\2026.xlsx", "Running", DateTimeOffset.UtcNow),
        },
        TaskBridge = new PairedTaskBridge(center, tokens, () => config.PairControlEnabled),
        NoteBridge = new PairedNoteBridge(notes, tokens, () => config.NotesSyncEnabled),
    };

    await service.StartServerAsync(0);
    Assert(service.IsRunning, $"the LAN server starts: {service.LastError}");
    Assert(service.IsReachableFromNetwork, "the server is bound to all interfaces, not loopback only");
    Assert(service.Port > 0, "the server reports the port it actually bound");

    var loopback = $"http://127.0.0.1:{service.Port}";
    var lanIp = FindLanAddress();
    Assert(lanIp is not null, "this machine has a LAN IPv4 address for the reachability check");
    var lan = $"http://{lanIp}:{service.Port}";
    Assert(service.LocalEndpoint.StartsWith("http://", StringComparison.Ordinal) &&
           !service.LocalEndpoint.Contains("127.0.0.1", StringComparison.Ordinal),
        $"the advertised endpoint is a LAN address: {service.LocalEndpoint}");

    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

    // ---- discovery through the LAN address ----
    var announce = await http.GetStringAsync($"{lan}/announce");
    using (var doc = JsonDocument.Parse(announce))
    {
        Assert(doc.RootElement.GetProperty("deviceName").GetString() == "TEST-PC", "the PC announces its name");
        Assert(doc.RootElement.GetProperty("endpoint").GetString() == service.LocalEndpoint, "and its real LAN endpoint");
    }
    Assert((await http.GetStringAsync($"{loopback}/announce")).Contains("TEST-PC", StringComparison.Ordinal),
        "loopback still serves discovery too");

    // ---- pairing errors are specific ----
    using (var noCode = new LanSyncService(tokens, () => new SyncConfig
    {
        Enabled = true, EnableLan = true, FileServerPort = 0, PairingCode = "", DeviceName = "NO-CODE",
    }))
    {
        await noCode.StartAsync();
        var baseUrl = $"http://127.0.0.1:{noCode.Port}";
        using var response = await http.PostAsync($"{baseUrl}/pair", PairBody("123456", "NoCodePhone"));
        var body = await response.Content.ReadAsStringAsync();
        Assert(response.StatusCode == HttpStatusCode.Conflict, $"no code on PC is 409, not a generic failure ({response.StatusCode})");
        Assert(body.Contains("no_code", StringComparison.Ordinal), "the body names no_code so the phone can tell the user what to do");
    }

    using (var wrong = await http.PostAsync($"{lan}/pair", PairBody("000000", "TestPhone")))
    {
        var body = await wrong.Content.ReadAsStringAsync();
        Assert(wrong.StatusCode == HttpStatusCode.Forbidden, "a wrong code is 403");
        Assert(body.Contains("bad_code", StringComparison.Ordinal), "and the refusal names bad_code");
    }

    // ---- a real pairing over the LAN address issues a per-device token ----
    var token = "";
    using (var paired = await http.PostAsync($"{lan}/pair", PairBody("123456", "TestPhone")))
    {
        var body = await paired.Content.ReadAsStringAsync();
        Assert(paired.StatusCode == HttpStatusCode.OK, $"a correct code over the LAN address succeeds ({paired.StatusCode}: {body})");
        using var doc = JsonDocument.Parse(body);
        Assert(doc.RootElement.GetProperty("success").GetBoolean(), "the answer says success");
        token = doc.RootElement.GetProperty("deviceToken").GetString() ?? "";
    }
    Assert(token.Length >= 40, "the issued token is a long random value");
    Assert(tokens.Verify("TestPhone", token), "the PC's token store verifies it");
    Assert(tokens.Devices.Contains("TestPhone"), "the device is listed for revocation");

    // ---- token-protected endpoints ----
    using (var noToken = await http.GetAsync($"{lan}/summary"))
    {
        Assert(noToken.StatusCode == HttpStatusCode.Forbidden, "summary without a token is refused");
    }

    using (var anotherDevice = new HttpRequestMessage(HttpMethod.Get, $"{lan}/summary"))
    {
        anotherDevice.Headers.TryAddWithoutValidation("X-From-Device", "OtherPhone");
        anotherDevice.Headers.TryAddWithoutValidation("X-Device-Token", token);
        using var response = await http.SendAsync(anotherDevice);
        Assert(response.StatusCode == HttpStatusCode.Forbidden, "another device name cannot borrow the token");
    }

    using (var summary = new HttpRequestMessage(HttpMethod.Get, $"{lan}/summary"))
    {
        summary.Headers.TryAddWithoutValidation("X-From-Device", "TestPhone");
        summary.Headers.TryAddWithoutValidation("X-Device-Token", token);
        using var response = await http.SendAsync(summary);
        var body = await response.Content.ReadAsStringAsync();
        Assert(response.StatusCode == HttpStatusCode.OK, $"summary with the token is 200 ({response.StatusCode}: {body})");
        using var doc = JsonDocument.Parse(body);
        var tasks = doc.RootElement.GetProperty("tasks");
        Assert(tasks.GetArrayLength() == 1, "the summary has one task");
        var title = tasks[0].GetProperty("title").GetString() ?? "";
        Assert(!title.Contains("客户报价", StringComparison.Ordinal) && !title.Contains("D:\\", StringComparison.Ordinal),
            $"task titles are scrubbed before reaching the phone: {title}");
    }

    // ---- phone answer reaches the same pending item the PC is awaiting ----
    var task = center.Enqueue("删除临时文件");
    task.Start();
    var pending = task.AskApprovalAsync("删除 D:\\Dev\\a.txt？", RiskCategory.DeleteOrOverwriteData);
    var interactionId = "";
    using (var desk = new HttpRequestMessage(HttpMethod.Get, $"{lan}/desk"))
    {
        desk.Headers.TryAddWithoutValidation("X-From-Device", "TestPhone");
        desk.Headers.TryAddWithoutValidation("X-Device-Token", token);
        using var response = await http.SendAsync(desk);
        var body = await response.Content.ReadAsStringAsync();
        Assert(response.StatusCode == HttpStatusCode.OK, $"desk with the token is 200 ({response.StatusCode}: {body})");
        using var doc = JsonDocument.Parse(body);
        var pendingArray = doc.RootElement.GetProperty("pending");
        Assert(pendingArray.GetArrayLength() == 1, "the pending approval is visible to the phone");
        interactionId = pendingArray[0].GetProperty("interactionId").GetString() ?? "";
        var prompt = pendingArray[0].GetProperty("prompt").GetString() ?? "";
        Assert(prompt.Contains("a.txt", StringComparison.Ordinal),
            "the prompt keeps the detail needed to decide");
    }
    Assert(interactionId.Length > 0, "the answer can address the pending item");

    using (var answerRequest = new HttpRequestMessage(HttpMethod.Post, $"{lan}/desk/answer")
    {
        Content = new StringContent(JsonSerializer.Serialize(new { interactionId, approved = true }), Encoding.UTF8, "application/json"),
    })
    {
        answerRequest.Headers.TryAddWithoutValidation("X-From-Device", "TestPhone");
        answerRequest.Headers.TryAddWithoutValidation("X-Device-Token", token);
        using var response = await http.SendAsync(answerRequest);
        var body = await response.Content.ReadAsStringAsync();
        Assert(response.StatusCode == HttpStatusCode.OK, $"answering from the phone is 200 ({response.StatusCode}: {body})");
    }
    Assert(await pending, "the awaiting task on the PC really got a yes");

    // ---- note sync round ----
    using (var notesRequest = new HttpRequestMessage(HttpMethod.Post, $"{lan}/notes/sync")
    {
        Content = new StringContent("{\"since\":0,\"device\":\"TestPhone\",\"notes\":[]}", Encoding.UTF8, "application/json"),
    })
    {
        notesRequest.Headers.TryAddWithoutValidation("X-From-Device", "TestPhone");
        notesRequest.Headers.TryAddWithoutValidation("X-Device-Token", token);
        using var response = await http.SendAsync(notesRequest);
        var body = await response.Content.ReadAsStringAsync();
        Assert(response.StatusCode == HttpStatusCode.OK, $"notes sync is 200 ({response.StatusCode}: {body})");
        using var doc = JsonDocument.Parse(body);
        Assert(doc.RootElement.GetProperty("success").GetBoolean(), "notes sync reports success");
    }

    // ---- file upload over the same authenticated channel ----
    var uploadName = $"lanpair-{Guid.NewGuid():N}.txt";
    var filePath = Path.Combine(AppContext.BaseDirectory, "received_files", uploadName);
    var received = false;
    service.FileReceived += (_, args) => received |= args.FileName == uploadName && args.Size == 5;
    try
    {
        using (var send = new HttpRequestMessage(HttpMethod.Post, $"{lan}/send")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("hello")),
        })
        {
            send.Content.Headers.TryAddWithoutValidation("X-File-Name", uploadName);
            send.Headers.TryAddWithoutValidation("X-From-Device", "TestPhone");
            send.Headers.TryAddWithoutValidation("X-Device-Token", token);
            using var response = await http.SendAsync(send);
            var body = await response.Content.ReadAsStringAsync();
            Assert(response.StatusCode == HttpStatusCode.OK, $"file upload is 200 ({response.StatusCode}: {body})");
        }
        Assert(File.Exists(filePath), "the uploaded file landed in received_files");
        Assert(new FileInfo(filePath).Length == 5, "and has the uploaded length");
        Assert(received, "the FileReceived event was raised");
    }
    finally
    {
        try { if (File.Exists(filePath)) File.Delete(filePath); } catch { /* best effort */ }
    }

    // ---- legacy config sync still works with the pairing code ----
    using (var configRequest = new HttpRequestMessage(HttpMethod.Post, $"{lan}/sync/config")
    {
        Content = new StringContent(JsonSerializer.Serialize(new { code = "123456" }), Encoding.UTF8, "application/json"),
    })
    {
        configRequest.Headers.TryAddWithoutValidation("X-From-Device", "TestPhone");
        using var response = await http.SendAsync(configRequest);
        var body = await response.Content.ReadAsStringAsync();
        Assert(response.StatusCode == HttpStatusCode.OK, $"config sync is 200 ({response.StatusCode}: {body})");
        using var doc = JsonDocument.Parse(body);
        Assert(doc.RootElement.TryGetProperty("personality", out _), "config sync returns personality data");
        Assert(!body.Contains("ApiKey", StringComparison.OrdinalIgnoreCase), "config sync does not include API keys");
    }

    // ---- pairing attempts are limited per source address, and /pair + /sync/config share it ----
    // The old limiter keyed on X-From-Device, so rotating the device name gave fresh guesses.
    using (var rate = new LanSyncService(tokens, () => config))
    {
        await rate.StartServerAsync(0);
        var rateBase = $"http://127.0.0.1:{rate.Port}";
        for (var i = 0; i < 5; i++)
        {
            using var attempt = await http.PostAsync($"{rateBase}/pair", PairBody("999999", $"RatePhone-{i}"));
            Assert(attempt.StatusCode == HttpStatusCode.Forbidden,
                $"attempt {i + 1} with a fresh device name is still a normal wrong-code 403");
        }
        using var limited = await http.PostAsync($"{rateBase}/pair", PairBody("999999", "RatePhone-final"));
        var body = await limited.Content.ReadAsStringAsync();
        Assert(limited.StatusCode == HttpStatusCode.TooManyRequests,
            $"the 6th attempt from the same address is 429 even with a new device name ({limited.StatusCode}: {body})");
        Assert(body.Contains("rate_limited", StringComparison.Ordinal), "and it says rate_limited");
    }

    using (var shared = new LanSyncService(tokens, () => config))
    {
        await shared.StartServerAsync(0);
        var sharedBase = $"http://127.0.0.1:{shared.Port}";
        for (var i = 0; i < 2; i++)
        {
            using var attempt = await http.PostAsync($"{sharedBase}/pair", PairBody("999999", $"SharedPair-{i}"));
            Assert(attempt.StatusCode == HttpStatusCode.Forbidden, $"shared-quota wrong /pair {i + 1} is 403");
        }
        for (var i = 0; i < 3; i++)
        {
            using var syncAttempt = new HttpRequestMessage(HttpMethod.Post, $"{sharedBase}/sync/config")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { code = "999999" }), Encoding.UTF8, "application/json"),
            };
            syncAttempt.Headers.TryAddWithoutValidation("X-From-Device", $"SharedSync-{i}");
            using var response = await http.SendAsync(syncAttempt);
            Assert(response.StatusCode == HttpStatusCode.Forbidden, $"shared-quota wrong /sync/config {i + 1} is 403");
        }
        using var blocked = await http.PostAsync($"{sharedBase}/pair", PairBody("999999", "SharedFinal"));
        var body = await blocked.Content.ReadAsStringAsync();
        Assert(blocked.StatusCode == HttpStatusCode.TooManyRequests,
            $"after five wrong checks split across /pair and /sync/config the next one is 429 ({blocked.StatusCode}: {body})");
        Assert(body.Contains("rate_limited", StringComparison.Ordinal), "shared quota reports rate_limited");
    }

    await service.StopAsync();
    Assert(!service.IsRunning, "stopping closes the listener");

    // ---- ConnectivityManager (the app's wiring) really starts a LAN-reachable server from the
    // saved config and stops it again. This guards against the old stale-config / loopback-only path.
    var original = ConfigManager.Load();
    try
    {
        var cmConfig = ConfigManager.Load();
        cmConfig.Sync.Enabled = true;
        cmConfig.Sync.EnableLan = true;
        cmConfig.Sync.FileServerPort = 0;
        cmConfig.Sync.DeviceName = "CM-TEST";
        ConfigManager.Save(cmConfig);

        using var connectivity = new ConnectivityManager();
        var (cmOk, cmMessage) = await connectivity.StartLanAsync();
        Assert(cmOk, $"ConnectivityManager starts the LAN server: {cmMessage}");
        Assert(connectivity.Lan.IsRunning && connectivity.Lan.IsReachableFromNetwork,
            "the ConnectivityManager-owned server is LAN reachable");
        var cmPort = connectivity.Lan.Port;
        Assert(cmPort > 0, "it reports its bound port");

        using (var cmAnnounce = await http.GetAsync($"http://127.0.0.1:{cmPort}/announce"))
        {
            Assert(cmAnnounce.IsSuccessStatusCode, "the app-wired server answers /announce");
            Assert((await cmAnnounce.Content.ReadAsStringAsync()).Contains("CM-TEST", StringComparison.Ordinal),
                "and uses the current config, not the snapshot taken at startup");
        }

        await connectivity.StopLanAsync();
        Assert(!connectivity.Lan.IsRunning, "StopLanAsync stops the listener");
        Assert(!ConfigManager.Load().Sync.EnableLan, "StopLanAsync persists EnableLan=false so a restart does not reopen the port");
    }
    finally
    {
        ConfigManager.Save(original);
    }

    Console.WriteLine($"LanPairing: {checks} checks passed");
}
finally
{
    try { Directory.Delete(workspace, recursive: true); } catch { /* best effort */ }
}

static string? FindLanAddress()
{
    try
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(unicast.Address))
                    return unicast.Address.ToString();
            }
        }
    }
    catch
    {
        // fall through
    }
    return null;
}

static StringContent PairBody(string code, string device)
{
    var content = new StringContent(JsonSerializer.Serialize(new { code }), Encoding.UTF8, "application/json");
    content.Headers.TryAddWithoutValidation("X-From-Device", device);
    return content;
}
