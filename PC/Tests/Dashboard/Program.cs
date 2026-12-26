using System.Text.Json;
using MyAiAssistant.Services.AgentControl;
using MyAiAssistant.Services;
using MyAiAssistant.Services.Dashboard;
using MyAiAssistant.Services.Messaging;
using MyAiAssistant.Services.Pairing;
using MyAiAssistant.Services.Permissions;

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

// The lock file is 12 bytes: a count, then the UTC ticks it is locked until. Writing it here is
// how a lockout is aged without waiting half an hour for one.
static byte[] LockFile(int failed, DateTime untilUtc)
{
    var buffer = new byte[12];
    BitConverter.GetBytes(failed).CopyTo(buffer, 0);
    BitConverter.GetBytes(untilUtc.Ticks).CopyTo(buffer, 4);
    return buffer;
}

async Task WaitUntil(Func<bool> condition, string name, int timeoutMs = 2000)
{
    var deadline = Environment.TickCount64 + timeoutMs;
    while (Environment.TickCount64 < deadline)
    {
        if (condition()) { checks++; return; }
        await Task.Delay(10);
    }
    throw new Exception("TIMEOUT: " + name);
}

var directory = Path.Combine(Path.GetTempPath(), "fairyai-dashboard-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);

// Pi-auth fallback reads $PI_CODING_AGENT_DIR/auth.json. Point that at an empty temp directory so
// a real ~/.pi/agent on the machine running the tests can never inject a key into the many checks
// here that expect an unconfigured main model. Fallback-specific tests write their own auth.json
// into this directory and remove it again.
var piAgentDir = Path.Combine(directory, "pi-agent");
Directory.CreateDirectory(piAgentDir);
Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", piAgentDir);
void WritePiAuth(string? json)
{
    var path = Path.Combine(piAgentDir, "auth.json");
    if (json is null)
    {
        if (File.Exists(path)) File.Delete(path);
    }
    else File.WriteAllText(path, json);
}

try
{
    var center = new AgentControlCenter();
    var audit = new OperationAudit(directory);
    const string token = "test-token-0123456789abcdef";
    var store = new FakeSettingsStore();
    var api = new DashboardApi(center, audit, token, store);

    // 1. Tasks are the real ones, not placeholder numbers.
    var task = center.Enqueue("索引知识库", "Pi", "mimo");
    task.Start();
    task.ReportProgress(1, 4, "读取文档");
    Assert(api.Get("/api/tasks", null).StatusCode == 401, "task list is not readable without the token");
    var tasksResponse = api.Get("/api/tasks", token);
    Assert(tasksResponse.StatusCode == 200, "tasks endpoint ok");
    using (var doc = JsonDocument.Parse(tasksResponse.Body))
    {
        var tasks = doc.RootElement.GetProperty("tasks");
        Assert(tasks.GetArrayLength() == 1, "one real task reported");
        var first = tasks[0];
        Assert(first.GetProperty("title").GetString() == "索引知识库", "title is the enqueued one");
        Assert(first.GetProperty("state").GetString() == "Running", "state is real");
        Assert(first.GetProperty("step").GetInt32() == 1 && first.GetProperty("totalSteps").GetInt32() == 4, "progress is real");
        Assert(first.GetProperty("canPause").GetBoolean(), "capability flags exposed");
    }

    // 2. Resources are measured, not fabricated.
    using (var doc = JsonDocument.Parse(api.Get("/api/resources", token).Body))
    {
        Assert(doc.RootElement.GetProperty("workingSetBytes").GetInt64() > 0, "working set measured");
        Assert(doc.RootElement.GetProperty("threadCount").GetInt32() > 0, "thread count measured");
    }

    // 3. Audit needs the token because it contains paths.
    Assert(api.Get("/api/audit", null).StatusCode == 401, "audit without token rejected");
    Assert(api.Get("/api/audit", "wrong").StatusCode == 401, "audit with wrong token rejected");
    Assert(api.Get("/api/audit", token).StatusCode == 200, "audit with token allowed");

    // 4. Control without a token must not change anything.
    var unauthorised = api.Post($"/api/tasks/{task.Id}/pause", null, null);
    Assert(unauthorised.StatusCode == 401, "control without token rejected");
    Assert(!center.Task(task.Id)!.PauseRequested, "rejected control changed nothing");

    Assert(api.Post($"/api/tasks/{task.Id}/pause", "nope", null).StatusCode == 401, "control with wrong token rejected");
    Assert(!center.Task(task.Id)!.PauseRequested, "wrong token changed nothing");

    // 5. A token with a different length must be refused without throwing.
    Assert(api.Post($"/api/tasks/{task.Id}/pause", token + "x", null).StatusCode == 401, "longer token rejected");

    // 6. Authorised control drives the real state machine.
    Assert(api.Post($"/api/tasks/{task.Id}/pause", token, null).StatusCode == 200, "pause accepted");
    Assert(center.Task(task.Id)!.PauseRequested, "pause request reached the task");

    var waiting = task.WaitIfPausedAsync();
    await WaitUntil(() => task.State == AgentTaskState.Paused, "task parked at the boundary");

    Assert(api.Post($"/api/tasks/{task.Id}/resume", token, null).StatusCode == 200, "resume accepted");
    await waiting;
    Assert(task.State == AgentTaskState.Running, "task resumed");

    Assert(api.Post($"/api/tasks/{task.Id}/stop", token, null).StatusCode == 200, "stop accepted");
    Assert(center.Task(task.Id)!.State == AgentTaskState.Cancelled, "task cancelled");

    // 7. Illegal transitions come back as a conflict, not a silent success.
    Assert(api.Post($"/api/tasks/{task.Id}/pause", token, null).StatusCode == 409, "pause on cancelled conflicts");
    Assert(api.Post($"/api/tasks/{task.Id}/stop", token, null).StatusCode == 409, "repeated stop conflicts");
    Assert(api.Post("/api/tasks/missing/pause", token, null).StatusCode == 409, "unknown task conflicts");

    // 8. Approvals raised by the gate appear on the dashboard and can be answered from it.
    var gateTask = center.Enqueue("清理缓存");
    gateTask.Start();
    var approval = gateTask.AskApprovalAsync("删除 30 个缓存文件？", RiskCategory.DeleteOrOverwriteData);
    await WaitUntil(() => center.Pending().Count == 1, "approval visible on dashboard");

    using (var doc = JsonDocument.Parse(api.Get("/api/pending", token).Body))
    {
        var pending = doc.RootElement.GetProperty("pending");
        Assert(pending.GetArrayLength() == 1, "pending reported");
        Assert(pending[0].GetProperty("kind").GetString() == "Approval", "kind reported");
        Assert(pending[0].GetProperty("riskText").GetString() == "删除或覆盖数据", "risk rendered in Chinese");
    }

    var interactionId = center.Pending()[0].Id;
    Assert(api.Post($"/api/interactions/{interactionId}/answer", null, "{\"approved\":true}").StatusCode == 401,
        "answering without token rejected");
    Assert(!approval.IsCompleted, "unauthorised answer did not release the gate");

    Assert(api.Post($"/api/interactions/{interactionId}/answer", token, "{\"approved\":false}").StatusCode == 200,
        "authorised answer accepted");
    Assert(!await approval, "dashboard rejection reached the gate");

    // 9. Text answers and malformed bodies.
    var question = gateTask.AskQuestionAsync("目标目录？");
    await WaitUntil(() => center.Pending().Count == 1, "question pending");
    var questionId = center.Pending()[0].Id;
    Assert(api.Post($"/api/interactions/{questionId}/answer", token, "{\"text\":\"D:\\\\out\"}").StatusCode == 200, "text answer accepted");
    Assert(await question == "D:\\out", "text delivered to the task");

    Assert(api.Post("/api/interactions/whatever/answer", token, "not json").StatusCode == 400, "malformed body rejected");
    Assert(api.Post("/api/interactions/whatever/answer", token, "{}").StatusCode == 400, "empty body rejected");
    Assert(api.Post("/api/interactions/whatever/answer", token, "{\"approved\":true}").StatusCode == 409,
        "answer for unknown interaction conflicts");

    // 10. Unknown routes and events stream.
    Assert(api.Get("/api/nothing", token).StatusCode == 404, "unknown route not found");
    using (var doc = JsonDocument.Parse(api.Get("/api/events", token).Body))
        Assert(doc.RootElement.GetProperty("events").GetArrayLength() > 0, "events stream exposed");

    // 10b. Session probe backs the login screen.
    Assert(api.Get("/api/session", null).StatusCode == 401, "session probe requires token");
    Assert(api.Get("/api/session", "bad").StatusCode == 401, "session probe rejects wrong token");
    Assert(api.Get("/api/session", token).StatusCode == 200, "session probe accepts the token");

    // 10c. Settings are readable only with the token, and never contain a stored key.
    Assert(api.Get("/api/settings", null).StatusCode == 401, "settings require token");
    var settingsBody = api.Get("/api/settings", token).Body;
    using (var doc = JsonDocument.Parse(settingsBody))
    {
        var llm = doc.RootElement.GetProperty("llm");
        Assert(llm.GetProperty("baseUrl").GetString() == "https://api.moonshot.cn/v1/chat/completions", "base url exposed");
        Assert(llm.GetProperty("hasApiKey").GetBoolean(), "key presence exposed as a boolean");
        Assert(llm.GetProperty("keySource").GetString() == "pi-auth", "the key source is exposed without the key");
        Assert(doc.RootElement.GetProperty("personalityName").GetString() == "Fairy", "personality exposed");
    }
    Assert(!settingsBody.Contains("\"apiKey\"", StringComparison.Ordinal), "settings never carry the key field");
    Assert(!settingsBody.Contains("sk-secret", StringComparison.Ordinal), "stored key never leaves the process");

    // 10d. A partial update only touches the supplied fields.
    var partial = api.Post("/api/settings", token, "{\"llm\":{\"baseUrl\":\"https://example.com/v1/chat/completions\"}}");
    Assert(partial.StatusCode == 200, "partial settings update accepted");
    Assert(store.Updates == 1, "store updated once");
    Assert(store.Last!.Llm!.BaseUrl == "https://example.com/v1/chat/completions", "base url applied");
    Assert(store.Last.Llm.Model is null && store.Last.Asr is null, "unsupplied fields left alone");

    // 10e. Invalid or empty input is refused without touching the store.
    Assert(api.Post("/api/settings", token, "{\"llm\":{\"baseUrl\":\"not a url\"}}").StatusCode == 400, "invalid base url rejected");
    Assert(api.Post("/api/settings", token, "{}").StatusCode == 400, "empty update rejected");
    Assert(api.Post("/api/settings", token, "garbage").StatusCode == 400, "malformed update rejected");
    Assert(api.Post("/api/settings", null, "{\"llm\":{\"model\":\"x\"}}").StatusCode == 401, "settings write requires token");
    Assert(store.Updates == 1, "rejected writes never reached the store");

    // 10f. Writing a credential is recorded in the audit trail.
    Assert(api.Post("/api/settings", token, "{\"llm\":{\"apiKey\":\"sk-new-key\"}}").StatusCode == 200, "credential write accepted");
    Assert(store.Last!.Llm!.ApiKey == "sk-new-key", "credential forwarded to the store");
    var auditTail = audit.Query(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5))
        .LastOrDefault(r => r.ActionId == "settings.update");
    Assert(auditTail is not null && auditTail.Category == RiskCategory.ReadWriteCredentials, "credential write audited");
    Assert(!File.ReadAllText(audit.LogPath).Contains("sk-new-key", StringComparison.Ordinal), "credential never written to the audit log");

    // 10g. 打字提问的朗读开关（决策 Q13/Q19）：默认关，可以单独保存，页面里有对应控件。
    using (var doc = JsonDocument.Parse(settingsBody))
    {
        Assert(!doc.RootElement.GetProperty("speakTypedReplies").GetBoolean(),
            "typed replies are quiet by default");
    }
    Assert(api.Post("/api/settings", token, "{\"speakTypedReplies\":true}").StatusCode == 200,
        "the speak-typed switch is accepted on its own, without any endpoint fields");
    Assert(store.Last!.SpeakTypedReplies == true, "the switch reaches the settings store");
    Assert(api.Post("/api/settings", token, "{\"speakTypedReplies\":false}").StatusCode == 200,
        "turning it back off is accepted too");
    Assert(store.Last.SpeakTypedReplies == false, "the off value is forwarded as false, not dropped");
    var controlPage = MyAiAssistant.Services.WebDashboardService.Page;
    Assert(controlPage.Contains("id=\"speakTypedReplies\"", StringComparison.Ordinal),
        "the control centre has a switch for typed replies");
    Assert(controlPage.Contains("out.speakTypedReplies = $('speakTypedReplies').checked", StringComparison.Ordinal),
        "and it is always sent, so unchecking it actually saves");

    // 10h. 主模型 key 由 Pi 登录兜底：页面要说清楚来源与不落盘，且 placeholder 要区分来源。
    Assert(controlPage.Contains("由 Pi 登录提供，留空则不修改", StringComparison.Ordinal),
        "the main-model key placeholder names Pi login as the source");
    Assert(controlPage.Contains("data.keySource === 'pi-auth'", StringComparison.Ordinal),
        "the page keys the placeholder off the endpoint's key source");
    Assert(controlPage.Contains(
            "主模型 API Key 留空时，会自动从 Pi 的登录凭据（~/.pi/agent/auth.json）读取与当前服务商匹配的 key；不会写回 config.json。",
            StringComparison.Ordinal),
        "the page explains the Pi fallback and that it is never written back");


    // 11. Real HTTP round trip: the socket layer, the page and the token check over the wire.
    var httpTask = center.Enqueue("HTTP 往返");
    httpTask.Start();
    MyAiAssistant.Services.WebDashboardService? service = null;
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    for (var attempt = 0; attempt < 5 && service is null; attempt++)
    {
        var candidate = new MyAiAssistant.Services.WebDashboardService(center, audit, store, port: 18000 + Random.Shared.Next(1, 900));
        if (await candidate.StartAsync()) service = candidate;
        else candidate.Stop();
    }

    if (service is null)
    {
        // Never pretend the transport works when it could not be started.
        Console.WriteLine("SKIPPED: 无法在 loopback 上启动本地 HTTP 服务，HTTP 层未验证。");
    }
    else
    {
        try
        {
            using (var page = await client.GetAsync(service.Url))
            {
                Assert(page.IsSuccessStatusCode, "page served");
                var html = await page.Content.ReadAsStringAsync();
                Assert(html.Contains("Agent 控制中心", StringComparison.Ordinal), "page renders the control centre");
                Assert(html.Contains("/api/tasks", StringComparison.Ordinal), "page talks to the real api");
                Assert(html.Contains("配对设备组", StringComparison.Ordinal), "page renders the pairing section");
                Assert(html.Contains("id=\"prGroups\"", StringComparison.Ordinal), "the pairing group table is in the page");
                Assert(html.Contains("loadPairing", StringComparison.Ordinal), "the page wires the pairing loader");
                Assert(html.Contains("跨设备传输", StringComparison.Ordinal), "page renders the transfer section");
                Assert(html.Contains("id=\"trPeer\"", StringComparison.Ordinal), "the transfer target picker is in the page");
                Assert(html.Contains("id=\"ntItems\"", StringComparison.Ordinal), "page renders the notification history");
                Assert(html.Contains("loadNotifications", StringComparison.Ordinal), "the page wires the notification loader");
                Assert(html.Contains("Home Assistant", StringComparison.Ordinal), "page renders the home assistant section");
                Assert(html.Contains("id=\"haEntities\"", StringComparison.Ordinal), "the entity table is in the page");
                Assert(html.Contains("loadHomeAssistant", StringComparison.Ordinal), "the page wires the home assistant loader");
                Assert(html.Contains("id=\"ssDevices\"", StringComparison.Ordinal), "page renders the summary-sync device table");
                Assert(html.Contains("loadSummarySync", StringComparison.Ordinal), "the page wires the summary-sync loader");
                Assert(html.Contains("id=\"scPauseBtn\"", StringComparison.Ordinal), "page renders the screen pause button");
                Assert(html.Contains("loadScreenSession", StringComparison.Ordinal), "the page wires the screen session loader");
                Assert(html.Contains("id=\"mcpStartBtn\"", StringComparison.Ordinal), "page renders the MCP start button");
                Assert(html.Contains("loadMcp", StringComparison.Ordinal), "the page wires the MCP loader");
            }

            using (var anonymous = await client.GetAsync(service.Url + "api/tasks"))
            {
                Assert(anonymous.StatusCode == System.Net.HttpStatusCode.Unauthorized,
                    "task data is refused over http without the token");
            }

            using (var anonymousPairing = await client.GetAsync(service.Url + "api/pairing"))
            {
                Assert(anonymousPairing.StatusCode == System.Net.HttpStatusCode.Unauthorized,
                    "pairing state is refused over http without the token");
            }

            using (var tasksRequest = new HttpRequestMessage(HttpMethod.Get, service.Url + "api/tasks"))
            {
                tasksRequest.Headers.Add("X-Fairy-Token", service.ControlToken);
                using var tasks = await client.SendAsync(tasksRequest);
                Assert(tasks.IsSuccessStatusCode, "tasks over http");
                Assert((await tasks.Content.ReadAsStringAsync()).Contains("HTTP 往返", StringComparison.Ordinal), "http returns live data");
            }

            using (var unauthorisedHttp = await client.PostAsync(service.Url + $"api/tasks/{httpTask.Id}/stop", null))
            {
                Assert(unauthorisedHttp.StatusCode == System.Net.HttpStatusCode.Unauthorized, "http control requires token");
            }
            Assert(httpTask.State == AgentTaskState.Running, "rejected http control changed nothing");

            using (var request = new HttpRequestMessage(HttpMethod.Post, service.Url + $"api/tasks/{httpTask.Id}/stop"))
            {
                request.Headers.Add("X-Fairy-Token", service.ControlToken);
                using var authorised = await client.SendAsync(request);
                Assert(authorised.IsSuccessStatusCode, "http control with token accepted");
            }
            Assert(httpTask.State == AgentTaskState.Cancelled, "http control reached the state machine");
        }
        finally
        {
            service.Stop();
        }
    }

    // 12. Fairy Code routes: token, honest engine state, and refusals with reasons.
    {
        Assert(api.Get("/api/fairycode", token).StatusCode == 503,
            "without a Fairy Code manager the endpoint says unavailable instead of pretending");

        var fairyApi = new DashboardApi(center, audit, token, store, null, null,
            new MyAiAssistant.Services.FairyCode.FairyCodeSessionManager(
                center,
                new ApprovalGate(new PermissionPolicy(), audit),
                audit,
                new StubModels(),
                new StubEngine()));

        Assert(fairyApi.Get("/api/fairycode", null).StatusCode == 401, "Fairy Code sessions need the token");
        var sessions = fairyApi.Get("/api/fairycode", token);
        Assert(sessions.StatusCode == 200, "Fairy Code sessions readable with the token");
        using (var doc = JsonDocument.Parse(sessions.Body))
        {
            Assert(doc.RootElement.GetProperty("sessions").GetArrayLength() == 0, "no sessions before any start");
        }

        var probe = await fairyApi.PostAsync("/api/fairycode/probe", token, "{}");
        Assert(probe.StatusCode == 200, "probe answers");
        using (var doc = JsonDocument.Parse(probe.Body))
        {
            Assert(!doc.RootElement.GetProperty("ready").GetBoolean(), "an unavailable engine is not reported ready");
            Assert(doc.RootElement.GetProperty("detail").GetString()!.Contains("Pi", StringComparison.Ordinal),
                "the probe says which piece is missing");
        }

        Assert((await fairyApi.PostAsync("/api/fairycode/start", null, "{\"prompt\":\"x\"}")).StatusCode == 401,
            "starting a task requires the token");
        Assert((await fairyApi.PostAsync("/api/fairycode/start", token, "{}")).StatusCode == 400,
            "a start without a prompt is rejected");
        var refused = await fairyApi.PostAsync("/api/fairycode/start", token,
            "{\"prompt\":\"do it\",\"workspace\":\"" + JsonEncodedText.Encode(Path.Combine(directory, "missing")).Value + "\"}");
        Assert(refused.StatusCode == 409, "a start in a missing workspace is refused, not queued");
        Assert((await fairyApi.PostAsync("/api/fairycode/sessions/nope/stop", token, "{}")).StatusCode == 409,
            "stopping an unknown session is refused");

        var emptyManagerApi = new DashboardApi(center, audit, token, store, null, null,
            new MyAiAssistant.Services.FairyCode.FairyCodeSessionManager(
                center,
                new ApprovalGate(new PermissionPolicy(), audit),
                audit,
                new StubModels(),
                new StubEngine()));
        Assert((await emptyManagerApi.PostAsync("/api/fairycode/start", token, "{}")).StatusCode == 400,
            "an empty start body is a client error");
    }

    // 13. LAN receiving settings: token, honest state, and a refusal that keeps the switch off.
    {
        Assert(api.Get("/api/localsend", token).StatusCode == 503,
            "without the settings service the endpoint says unavailable");

        var localSend = new FakeLocalSendSettings();
        var localApi = new DashboardApi(center, audit, token, store, null, null, null, localSend);

        Assert(localApi.Get("/api/localsend", null).StatusCode == 401, "LAN receive state needs the token");

        var state = localApi.Get("/api/localsend", token);
        Assert(state.StatusCode == 200, "LAN receive state is readable with the token");
        using (var document = JsonDocument.Parse(state.Body))
        {
            Assert(!document.RootElement.GetProperty("enabled").GetBoolean(), "it starts disabled");
            Assert(!document.RootElement.GetProperty("running").GetBoolean(), "nothing is listening yet");
            Assert(document.RootElement.GetProperty("alias").GetString() == "仙灵", "the alias is reported");
        }

        var enabled = await localApi.PostAsync("/api/localsend", token, "{\"enabled\":true}");
        Assert(enabled.StatusCode == 200, "turning the receiver on is accepted");
        Assert(localSend.Applied == (true, null, null), "the toggle reaches the settings service");

        var badAlias = await localApi.PostAsync("/api/localsend", token, "{\"alias\":\"" + new string('x', 41) + "\"}");
        Assert(badAlias.StatusCode == 409, "a settings refusal is reported as a conflict, not as success");

        Assert((await localApi.PostAsync("/api/localsend", token, "{}")).StatusCode == 400,
            "an empty update is a client error");
        Assert((await localApi.PostAsync("/api/localsend", token, "not json")).StatusCode == 400,
            "malformed JSON is refused");
        Assert((await localApi.PostAsync("/api/localsend", token, "{\"enabled\":\"yes\"}")).StatusCode == 400,
            "a non-boolean toggle is refused");
        Assert((await localApi.PostAsync("/api/localsend", null, "{\"enabled\":true}")).StatusCode == 401,
            "changing the setting requires the token");
    }

    // 14. LAN sending: peers come from discovery, and a send result is reported honestly.
    {
        var localSend = new FakeLocalSendSettings();
        var peers = new FakeLocalSendPeers();
        var sendApi = new DashboardApi(center, audit, token, store, null, null, null, localSend, peers);

        var state = sendApi.Get("/api/localsend", token);
        using (var document = JsonDocument.Parse(state.Body))
        {
            Assert(document.RootElement.GetProperty("discoveryRunning").GetBoolean(), "discovery state is exposed");
            var list = document.RootElement.GetProperty("peers");
            Assert(list.GetArrayLength() == 1, "discovered peers are listed");
            Assert(list[0].GetProperty("alias").GetString() == "Pixel", "the peer alias is reported");
            Assert(list[0].GetProperty("endpoint").GetString()!.Contains("53317", StringComparison.Ordinal),
                "the peer endpoint is usable");
        }

        Assert((await sendApi.PostAsync("/api/localsend/send", null, "{}")).StatusCode == 401,
            "sending requires the token");
        Assert((await sendApi.PostAsync("/api/localsend/send", token, "{}")).StatusCode == 400,
            "a send without a target is refused");
        Assert((await sendApi.PostAsync("/api/localsend/send", token,
                "{\"fingerprint\":\"fp-1\"}")).StatusCode == 400,
            "a send without files is refused");

        var sent = await sendApi.PostAsync("/api/localsend/send", token,
            "{\"fingerprint\":\"fp-1\",\"paths\":[\"D:\\\\a.png\",\"D:\\\\b.png\"]}");
        Assert(sent.StatusCode == 200, "a send to a known peer succeeds");
        using (var document = JsonDocument.Parse(sent.Body))
        {
            Assert(document.RootElement.GetProperty("uploadedFiles").GetInt32() == 2, "the file count is reported");
        }

        var gone = await sendApi.PostAsync("/api/localsend/send", token,
            "{\"fingerprint\":\"gone\",\"paths\":[\"D:\\\\a.png\"]}");
        Assert(gone.StatusCode == 409, "a send to a peer that is no longer there is a conflict, not success");
    }

    // 15. Pairing: the code shows once, the group key never appears, and every action needs the token.
    {
        Assert(api.Get("/api/pairing", token).StatusCode == 503,
            "without a pairing service the endpoint says unavailable");

        var pairing = new FakePairingControl();
        var pairingApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, pairing);

        Assert(pairingApi.Get("/api/pairing", null).StatusCode == 401, "pairing state needs the token");

        var view = pairingApi.Get("/api/pairing", token);
        Assert(view.StatusCode == 200, "pairing state is readable with the token");
        using (var document = JsonDocument.Parse(view.Body))
        {
            var root = document.RootElement;
            Assert(!root.GetProperty("enabled").GetBoolean(), "pairing starts off");
            Assert(!root.GetProperty("listening").GetBoolean(), "nothing is listening at first");
            Assert(root.GetProperty("deviceId").GetString() == "DEVFAKE0001", "the device id is reported");
            Assert(root.GetProperty("activeGroupId").GetString() == "GRPHOME", "the active group is reported");
            Assert(root.GetProperty("capabilities").GetArrayLength() > 0, "the capability catalogue is published");

            var groups = root.GetProperty("groups");
            Assert(groups.GetArrayLength() == 1, "groups are listed");
            Assert(groups[0].GetProperty("keyEpoch").GetInt32() == 2, "the key epoch is exposed");
            Assert(groups[0].GetProperty("keyFingerprint").GetString() == "AAAA-BBBB-CCCC", "the key fingerprint is exposed");
            Assert(groups[0].GetProperty("active").GetBoolean(), "the current group is marked");

            var members = groups[0].GetProperty("members");
            Assert(members.GetArrayLength() == 1, "members are listed");
            Assert(members[0].GetProperty("displayName").GetString() == "手机", "the member label is reported");
            Assert(members[0].GetProperty("capabilities").GetArrayLength() == 0,
                "a freshly paired device shows no capabilities");

            // The whole payload must not contain anything that could reconstruct the group key.
            Assert(!view.Body.Contains("groupKey", StringComparison.OrdinalIgnoreCase),
                "the payload never mentions a group key");
            Assert(!view.Body.Contains("wrapped", StringComparison.OrdinalIgnoreCase),
                "the payload never carries wrapped key material");
        }

        var invite = await pairingApi.PostAsync("/api/pairing/invites", token, "{\"groupId\":\"GRPHOME\"}");
        Assert(invite.StatusCode == 200, "an invite can be created");
        using (var document = JsonDocument.Parse(invite.Body))
        {
            Assert(document.RootElement.GetProperty("code").GetString() == "123456",
                "the code is returned exactly once, by the call that created it");
        }

        var refusedInvite = await pairingApi.PostAsync("/api/pairing/invites", token, "{\"groupId\":\"GRPNONE\"}");
        Assert(refusedInvite.StatusCode == 409, "an unknown group is refused as a conflict");
        Assert(!refusedInvite.Body.Contains("code", StringComparison.Ordinal),
            "a refused invite returns no code");

        Assert((await pairingApi.PostAsync("/api/pairing/groups", token, "{}")).StatusCode == 400,
            "creating a group without a name is a client error");
        Assert((await pairingApi.PostAsync("/api/pairing/groups", token, "{\"name\":\"家用\"}")).StatusCode == 200,
            "a group can be created");
        Assert(pairing.CreatedGroup == "家用", "the name reaches the service");

        Assert((await pairingApi.PostAsync("/api/pairing/settings", token, "{\"enabled\":true}")).StatusCode == 200,
            "turning pairing on is accepted");
        Assert(pairing.Applied == (true, null, null), "the toggle reaches the service");
        Assert((await pairingApi.PostAsync("/api/pairing/settings", null, "{\"enabled\":true}")).StatusCode == 401,
            "turning pairing on requires the token");
        Assert((await pairingApi.PostAsync("/api/pairing/settings", token, "{\"port\":80}")).StatusCode == 409,
            "a privileized port is refused as a conflict");
        Assert((await pairingApi.PostAsync("/api/pairing/settings", token, "{}")).StatusCode == 400,
            "an empty settings update is a client error");

        var grant = await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/members/DEVPIXEL/grant", token,
            "{\"capability\":\"FileTransfer\"}");
        Assert(grant.StatusCode == 200, "a capability can be granted through the API");
        Assert(pairing.LastGrant == ("GRPHOME", "DEVPIXEL", "FileTransfer"), "the grant reaches the service with its arguments");

        Assert((await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/members/DEVPIXEL/grant", null,
                "{\"capability\":\"FileTransfer\"}")).StatusCode == 401,
            "granting a capability requires the token");
        Assert((await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/members/DEVPIXEL/grant", token,
                "{\"capability\":\"Nonsense\"}")).StatusCode == 409,
            "an unknown capability is refused as a conflict");

        Assert((await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/members/DEVPIXEL/remove", token, null)).StatusCode == 200,
            "a member can be removed");
        Assert(pairing.LastRemoved == ("GRPHOME", "DEVPIXEL"), "removal reaches the service");
        Assert((await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/rotate", token, null)).StatusCode == 200,
            "the group key can be rotated");
        Assert((await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/active", token, null)).StatusCode == 200,
            "the active group can be switched");
        Assert((await pairingApi.PostAsync("/api/pairing/invites/INVX/cancel", token, null)).StatusCode == 200,
            "an invite can be cancelled");
        Assert((await pairingApi.PostAsync("/api/pairing/groups/GRPHOME/unknown", token, null)).StatusCode == 404,
            "an unknown pairing route is a 404");
    }

    // 16. Transfers: paired devices are the targets, and every send needs the token and arguments.
    {
        Assert(api.Get("/api/transfer", token).StatusCode == 503,
            "without a transfer service the endpoint says unavailable");

        var transfer = new FakeTransferControl();
        var transferApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, transfer);

        Assert(transferApi.Get("/api/transfer", null).StatusCode == 401, "transfer state needs the token");

        var view = transferApi.Get("/api/transfer", token);
        Assert(view.StatusCode == 200, "transfer state is readable with the token");
        using (var document = JsonDocument.Parse(view.Body))
        {
            var root = document.RootElement;
            Assert(!root.GetProperty("enabled").GetBoolean(), "transfers start disabled");
            Assert(root.GetProperty("destinationRoot").GetString() == @"D:\received", "the destination is reported");
            Assert(root.GetProperty("hostDeviceId").GetString() == "DEVHOST0001", "the host device is reported");

            var peers = root.GetProperty("peers");
            Assert(peers.GetArrayLength() == 1, "paired devices are offered as targets");
            Assert(peers[0].GetProperty("displayName").GetString() == "平板", "the peer label is reported");
            Assert(peers[0].GetProperty("groupName").GetString() == "家用", "the peer's group is reported");

            Assert(root.GetProperty("jobs").GetArrayLength() == 1, "recent transfers are listed");
            Assert(root.GetProperty("received").GetArrayLength() == 1, "received files are listed");

            // Nothing about frames or keys may leak through this surface.
            Assert(!view.Body.Contains("groupKey", StringComparison.OrdinalIgnoreCase), "no key material is exposed");
            Assert(!view.Body.Contains("sealed", StringComparison.OrdinalIgnoreCase), "no sealed payloads are exposed");
        }

        Assert((await transferApi.PostAsync("/api/transfer/send", null, "{}")).StatusCode == 401,
            "sending requires the token");
        Assert((await transferApi.PostAsync("/api/transfer/send", token, "{}")).StatusCode == 400,
            "a send without a device is a client error");
        Assert((await transferApi.PostAsync("/api/transfer/send", token, "{\"deviceId\":\"DEVPIXEL\"}")).StatusCode == 400,
            "a send without files is a client error");
        Assert((await transferApi.PostAsync("/api/transfer/send", token, "not json")).StatusCode == 400,
            "malformed JSON is refused");

        var sent = await transferApi.PostAsync("/api/transfer/send", token,
            "{\"deviceId\":\"DEVPIXEL\",\"paths\":[\"D:\\\\a.png\",\"D:\\\\b.png\"]}");
        Assert(sent.StatusCode == 200, $"a valid send reaches the service: {sent.Body}");
        Assert(transfer.LastSend == ("DEVPIXEL", 2), "the send carries the device and both paths");

        var refused = await transferApi.PostAsync("/api/transfer/send", token,
            "{\"deviceId\":\"GONE\",\"paths\":[\"D:\\\\a.png\"]}");
        Assert(refused.StatusCode == 409, "a refused send is reported as a conflict, not as success");
    }

    // 17. Notifications: the app's own history, read state and preferences over the API.
    {
        Assert(api.Get("/api/notifications", token).StatusCode == 503,
            "without notification services the endpoint says unavailable");

        var notificationSettings = new FakeNotificationSettings();
        var notificationCenter = new MyAiAssistant.Services.Notifications.NotificationCenter(
            notificationSettings, Path.Combine(directory, "notifications"));
        var notifApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null,
            notificationSettings, notificationCenter);

        Assert(notifApi.Get("/api/notifications", null).StatusCode == 401, "notification state needs the token");

        notificationCenter.Add(MyAiAssistant.Services.Notifications.NotificationKind.ApprovalPending,
            "需要你的确认", "写入 D:\\Dev\\a.txt", "t1", "i1",
            MyAiAssistant.Services.Notifications.NotificationSeverity.Warning);

        var state = notifApi.Get("/api/notifications", token);
        Assert(state.StatusCode == 200, "notification state is readable with the token");
        using (var document = JsonDocument.Parse(state.Body))
        {
            var root = document.RootElement;
            Assert(root.GetProperty("unread").GetInt32() == 1, "the unread count is reported");
            Assert(root.GetProperty("items").GetArrayLength() == 1, "the history is listed");

            var entry = root.GetProperty("items")[0];
            Assert(entry.GetProperty("kind").GetString() == "ApprovalPending", "the kind is reported");
            Assert(entry.GetProperty("unread").GetBoolean(), "and it starts unread");
            Assert(entry.GetProperty("actions").GetArrayLength() == 0, "no actions were attached to this one");
        }

        var id = notificationCenter.Recent()[0].Id;
        Assert((await notifApi.PostAsync("/api/notifications/read", null, "{}")).StatusCode == 401,
            "marking read requires the token");
        Assert((await notifApi.PostAsync("/api/notifications/read", token, "{}")).StatusCode == 400,
            "marking read without an id is a client error");
        Assert((await notifApi.PostAsync("/api/notifications/read", token, "{\"id\":\"n-nope\"}")).StatusCode == 404,
            "an unknown notification is a 404, not a silent success");
        Assert((await notifApi.PostAsync("/api/notifications/read", token, "{\"id\":\"" + id + "\"}")).StatusCode == 200,
            "marking read works");
        Assert(notificationCenter.UnreadCount == 0, "and it reaches the history");

        Assert((await notifApi.PostAsync("/api/notifications/read-all", token, null)).StatusCode == 200,
            "mark all read is accepted");
        Assert((await notifApi.PostAsync("/api/notifications/clear", token, null)).StatusCode == 200,
            "clearing the history is accepted");
        Assert(notificationCenter.Recent().Count == 0, "the history is empty afterwards");

        Assert((await notifApi.PostAsync("/api/notifications/settings", token, "{}")).StatusCode == 400,
            "an empty settings update is a client error");
        Assert((await notifApi.PostAsync("/api/notifications/settings", token, "not json")).StatusCode == 400,
            "malformed JSON is refused");
        Assert((await notifApi.PostAsync("/api/notifications/settings", null, "{\"enabled\":false}")).StatusCode == 401,
            "changing preferences requires the token");

        var applied = await notifApi.PostAsync("/api/notifications/settings", token,
            "{\"enabled\":false,\"taskCompleted\":false}");
        Assert(applied.StatusCode == 200, $"a preference change is accepted: {applied.Body}");
        Assert(!notificationSettings.Current.Enabled && !notificationSettings.Current.TaskCompleted,
            "the change reaches the settings store");
    }

    // Home Assistant: off until wired, token-gated once wired, and the view never carries a token.
    {
        var disabledApi = new DashboardApi(center, audit, token, store);
        Assert(disabledApi.Get("/api/homeassistant", token).StatusCode == 503,
            "without a home assistant client the endpoint says unavailable");
        Assert((await disabledApi.PostAsync("/api/homeassistant/connect", token, "{}")).StatusCode == 503,
            "home assistant actions are unavailable too");

        var ha = new DashboardTests.FakeHomeAssistantControl();
        var haApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null, null, null, ha);

        Assert(haApi.Get("/api/homeassistant", null).StatusCode == 401, "home assistant state needs the token");

        var read = haApi.Get("/api/homeassistant", token);
        Assert(read.StatusCode == 200, "home assistant state is readable with the token");
        using (var document = JsonDocument.Parse(read.Body))
        {
            var root = document.RootElement;
            Assert(root.GetProperty("connected").GetBoolean(), "the connection state is reported");
            Assert(root.GetProperty("entities")[0].GetProperty("entityId").GetString() == "light.kitchen",
                "entities are listed");
            Assert(root.GetProperty("scenes").GetArrayLength() == 1, "scenes are listed");
            Assert(!read.Body.Contains("accessToken", StringComparison.Ordinal), "the view never carries a token");
            Assert(!read.Body.Contains("refreshToken", StringComparison.Ordinal), "and no refresh token either");
        }

        var settingsResult = await haApi.PostAsync("/api/homeassistant/settings", token,
            "{\"serverUrl\":\"192.168.1.10:8123\"}");
        Assert(settingsResult.StatusCode == 200 && ha.LastSettings == "192.168.1.10:8123",
            "the address reaches the control");
        Assert((await haApi.PostAsync("/api/homeassistant/settings", token, "{\"serverUrl\":\"ftp://x\"}")).StatusCode == 409,
            "a non-http address is refused rather than silently dropped");

        var begin = await haApi.PostAsync("/api/homeassistant/authorize", token, "{}");
        using (var document = JsonDocument.Parse(begin.Body))
            Assert(document.RootElement.GetProperty("authorizeUrl").GetString()!.Contains("auth/authorize"),
                "the authorize link is handed to the page");

        var callResult = await haApi.PostAsync("/api/homeassistant/call", token,
            "{\"domain\":\"light\",\"service\":\"turn_on\",\"entityId\":\"light.kitchen\"}");
        Assert(callResult.StatusCode == 200 && ha.LastCall == "light.turn_on|light.kitchen",
            "a service call reaches the control");
        Assert((await haApi.PostAsync("/api/homeassistant/call", null, "{}")).StatusCode == 401,
            "service calls require the token");

        Assert((await haApi.PostAsync("/api/homeassistant/signout", token, "{}")).StatusCode == 200 && ha.SignedOut,
            "signing out reaches the control");
    }

    // Account and wallpaper: off until wired, token-gated once wired, and never a leak.
    {
        var disabledApi = new DashboardApi(center, audit, token, store);
        Assert(disabledApi.Get("/api/account", token).StatusCode == 503,
            "without an account control the endpoint says unavailable");
        Assert(disabledApi.Get("/api/wallpaper", token).StatusCode == 503,
            "without a wallpaper control the endpoint says unavailable");
        Assert((await disabledApi.PostAsync("/api/account/signin", token, "{}")).StatusCode == 503,
            "signing in with no account control is refused, not silently accepted");

        var account = new FakeAccountControl();
        var wallpaper = new FakeWallpaperControl();
        var graphApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, account, wallpaper);

        Assert(graphApi.Get("/api/account", null).StatusCode == 401, "account state needs the token");
        Assert(graphApi.Get("/api/wallpaper", null).StatusCode == 401, "wallpaper state needs the token");

        var accountState = graphApi.Get("/api/account", token);
        Assert(accountState.StatusCode == 200, "account state is readable with the token");
        Assert(!accountState.Body.Contains("password", StringComparison.OrdinalIgnoreCase),
            "account state never carries a password");
        Assert(!accountState.Body.Contains("refreshToken", StringComparison.OrdinalIgnoreCase),
            "account state never carries a refresh token");
        using (var document = JsonDocument.Parse(accountState.Body))
        {
            var root = document.RootElement;
            Assert(root.GetProperty("signedIn").GetBoolean(), "the signed-in flag is reported");
            Assert(root.GetProperty("maySync").GetBoolean(), "the sync permission is reported");
            Assert(root.GetProperty("vaultLimits").GetArrayLength() > 0,
                "the vault's limits travel with the state so the page can show them");
        }

        var signedIn = await graphApi.PostAsync("/api/account/signin", token,
            "{\"email\":\"ada@example.com\",\"password\":\"correct horse\"}");
        Assert(signedIn.StatusCode == 200 && account.LastSignIn == ("ada@example.com", "correct horse"),
            "signing in reaches the control with the typed credentials");

        var badJson = await graphApi.PostAsync("/api/account/signin", token, "{not json");
        Assert(badJson.StatusCode == 400, "a malformed sign-in body is a 400, not a crash");

        var signOutAll = await graphApi.PostAsync("/api/account/signout", token, "{\"everywhere\":true}");
        Assert(signOutAll.StatusCode == 200 && account.LastSignOutEverywhere,
            "signing out everywhere is passed through as such");
        var signOutOne = await graphApi.PostAsync("/api/account/signout", token, "{\"everywhere\":false}");
        Assert(signOutOne.StatusCode == 200 && !account.LastSignOutEverywhere,
            "the default sign-out is the current session only");

        var wallpaperState = graphApi.Get("/api/wallpaper", token);
        Assert(wallpaperState.StatusCode == 200, "wallpaper state is readable with the token");
        using (var document = JsonDocument.Parse(wallpaperState.Body))
        {
            Assert(document.RootElement.GetProperty("tiers").GetArrayLength() == 4,
                "the four quality tiers are offered");
        }

        await graphApi.PostAsync("/api/wallpaper/enabled", token, "{\"enabled\":true}");
        Assert(wallpaper.LastEnabled, "turning the wallpaper on reaches the control");
        await graphApi.PostAsync("/api/wallpaper/quality", token, "{\"quality\":\"TwoK60\"}");
        Assert(wallpaper.LastQuality == MyAiAssistant.Services.Wallpaper.WallpaperQuality.TwoK60,
            "the chosen tier reaches the control");
        await graphApi.PostAsync("/api/wallpaper/clear", token, "{}");
        Assert(wallpaper.Cleared, "clearing the library reaches the control");
    }
    // Task-summary sync: off until wired, token-gated once wired, and revoking is a real endpoint.
    {
        var disabledApi = new DashboardApi(center, audit, token, store);
        Assert(disabledApi.Get("/api/summary-sync", token).StatusCode == 503,
            "without a summary-sync control the endpoint says unavailable");

        var summary = new DashboardTests.FakeSummarySyncControl();
        var summaryApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null,
            null, null, null, null, summary);

        Assert(summaryApi.Get("/api/summary-sync", null).StatusCode == 401,
            "summary-sync state needs the token");

        var state = summaryApi.Get("/api/summary-sync", token);
        Assert(state.StatusCode == 200, "summary-sync state is readable with the token");
        using (var document = JsonDocument.Parse(state.Body))
        {
            var root = document.RootElement;
            Assert(!root.GetProperty("enabled").GetBoolean(), "it starts disabled");
            Assert(root.GetProperty("pairedDeviceCount").GetInt32() == 1, "paired devices are counted");
            Assert(root.GetProperty("devices")[0].GetProperty("deviceName").GetString() == "Pixel 8",
                "the device is listed");
        }

        Assert((await summaryApi.PostAsync("/api/summary-sync/settings", null, "{\"enabled\":true}")).StatusCode == 401,
            "changing the switch requires the token");
        Assert((await summaryApi.PostAsync("/api/summary-sync/settings", token, "{}")).StatusCode == 400,
            "a body without enabled is a client error");
        Assert((await summaryApi.PostAsync("/api/summary-sync/settings", token, "not json")).StatusCode == 400,
            "malformed JSON is refused");

        var applied = await summaryApi.PostAsync("/api/summary-sync/settings", token, "{\"enabled\":true}");
        Assert(applied.StatusCode == 200 && summary.LastApplied == true, "the switch reaches the control");

        var pairControl = await summaryApi.PostAsync("/api/summary-sync/pair-control", token, "{\"enabled\":true}");
        Assert(pairControl.StatusCode == 200 && summary.LastAppliedPairControl == true,
            "the paired-control switch is separate and reaches the control");
        Assert((await summaryApi.PostAsync("/api/summary-sync/pair-control", token, "{}")).StatusCode == 400,
            "the paired-control switch needs an explicit value");
        using (var document = JsonDocument.Parse(summaryApi.Get("/api/summary-sync", token).Body))
            Assert(document.RootElement.GetProperty("pairControlEnabled").GetBoolean(),
                "the state reports the paired-control switch");

        var revoked = await summaryApi.PostAsync("/api/summary-sync/devices/Pixel%208/revoke", token, null);
        Assert(revoked.StatusCode == 200 && summary.LastRevoked == "Pixel 8",
            "revoking a device reaches the control, with the name unescaped");

        var unknown = await summaryApi.PostAsync("/api/summary-sync/devices/Nope/revoke", token, null);
        Assert(unknown.StatusCode == 409, "revoking an unknown device is a conflict, not a silent success");
    }

    // Screen session: the pause / resume / stop buttons, and stop really means stop.
    {
        var disabledApi = new DashboardApi(center, audit, token, store);
        Assert(disabledApi.Get("/api/screen", token).StatusCode == 503,
            "without a screen session the endpoint says unavailable");

        var screen = new DashboardTests.FakeScreenSessionControl();
        var screenApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null,
            null, null, null, null, null, screen);

        Assert(screenApi.Get("/api/screen", null).StatusCode == 401, "screen state needs the token");

        var state = screenApi.Get("/api/screen", token);
        Assert(state.StatusCode == 200, "screen state is readable with the token");
        using (var document = JsonDocument.Parse(state.Body))
        {
            var root = document.RootElement;
            Assert(root.GetProperty("state").GetString() == "Running", "a fresh session runs");
            Assert(root.GetProperty("supported").GetBoolean(), "the platform verdict is reported");
            Assert(root.GetProperty("platform").GetString() == "windows", "the platform is named");
        }

        Assert((await screenApi.PostAsync("/api/screen/pause", null, null)).StatusCode == 401,
            "pausing requires the token");

        var paused = await screenApi.PostAsync("/api/screen/pause", token, null);
        Assert(paused.StatusCode == 200, "pausing is accepted");
        using (var document = JsonDocument.Parse(screenApi.Get("/api/screen", token).Body))
            Assert(document.RootElement.GetProperty("state").GetString() == "Paused", "the state really changed");

        Assert((await screenApi.PostAsync("/api/screen/resume", token, null)).StatusCode == 200,
            "resuming is accepted");
        Assert((await screenApi.PostAsync("/api/screen/stop", token, null)).StatusCode == 200, "stopping works");

        var stopped = await screenApi.PostAsync("/api/screen/resume", token, null);
        Assert(stopped.StatusCode == 409, "a stopped session refuses to resume, and says so");
        using (var document = JsonDocument.Parse(screenApi.Get("/api/screen", token).Body))
            Assert(document.RootElement.GetProperty("state").GetString() == "Stopped", "it stays stopped");

        var unsupported = new DashboardTests.FakeScreenSessionControl { Supported = false };
        var unsupportedApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null,
            null, null, null, null, null, unsupported);
        using (var document = JsonDocument.Parse(unsupportedApi.Get("/api/screen", token).Body))
        {
            Assert(!document.RootElement.GetProperty("supported").GetBoolean(), "an unsupported platform is flagged");
            Assert(document.RootElement.GetProperty("unsupportedReason").GetString()!.Contains("验证", StringComparison.Ordinal),
                "and the reason is shown");
        }
    }

    // MCP backend: off until wired, and starting/stopping goes through the control.
    {
        var disabledApi = new DashboardApi(center, audit, token, store);
        Assert(disabledApi.Get("/api/mcp", token).StatusCode == 503,
            "without an MCP backend the endpoint says unavailable");

        var mcp = new DashboardTests.FakeMcpStatus();
        var mcpApi = new DashboardApi(center, audit, token, store, null, null, null, null, null, null, null,
            null, null, null, null, null, null, mcp);

        Assert(mcpApi.Get("/api/mcp", null).StatusCode == 401, "MCP state needs the token");

        using (var document = JsonDocument.Parse(mcpApi.Get("/api/mcp", token).Body))
            Assert(!document.RootElement.GetProperty("connected").GetBoolean(), "it starts disconnected");

        Assert((await mcpApi.PostAsync("/api/mcp/start", null, null)).StatusCode == 401,
            "starting the server requires the token");

        var started = await mcpApi.PostAsync("/api/mcp/start", token, null);
        Assert(started.StatusCode == 200, "starting is accepted");
        using (var document = JsonDocument.Parse(mcpApi.Get("/api/mcp", token).Body))
        {
            var root = document.RootElement;
            Assert(root.GetProperty("connected").GetBoolean(), "the state reports connected");
            Assert(root.GetProperty("toolNames")[0].GetString() == "click", "published tools are listed");
        }

        Assert((await mcpApi.PostAsync("/api/mcp/stop", token, null)).StatusCode == 200, "stopping is accepted");
        using (var document = JsonDocument.Parse(mcpApi.Get("/api/mcp", token).Body))
            Assert(!document.RootElement.GetProperty("connected").GetBoolean(), "and the tools are gone");
    }

    // --- WebChat control surface is gone -----------------------------------
    // 决策 Q1/Q17：保留 WebSocket 服务本身（配置在 config.json 里），但控制中心的卡片和
    // /api/webchat 系列接口都删掉。没有控制对象可注入，也没有接口可调用。
    {
        var withoutWebChat = new DashboardApi(center, audit, token, store);
        Assert(withoutWebChat.Get("/api/webchat", token).StatusCode == 404,
            "the webchat state endpoint is gone");
        Assert((await withoutWebChat.PostAsync("/api/webchat/start", token, null)).StatusCode == 404,
            "the webchat start endpoint is gone");
        Assert((await withoutWebChat.PostAsync("/api/webchat/stop", token, null)).StatusCode == 404,
            "the webchat stop endpoint is gone");
    }

    // --- 控制中心页面与它的脚本必须对得上 ----------------------------------
    {
        var page = WebDashboardService.Page;

        // 网页对话卡片已按决策 Q1/Q17 移除：不再有按钮、不再轮询对应端点。
        // 页面脚本若还留着对已删元素的 $('wc…') 引用，加载时就会抛错并静默失效，
        // 所以下面「脚本引用的元素必须存在」那条检查会一并守住这件事。
        Assert(!page.Contains("id=\"wcStartBtn\"", StringComparison.Ordinal),
            "the removed web-chat card does not leave its start button behind");
        Assert(!page.Contains("controlWebChat(", StringComparison.Ordinal),
            "and its start/stop handler went with it");
        Assert(!page.Contains("loadWebChat();", StringComparison.Ordinal),
            "and it is no longer refreshed with the rest of the page");
        Assert(!page.Contains("网页内嵌对话", StringComparison.Ordinal),
            "the control-centre page cannot show the removed WebChat platform name");
        Assert(!page.Contains("/api/webchat", StringComparison.Ordinal),
            "and its script no longer reaches for the removed webchat endpoints");

        // Account/wallpaper actions used to call showResult(...) with no definition, and the
        // refresh loop never loaded those two sections; the real window stayed on "读取中…".
        Assert(page.Contains("function showResult(el, status, body)", StringComparison.Ordinal),
            "the shared action-result helper is actually defined");
        var refreshMatch = System.Text.RegularExpressions.Regex.Match(page, @"function refresh\(\)\{([^}]*)\}");
        Assert(refreshMatch.Success
            && refreshMatch.Groups[1].Value.Contains("loadAccount();", StringComparison.Ordinal)
            && refreshMatch.Groups[1].Value.Contains("loadWallpaper();", StringComparison.Ordinal),
            "the periodic refresh loads the account and wallpaper panels");
        Assert(page.Contains("showResult($('accountState')", StringComparison.Ordinal)
            && page.Contains("accountMessageUntil", StringComparison.Ordinal)
            && page.Contains("wallpaperMessageUntil", StringComparison.Ordinal),
            "account/wallpaper action results stay readable across the next poll");

        // Every element the script reaches for must exist in the markup: a handler bound to a
        // missing id throws at load and the page quietly stops working past that point.
        var referenced = System.Text.RegularExpressions.Regex
            .Matches(page, @"\$\('([A-Za-z0-9_]+)'\)")
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .ToArray();
        var missing = referenced.Where(id => !page.Contains($"id=\"{id}\"", StringComparison.Ordinal)).ToArray();
        Assert(missing.Length == 0, "every element the script touches exists: " + string.Join(",", missing));
    }

    // --- 网页对话已移除：页面与入口都不再存在 ------------------------------
    // 决策 Q1/Q17：浏览器对话页整个拿掉，本机 WebSocket 能力保留但不在 UI 出现。
    // 这个块守住"移除是真的"，防止有人后来把页面又挂回来却不更新文档。
    {
        var port = 18000 + Random.Shared.Next(0, 2000);
        var dashboard = new WebDashboardService(center, audit, store, port: port);
        Assert(await dashboard.StartAsync(), "the dashboard binds a free port");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            var chat = await http.GetAsync(dashboard.Url + "chat");
            Assert(chat.StatusCode == System.Net.HttpStatusCode.NotFound,
                "GET /chat is gone, not silently served");

            var chatWithQuery = await http.GetAsync(dashboard.Url + "chat?port=9877");
            Assert(chatWithQuery.StatusCode == System.Net.HttpStatusCode.NotFound,
                "a query string does not resurrect the removed page");

            var index = await http.GetAsync(dashboard.Url.TrimEnd('/'));
            var indexBody = await index.Content.ReadAsStringAsync();
            Assert(index.StatusCode == System.Net.HttpStatusCode.OK, "the control centre still serves");
            Assert(!indexBody.Contains("网页对话", StringComparison.Ordinal),
                "the control centre no longer advertises a web chat section");
            Assert(!indexBody.Contains("网页内嵌对话", StringComparison.Ordinal),
                "the served page never contains the removed WebChat platform name");
            Assert(!indexBody.Contains("wcOpenBtn", StringComparison.Ordinal),
                "and no longer offers a button into the removed page");
        }
        finally
        {
            dashboard.Stop();
        }
    }

    // --- 消息平台账号：添加、启用/停用、删除；WebChat 只存在于 config.json ------
    {
        var config = new AppConfig();
        // A config.json-only WebChat account may exist in the file, but no UI/API surface may list
        // or manage it. The dropdown used to show "网页内嵌对话" while this account could never be
        // driven from the page.
        const string hiddenId = "wc-config";
        config.MessagingAccounts.Add(new MessagingAccount(hiddenId, PlatformKind.WebChat, "本机网页", true));
        var accounts = new MessagingAccountStore(() => config, saved => config = saved);
        var accountService = new MessagingAccountService(accounts);
        var accountsApi = new DashboardApi(center, audit, token, store, accounts, accountService);

        Assert(accountsApi.Get("/api/accounts", null).StatusCode == 401, "the account list needs the token");

        // The dropdown catalogue comes from /api/platforms: WebChat must not be offered there.
        using (var document = JsonDocument.Parse(accountsApi.Get("/api/platforms", token).Body))
        {
            var platforms = document.RootElement.GetProperty("platforms");
            Assert(platforms.GetArrayLength() == 16, "the dropdown catalogue hides config-only platforms");
            Assert(platforms.EnumerateArray().All(p => p.GetProperty("kind").GetString() != "WebChat"),
                "WebChat is absent from the dropdown catalogue");
            Assert(platforms.EnumerateArray().Count(p => p.GetProperty("implemented").GetBoolean()) == 3,
                "the three user-addable built platforms remain selectable");
        }
        Assert(!accountsApi.Get("/api/platforms", token).Body.Contains("网页内嵌对话", StringComparison.Ordinal),
            "the hidden WebChat display name never reaches the dropdown");

        // A hand-configured WebChat account is invisible in the account list.
        using (var document = JsonDocument.Parse(accountsApi.Get("/api/accounts", token).Body))
            Assert(document.RootElement.GetProperty("accounts").GetArrayLength() == 0,
                "a config-defined WebChat account is hidden from /api/accounts");

        // Adding one through the API is refused and stores nothing.
        var refusedWebChat = accountsApi.Post("/api/accounts", token,
            "{\"platform\":\"WebChat\",\"displayName\":\"本机网页\",\"credentials\":{}}");
        Assert(refusedWebChat.StatusCode == 409, "adding a WebChat account through the API is refused");
        Assert(!refusedWebChat.Body.Contains("\"ok\":true", StringComparison.Ordinal),
            "the refused add does not claim success");
        Assert(config.MessagingAccounts.Count == 1, "the refused add left the config-only account alone");

        // Every account action on the hidden id is refused, and the stored account is untouched.
        Assert((await accountsApi.PostAsync($"/api/accounts/{hiddenId}/probe", null, null)).StatusCode == 401,
            "account actions still require the token");
        Assert((await accountsApi.PostAsync($"/api/accounts/{hiddenId}/probe", token, null)).StatusCode == 400,
            "probing a WebChat account through the API is refused");
        var accountsOnlyApi = new DashboardApi(center, audit, token, store, accounts);
        Assert((await accountsOnlyApi.PostAsync($"/api/accounts/{hiddenId}/probe", token, null)).StatusCode == 400,
            "a hidden account is refused even when no probe service is wired");
        Assert((await accountsApi.PostAsync($"/api/accounts/{hiddenId}/disable", token, null)).StatusCode == 400,
            "disabling a WebChat account through the API is refused");
        Assert((await accountsApi.PostAsync($"/api/accounts/{hiddenId}/enable", token, null)).StatusCode == 400,
            "enabling a WebChat account through the API is refused");
        Assert((await accountsApi.PostAsync($"/api/accounts/{hiddenId}/remove", token, null)).StatusCode == 400,
            "removing a WebChat account through the API is refused");
        Assert(accounts.Find(hiddenId) is { Enabled: true },
            "the config-defined account keeps its enabled state");
        Assert(accounts.List().Count == 1, "the hidden account was not removed");

        // Normal accounts still work end to end; Telegram is the addable platform here.
        var added = accountsApi.Post("/api/accounts", token,
            "{\"platform\":\"Telegram\",\"displayName\":\"主号\",\"token\":\"123:secret-token\"}");
        Assert(added.StatusCode == 200, "a Telegram account can be added");
        var id = accounts.List().Single(a => a.Platform == PlatformKind.Telegram).Id;

        using (var document = JsonDocument.Parse(accountsApi.Get("/api/accounts", token).Body))
        {
            var listed = document.RootElement.GetProperty("accounts");
            Assert(listed.GetArrayLength() == 1, "only the Telegram account is listed");
            var first = listed[0];
            Assert(first.GetProperty("displayName").GetString() == "主号", "the new account is listed");
            Assert(first.GetProperty("platform").GetString() == "Telegram", "the listed platform is Telegram");
            Assert(!first.GetProperty("enabled").GetBoolean(), "a new account starts disabled");
        }
        Assert(!accountsApi.Get("/api/accounts", token).Body.Contains("本机网页", StringComparison.Ordinal),
            "the hidden WebChat account never leaks into the listed accounts");

        // Enabling is what lets a capability run at launch, and until this endpoint existed the
        // control centre had no way to reach that state at all.
        Assert((await accountsApi.PostAsync($"/api/accounts/{id}/enable", null, null)).StatusCode == 401,
            "enabling requires the token");

        var enabled = await accountsApi.PostAsync($"/api/accounts/{id}/enable", token, null);
        Assert(enabled.StatusCode == 200, "enabling is accepted");
        Assert(accounts.Find(id)!.Enabled, "the stored account is really enabled");
        using (var document = JsonDocument.Parse(accountsApi.Get("/api/accounts", token).Body))
            Assert(document.RootElement.GetProperty("accounts")[0].GetProperty("enabled").GetBoolean(),
                "the list reports it enabled");

        // Idempotent: a refreshed page re-sending the same intent must not see a conflict.
        var again = await accountsApi.PostAsync($"/api/accounts/{id}/enable", token, null);
        Assert(again.StatusCode == 200, "enabling twice is not an error");
        using (var document = JsonDocument.Parse(again.Body))
            Assert(!document.RootElement.GetProperty("changed").GetBoolean(), "the second call reports no change");

        Assert((await accountsApi.PostAsync($"/api/accounts/{id}/disable", token, null)).StatusCode == 200,
            "disabling is accepted");
        Assert(!accounts.Find(id)!.Enabled, "the stored account is really disabled");

        Assert((await accountsApi.PostAsync("/api/accounts/missing/enable", token, null)).StatusCode == 400,
            "enabling an unknown account is a client error, not a silent success");

        Assert((await accountsApi.PostAsync($"/api/accounts/{id}/remove", token, null)).StatusCode == 200,
            "removing is accepted");
        Assert(accounts.Find(id) is null, "the account is gone");
        Assert(accounts.Find(hiddenId) is not null,
            "only the config-defined WebChat account remains in the file");
    }

    // --- 配置落盘：密钥不能被就地改成密文，也不能重复加密 -----------------
    {
        var config = new AppConfig();
        config.LLM.Provider = "Kimi";
        config.LLM.ApiKey = "sk-plain-roundtrip";

        ConfigManager.Save(config);

        // Saving is a side effect on the file, not on the caller's object: the app keeps using
        // that object to talk to providers, and a ciphertext there would be sent as the key.
        Assert(config.LLM.ApiKey == "sk-plain-roundtrip", "saving leaves the caller's key alone");

        var storedPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        var stored = File.ReadAllText(storedPath);
        Assert(!stored.Contains("sk-plain-roundtrip", StringComparison.Ordinal),
            "the stored file does not contain the plaintext key");
        Assert(stored.Contains("Kimi", StringComparison.Ordinal), "the rest of the config is written as-is");

        var loaded = ConfigManager.Load();
        Assert(loaded.LLM.ApiKey == "sk-plain-roundtrip", "loading decrypts the key back");

        // Each Save protects again. If it protected the caller's object, a second save would
        // encrypt the ciphertext and the key would be unrecoverable.
        ConfigManager.Save(loaded);
        ConfigManager.Save(loaded);
        Assert(ConfigManager.Load().LLM.ApiKey == "sk-plain-roundtrip", "saving twice does not double-encrypt");
    }

    // --- 坏掉的 config.json：不能无声变成默认值，也不能被下一次保存覆盖 -------------
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        var backup = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;

        // Truncated JSON, which is what a crash or a full disk leaves behind.
        var garbage = "{ \"LLM\": { \"Provider\": \"Kimi\" ";
        var garbageBytes = System.Text.Encoding.UTF8.GetBytes(garbage);

        try
        {
            File.WriteAllBytes(configPath, garbageBytes);

            var recovered = ConfigManager.Load(out var failure);
            Assert(failure is not null, "an unparseable config.json is reported, not silently swallowed");
            Assert(failure!.Contains("config.json", StringComparison.Ordinal), "the report names the file");
            Assert(recovered.LLM.Provider == new AppConfig().LLM.Provider && recovered.LLM.ApiKey == "",
                "the app still starts, on defaults, instead of throwing");

            var kept = Directory.GetFiles(AppContext.BaseDirectory, "config.json.bad-*");
            Assert(kept.Length == 1, "the unreadable file is moved aside before anything can overwrite it");
            Assert(File.ReadAllBytes(kept[0]).SequenceEqual(garbageBytes),
                "the kept-aside copy is byte-for-byte the original");
            Assert(!File.Exists(configPath), "the unreadable file is no longer sitting where Save writes");
            Assert(failure!.Contains(Path.GetFileName(kept[0]), StringComparison.Ordinal),
                "the report tells the user where the old file went");

            ConfigManager.Load(out var secondFailure);
            Assert(secondFailure is null, "the failure is reported once, not on every later load");

            var fresh = new AppConfig();
            fresh.LLM.ApiKey = "sk-after-quarantine";
            ConfigManager.Save(fresh);
            Assert(File.ReadAllBytes(kept[0]).SequenceEqual(garbageBytes),
                "a later save leaves the kept-aside copy untouched");
            Assert(ConfigManager.Load().LLM.ApiKey == "sk-after-quarantine",
                "saving after a failed load produces a config that loads again");
        }
        finally
        {
            foreach (var stale in Directory.GetFiles(AppContext.BaseDirectory, "config.json.bad-*"))
                File.Delete(stale);
            if (backup is null)
            {
                if (File.Exists(configPath)) File.Delete(configPath);
            }
            else File.WriteAllBytes(configPath, backup);
        }
    }

    // --- 一个没加密的字段不该把整个凭据库锁死 -----------------------------
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        var lockPath = Path.Combine(AppContext.BaseDirectory, "keylock.dat");
        var backup = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;

        try
        {
            if (File.Exists(lockPath)) File.Delete(lockPath);
            Assert(!ApiKeyProtector.IsLocked(), "the vault starts unlocked");

            // A hand-edited config.json: this key never went through Protect, so it is not base64.
            File.WriteAllText(configPath,
                JsonSerializer.Serialize(new { LLM = new { Provider = "Kimi", ApiKey = "sk-never-encrypted" } }));

            var first = ConfigManager.Load();
            Assert(first.LLM.ApiKey == "", "a value that is not ciphertext is not handed back as a key");

            // The app reads the config on many paths; every read decrypts the same field again.
            // Counting each of them as a wrong guess is how one stored plaintext key locks the
            // vault — and the lock makes the *other* keys unreadable for half an hour.
            for (var i = 0; i < 10; i++) ConfigManager.Load();
            Assert(!ApiKeyProtector.IsLocked(), "re-reading a config with an unencrypted value does not lock the vault");

            var good = new AppConfig();
            good.LLM.ApiKey = "sk-good-key";
            ConfigManager.Save(good);
            Assert(ConfigManager.Load().LLM.ApiKey == "sk-good-key",
                "a properly encrypted key still reads back afterwards");

            // The throttle itself still has to bite, or the line above would only be proving that
            // it was disabled. Five well-formed-but-wrong ciphertexts are a real guess: they count,
            // and the fifth one locks the vault.
            var wrong = Convert.ToBase64String(new byte[80]);
            for (var i = 0; i < 4; i++)
            {
                Assert(ApiKeyProtector.Unprotect(wrong) == "", "a wrong ciphertext yields no key");
                Assert(!ApiKeyProtector.IsLocked(), "four wrong guesses are not yet a lockout");
            }

            ApiKeyProtector.Unprotect(wrong);
            Assert(ApiKeyProtector.IsLocked(), "the fifth wrong ciphertext locks the vault");
            Assert(ConfigManager.Load().LLM.ApiKey == "", "while locked, even a good key reads back empty");

            // "Locked" and "not configured" both come back as an empty key, but they need different
            // words: one of them is fixed by waiting, the other by entering a key.
            ConfigManager.Load(out var lockedReason);
            Assert(lockedReason is not null && lockedReason.Contains("锁定", StringComparison.Ordinal),
                "a locked vault says so instead of looking unconfigured: " + lockedReason);

            File.Delete(lockPath);
            Assert(!ApiKeyProtector.IsLocked(), "clearing the lock file unlocks the vault again");
            ConfigManager.Load(out var unlockedReason);
            Assert(unlockedReason is null, "an unlocked, readable config reports no reason at all");

            // Expiry. Locking for 30 minutes and waiting is not a test, so the lockout is aged by
            // writing the file the recorder would have written a minute late — the behaviour under
            // test is the comparison, not the clock.
            File.WriteAllBytes(lockPath, LockFile(5, DateTime.UtcNow.AddMinutes(-1)));
            Assert(!ApiKeyProtector.IsLocked(), "an expired lockout is not a lockout");
            Assert(ConfigManager.Load().LLM.ApiKey == "sk-good-key", "after expiry the stored key reads back");
            Assert(!File.Exists(lockPath), "a successful read clears the stored failure count");

            // And that clearing is not decoration: the count really is back to zero, so it takes
            // five more failures to lock again rather than one.
            for (var i = 0; i < 4; i++) ApiKeyProtector.Unprotect(wrong);
            Assert(!ApiKeyProtector.IsLocked(), "the count was reset: four more failures do not lock");
            ApiKeyProtector.Unprotect(wrong);
            Assert(ApiKeyProtector.IsLocked(), "the fifth locks again");
        }
        finally
        {
            if (File.Exists(lockPath)) File.Delete(lockPath);
            if (backup is null)
            {
                if (File.Exists(configPath)) File.Delete(configPath);
            }
            else File.WriteAllBytes(configPath, backup);
        }
    }

    // --- 主模型 key 为空时从 Pi 的 auth.json 兜底（方案 B） ---------------------
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        var lockPath = Path.Combine(AppContext.BaseDirectory, "keylock.dat");
        var backup = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;

        void SaveEmptyKeyConfig(string provider, string baseUrl)
        {
            var c = new AppConfig();
            c.LLM.Provider = provider;
            c.LLM.BaseUrl = baseUrl;
            c.LLM.Model = "test-model";
            c.LLM.ApiKey = "";
            ConfigManager.Save(c);
        }

        var authJson =
            "{\"deepseek\":{\"type\":\"api_key\",\"key\":\"sk-pi-deepseek\"}," +
            "\"moonshotai-cn\":{\"type\":\"api_key\",\"key\":\"sk-pi-moonshot-cn\"}," +
            "\"moonshotai\":{\"type\":\"api_key\",\"key\":\"sk-pi-moonshot\"}," +
            "\"xiaomi\":{\"type\":\"api_key\",\"key\":\"sk-pi-xiaomi\"}," +
            "\"zai\":{\"type\":\"oauth\",\"access\":\"oauth-access\",\"refresh\":\"oauth-refresh\",\"expires\":1234567890}," +
            "\"empty\":{\"type\":\"api_key\",\"key\":\"   \"}}";

        try
        {
            // 纯解析/匹配：host 优先、oauth 忽略、空 key 忽略、自定义代理不猜。
            var parsed = PiAuthKeySource.ParseAuthJson(authJson);
            Assert(parsed.TryGetValue("deepseek", out var parsedDeepSeek) && parsedDeepSeek == "sk-pi-deepseek",
                "api_key entries are parsed");
            Assert(parsed.TryGetValue("moonshotai-cn", out var parsedMoonshotCn) && parsedMoonshotCn == "sk-pi-moonshot-cn",
                "Kimi's moonshotai-cn entry is parsed");
            Assert(parsed.TryGetValue("moonshotai", out var parsedMoonshot) && parsedMoonshot == "sk-pi-moonshot",
                "Kimi's international moonshotai entry is parsed separately");
            Assert(parsed.TryGetValue("xiaomi", out var parsedXiaomi) && parsedXiaomi == "sk-pi-xiaomi",
                "MiMo's xiaomi entry is parsed");
            Assert(!parsed.ContainsKey("zai"), "oauth entries are ignored");
            Assert(!parsed.ContainsKey("empty"), "api_key entries with an empty key are ignored");

            Assert(PiAuthKeySource.MatchProviderKey("https://api.deepseek.com/v1/chat/completions", "Kimi", parsed)
                   == "sk-pi-deepseek",
                "DeepSeek endpoint matches deepseek by host, not by the app's provider label");
            Assert(PiAuthKeySource.MatchProviderKey("https://api.moonshot.cn/v1/chat/completions", "DeepSeek", parsed)
                   == "sk-pi-moonshot-cn",
                "the CN Kimi endpoint matches moonshotai-cn by host");
            Assert(PiAuthKeySource.MatchProviderKey("https://api.moonshot.ai/v1/chat/completions", "DeepSeek", parsed)
                   == "sk-pi-moonshot",
                "the international Kimi endpoint matches moonshotai by host");
            Assert(PiAuthKeySource.MatchProviderKey(
                       "https://api.moonshot.cn/v1/chat/completions", "Kimi",
                       PiAuthKeySource.ParseAuthJson("{\"moonshotai\":{\"type\":\"api_key\",\"key\":\"sk-pi-intl\"}}"))
                   is null,
                "an international moonshotai key is never used against the CN endpoint");
            Assert(PiAuthKeySource.MatchProviderKey("https://api.xiaomimimo.com/v1/chat/completions", "Kimi", parsed)
                   == "sk-pi-xiaomi",
                "MiMo endpoint matches xiaomi by host");
            Assert(PiAuthKeySource.MatchProviderKey("https://my-proxy.example.com/v1/chat/completions", "DeepSeek", parsed)
                   is null,
                "a custom proxy host is not guessed from the provider name");
            Assert(PiAuthKeySource.MatchProviderKey("", "DeepSeek", parsed) == "sk-pi-deepseek",
                "a missing BaseUrl falls back to the provider name");
            Assert(PiAuthKeySource.MatchProviderKey("not a url", "DeepSeek", parsed) is null,
                "an unparseable BaseUrl does not fall back to the provider name");
            Assert(PiAuthKeySource.MatchProviderKey("https://api.openai.com/v1/chat/completions", "OpenAI", parsed)
                   is null,
                "no matching auth entry yields null");

            var bothKimi = PiAuthKeySource.ParseAuthJson(
                "{\"moonshotai-cn\":{\"type\":\"api_key\",\"key\":\"sk-pi-cn\"}," +
                "\"moonshotai\":{\"type\":\"api_key\",\"key\":\"sk-pi-intl\"}}");
            Assert(PiAuthKeySource.MatchProviderKey("https://api.moonshot.cn/v1/chat/completions", "Kimi", bothKimi)
                   == "sk-pi-cn",
                "the CN provider is used for api.moonshot.cn");
            Assert(PiAuthKeySource.MatchProviderKey("https://api.moonshot.ai/v1/chat/completions", "Kimi", bothKimi)
                   == "sk-pi-intl",
                "the international provider is used for api.moonshot.ai");

            Assert(PiAuthKeySource.ParseAuthJson("{ not json").Count == 0,
                "malformed auth JSON parses to nothing, without throwing");
            Assert(PiAuthKeySource.ParseAuthJson("[]").Count == 0,
                "a non-object auth file parses to nothing");
            Assert(PiAuthKeySource.GetAuthPath() == Path.Combine(piAgentDir, "auth.json"),
                "PI_CODING_AGENT_DIR selects the auth file");

            // 真实用户形态：Kimi 配置 + 空 key + Pi 的 moonshotai 登录。
            WritePiAuth(authJson);
            ConfigManager.Save(new AppConfig());
            var kimiLoaded = ConfigManager.Load();
            Assert(kimiLoaded.LLM.ApiKey == "sk-pi-moonshot-cn",
                "an empty Kimi main-model key falls back to Pi's moonshotai-cn key");
            Assert(kimiLoaded.LLM.ApiKeyFromPiAuth, "the fallback key is marked as coming from Pi");

            SaveEmptyKeyConfig("DeepSeek", "https://api.deepseek.com/v1/chat/completions");
            var deepSeekLoaded = ConfigManager.Load();
            Assert(deepSeekLoaded.LLM.ApiKey == "sk-pi-deepseek" && deepSeekLoaded.LLM.ApiKeyFromPiAuth,
                "a DeepSeek main-model config falls back to Pi's deepseek key");

            SaveEmptyKeyConfig("MiMo", "https://api.xiaomimimo.com/v1/chat/completions");
            var mimoLoaded = ConfigManager.Load();
            Assert(mimoLoaded.LLM.ApiKey == "sk-pi-xiaomi" && mimoLoaded.LLM.ApiKeyFromPiAuth,
                "a MiMo main-model config falls back to Pi's xiaomi key");

            SaveEmptyKeyConfig("DeepSeek", "");
            Assert(ConfigManager.Load().LLM.ApiKey == "sk-pi-deepseek",
                "without a BaseUrl the provider name selects Pi's key");

            // oauth 登录不能当 API key 用。
            WritePiAuth("{\"moonshotai\":{\"type\":\"oauth\",\"access\":\"oauth-access\"," +
                        "\"refresh\":\"oauth-refresh\",\"expires\":1234567890}}");
            ConfigManager.Save(new AppConfig());
            var oauthLoaded = ConfigManager.Load();
            Assert(oauthLoaded.LLM.ApiKey == "" && !oauthLoaded.LLM.ApiKeyFromPiAuth,
                "an oauth login is not used as an API-key fallback");

            // 坏 JSON / 文件缺失：静默当作没有兜底，不抛异常。
            WritePiAuth("{ this is not json");
            ConfigManager.Save(new AppConfig());
            var badAuthLoaded = ConfigManager.Load();
            Assert(badAuthLoaded.LLM.ApiKey == "" && !badAuthLoaded.LLM.ApiKeyFromPiAuth,
                "malformed auth.json is handled as no fallback, not an exception");

            WritePiAuth(null);
            ConfigManager.Save(new AppConfig());
            var missingAuthLoaded = ConfigManager.Load();
            Assert(missingAuthLoaded.LLM.ApiKey == "",
                "a missing auth.json yields no fallback");

            // 有 auth 但没有当前服务商的条目：不兜底。
            WritePiAuth("{\"deepseek\":{\"type\":\"api_key\",\"key\":\"sk-pi-deepseek\"}}");
            ConfigManager.Save(new AppConfig()); // Kimi -> api.moonshot.cn
            var noMatchLoaded = ConfigManager.Load();
            Assert(noMatchLoaded.LLM.ApiKey == "" && !noMatchLoaded.LLM.ApiKeyFromPiAuth,
                "a config whose provider has no Pi entry stays unconfigured");

            // 自定义代理 host 不能凭 Provider 名套用 Pi 的 key。
            WritePiAuth("{\"deepseek\":{\"type\":\"api_key\",\"key\":\"sk-pi-deepseek\"}}");
            SaveEmptyKeyConfig("DeepSeek", "https://my-proxy.example.com/v1/chat/completions");
            var proxyLoaded = ConfigManager.Load();
            Assert(proxyLoaded.LLM.ApiKey == "" && !proxyLoaded.LLM.ApiKeyFromPiAuth,
                "a custom proxy host is never guessed into the Pi fallback");

            // Save：兜底 key 绝不落盘，其它字段照常保存；重新 Load 再次兜底。
            WritePiAuth(authJson);
            ConfigManager.Save(new AppConfig());
            var fallbackConfig = ConfigManager.Load();
            Assert(fallbackConfig.LLM.ApiKey == "sk-pi-moonshot-cn", "precondition: fallback is active before saving");
            fallbackConfig.Personality.Name = "PiFallbackName";
            ConfigManager.Save(fallbackConfig);
            var savedRaw = File.ReadAllText(configPath);
            Assert(!savedRaw.Contains("sk-pi-moonshot-cn", StringComparison.Ordinal),
                "the Pi fallback key is never written to config.json");
            using (var doc = JsonDocument.Parse(savedRaw))
            {
                Assert(doc.RootElement.GetProperty("LLM").GetProperty("ApiKey").GetString() == "",
                    "the main-model key is saved as an empty string");
            }
            Assert(savedRaw.Contains("PiFallbackName", StringComparison.Ordinal), "non-key settings still save");
            Assert(fallbackConfig.LLM.ApiKey == "sk-pi-moonshot-cn",
                "saving leaves the caller's fallback key usable in memory");
            var reloadedFallback = ConfigManager.Load();
            Assert(reloadedFallback.LLM.ApiKey == "sk-pi-moonshot-cn" && reloadedFallback.LLM.ApiKeyFromPiAuth,
                "a later load falls back again instead of freezing the key into the file");

            // 用户手动填写 key：清掉 Pi 标记，正常加密落盘，并压过 Pi 兜底。
            var manualConfig = ConfigManager.Load();
            manualConfig.LLM.ApiKey = "sk-manual-override";
            Assert(!manualConfig.LLM.ApiKeyFromPiAuth, "setting the key by hand clears the Pi-auth marker");
            ConfigManager.Save(manualConfig);
            var manualRaw = File.ReadAllText(configPath);
            Assert(!manualRaw.Contains("sk-manual-override", StringComparison.Ordinal),
                "a manually entered key is still encrypted at rest");
            using (var doc = JsonDocument.Parse(manualRaw))
            {
                var storedManualKey = doc.RootElement.GetProperty("LLM").GetProperty("ApiKey").GetString() ?? "";
                Assert(storedManualKey.Length > 0 && storedManualKey != "sk-manual-override",
                    "the manual key is stored as ciphertext, not plaintext");
            }
            var manualLoaded = ConfigManager.Load();
            Assert(manualLoaded.LLM.ApiKey == "sk-manual-override" && !manualLoaded.LLM.ApiKeyFromPiAuth,
                "a stored manual key wins over the Pi fallback and loads back");

            // 已存 key 解密失败：即使 Pi 有匹配 key 也不能悄悄替换。
            WritePiAuth(authJson);
            if (File.Exists(lockPath)) File.Delete(lockPath);
            var wrongCipher = Convert.ToBase64String(new byte[80]);
            File.WriteAllText(configPath, JsonSerializer.Serialize(new
            {
                LLM = new
                {
                    Provider = "Kimi",
                    BaseUrl = "https://api.moonshot.cn/v1/chat/completions",
                    Model = "kimi-k2.6",
                    ApiKey = wrongCipher
                }
            }));
            var undecryptable = ConfigManager.Load();
            Assert(undecryptable.LLM.ApiKey == "" && !undecryptable.LLM.ApiKeyFromPiAuth,
                "a stored key that cannot be decrypted is not replaced by the Pi fallback");
            if (File.Exists(lockPath)) File.Delete(lockPath);

            // 凭据库锁定：不兜底，并继续报告锁定原因。
            ConfigManager.Save(new AppConfig { LLM = new LLMConfig { ApiKey = "sk-stored-key" } });
            WritePiAuth(authJson);
            if (File.Exists(lockPath)) File.Delete(lockPath);
            for (var i = 0; i < 5; i++) ApiKeyProtector.Unprotect(wrongCipher);
            Assert(ApiKeyProtector.IsLocked(), "precondition: the vault is locked");
            var lockedLoaded = ConfigManager.Load(out var lockedFailure);
            Assert(lockedLoaded.LLM.ApiKey == "" && !lockedLoaded.LLM.ApiKeyFromPiAuth,
                "a locked vault does not silently fall back to Pi and replace the stored key");
            Assert(lockedFailure is not null && lockedFailure.Contains("锁定", StringComparison.Ordinal),
                "the locked-vault explanation is still reported: " + lockedFailure);
            if (File.Exists(lockPath)) File.Delete(lockPath);

            // NeedsSetup：config 存在且兜底生效时不再弹首次向导；没有 config 仍然要向导。
            WritePiAuth(authJson);
            ConfigManager.Save(new AppConfig());
            Assert(!ConfigManager.NeedsSetup(),
                "an existing config served by the Pi fallback skips the first-run wizard");
            WritePiAuth(null);
            Assert(ConfigManager.NeedsSetup(),
                "without a fallback and without a stored key the wizard is still needed");
            WritePiAuth(authJson);
            if (File.Exists(configPath)) File.Delete(configPath);
            Assert(ConfigManager.NeedsSetup(),
                "no config.json still means first-run setup even when Pi is logged in");

            // 真正的设置存储：快照暴露来源但不暴露 key；保存其它字段不落盘兜底 key。
            WritePiAuth(authJson);
            ConfigManager.Save(new AppConfig());
            var realStore = new ConfigSettingsStore();
            var snapshot = realStore.Read();
            Assert(snapshot.Llm.HasApiKey && snapshot.Llm.KeySource == EndpointSettings.PiAuthSource,
                "the settings snapshot reports a fallback key as present and Pi-provided");
            Assert(snapshot.FallbackLlm.KeySource is null && snapshot.Asr.KeySource is null &&
                   snapshot.Tts.KeySource is null && snapshot.Vision.KeySource is null,
                "only the main model carries a Pi-auth key source");
            Assert(!JsonSerializer.Serialize(snapshot).Contains("sk-pi-", StringComparison.Ordinal),
                "the settings snapshot never carries the key itself");

            realStore.Update(new SettingsUpdate(Llm: new EndpointUpdate(Model: "kimi-k2.6")));
            using (var doc = JsonDocument.Parse(File.ReadAllText(configPath)))
            {
                Assert(doc.RootElement.GetProperty("LLM").GetProperty("ApiKey").GetString() == "",
                    "saving another setting through the dashboard leaves the Pi fallback out of config.json");
            }

            realStore.Update(new SettingsUpdate(Llm: new EndpointUpdate(ApiKey: "sk-dashboard-manual")));
            var storeManualRaw = File.ReadAllText(configPath);
            Assert(!storeManualRaw.Contains("sk-dashboard-manual", StringComparison.Ordinal),
                "a key typed in the dashboard is encrypted at rest");
            var afterManual = realStore.Read();
            Assert(afterManual.Llm.HasApiKey && afterManual.Llm.KeySource is null,
                "a key typed in the dashboard is owned by config.json, not Pi");
            Assert(ConfigManager.Load().LLM.ApiKey == "sk-dashboard-manual",
                "the dashboard-typed key loads back");
        }
        finally
        {
            WritePiAuth(null);
            if (File.Exists(lockPath)) File.Delete(lockPath);
            if (backup is null)
            {
                if (File.Exists(configPath)) File.Delete(configPath);
            }
            else File.WriteAllBytes(configPath, backup);
        }
    }

    Console.WriteLine($"All {checks} dashboard checks passed.");
}
finally
{
    try { Directory.Delete(directory, true); } catch (IOException) { }
}
sealed class FakeSettingsStore : ISettingsStore
{
    public int Updates { get; private set; }
    public SettingsUpdate? Last { get; private set; }

    public SettingsSnapshot Read() => new(
        new EndpointSettings("Kimi", "https://api.moonshot.cn/v1/chat/completions", "kimi-k2.6", null, true,
            EndpointSettings.PiAuthSource),
        new EndpointSettings("", "", "", null, false),
        new EndpointSettings("MiMo", "https://api.xiaomimimo.com/v1/audio/transcriptions", "", null, false),
        new EndpointSettings("MiMo", "https://api.xiaomimimo.com/v1/audio/speech", "mi-tts-v2.5", "茉莉", true),
        new EndpointSettings("OpenAI", "https://api.openai.com/v1/chat/completions", "gpt-4o-mini", null, false),
        "Fairy", "你是 Fairy", "Fairy");

    public void Update(SettingsUpdate update)
    {
        Updates++;
        Last = update;
    }
}

internal sealed class FakeLocalSendPeers : ILocalSendPeers
{
    public bool DiscoveryRunning => true;

    public IReadOnlyList<LocalSendPeer> Peers() =>
    [
        new("fp-1", "Pixel", "mobile", "http://192.168.1.9:53317", DateTimeOffset.UtcNow)
    ];

    public Task<LocalSendSendResult> SendAsync(
        string fingerprint, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        Task.FromResult(fingerprint == "fp-1"
            ? new LocalSendSendResult(true, $"已发送 {paths.Count} 个文件", paths.Count)
            : new LocalSendSendResult(false, "目标设备已不在线（对方停止广播）"));
}

internal sealed class FakeLocalSendSettings : ILocalSendSettings
{
    public (bool? Enabled, string? Alias, string? SaveDirectory)? Applied { get; private set; }

    public LocalSendSettings Read() =>
        new(Applied?.Enabled == true, false, 53317, "仙灵",
            Path.Combine(Path.GetTempPath(), "fairyai-received"), 2L * 1024 * 1024 * 1024, 5L * 1024 * 1024 * 1024);

    public (bool Ok, string Message) Apply(bool? enabled, string? alias, string? saveDirectory)
    {
        if (alias is { Length: > 40 }) return (false, "设备名过长（最多 40 个字符）");
        Applied = (enabled, alias, saveDirectory);
        return (true, enabled == true ? "接收已开启" : "已保存设置");
    }
}

internal sealed class StubModels : MyAiAssistant.Services.FairyCode.IFairyCodeModelSource
{
    public (EndpointSettings Endpoint, string? ApiKey)? Read() =>
        (new EndpointSettings("DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", null, true), "sk-test");
}

internal sealed class StubEngine : MyAiAssistant.Services.FairyCode.IEngineLocator
{
    public Task<MyAiAssistant.Services.FairyCode.EngineAvailability> ProbeAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(MyAiAssistant.Services.FairyCode.EngineAvailability.Unusable(
            MyAiAssistant.Services.FairyCode.EngineAvailabilityState.CliMissing,
            "未找到 Pi Agent CLI：测试环境不提供引擎"));
}


internal sealed class FakePairingControl : IPairingControl
{
    public (bool? Enabled, int? Port, string? DisplayName)? Applied { get; private set; }

    public string? CreatedGroup { get; private set; }

    public (string GroupId, string DeviceId, string Capability)? LastGrant { get; private set; }

    public (string GroupId, string DeviceId, string Capability)? LastWithdraw { get; private set; }

    public (string GroupId, string DeviceId)? LastRemoved { get; private set; }

    public PairingView Read() => new(
        Applied?.Enabled == true,
        false,
        9879,
        "测试机",
        "DEVFAKE0001",
        "DEVF-AKE0-001",
        "GRPHOME",
        null,
        null,
        [
            new DeviceGroup("GRPHOME", "家用", DateTimeOffset.UtcNow, 2, "AAAA-BBBB-CCCC",
            [
                new GroupMember("DEVPIXEL", "手机", "signing-key", "agreement-key", DateTimeOffset.UtcNow,
                    Array.Empty<PairingCapability>())
            ])
        ],
        [new PairingInviteInfo("INV1", "GRPHOME", DateTimeOffset.UtcNow.AddMinutes(9), 5)]);

    public PairingActionResult Apply(bool? enabled, int? port, string? displayName)
    {
        if (port is < 1024) return new PairingActionResult(false, "端口需在 1024 到 65535 之间");
        Applied = (enabled, port, displayName);
        return new PairingActionResult(true, enabled == true ? "配对已开启" : "配对已关闭");
    }

    public PairingActionResult CreateGroup(string name)
    {
        CreatedGroup = name;
        return new PairingActionResult(true, "已创建设备组");
    }

    public PairingActionResult SetActiveGroup(string groupId) =>
        new(groupId == "GRPHOME", groupId == "GRPHOME" ? "已切换" : "设备组不存在");

    public PairingActionResult CreateInvite(string? groupId) => groupId == "GRPHOME"
        ? new PairingActionResult(true, "已生成配对码", "123456")
        : new PairingActionResult(false, "设备组不存在");

    public PairingActionResult CancelInvite(string inviteId) => new(true, "邀请已作废");

    public PairingActionResult Grant(string groupId, string deviceId, string capability)
    {
        if (!Enum.TryParse<PairingCapability>(capability, out var parsed) || !Enum.IsDefined(parsed))
            return new PairingActionResult(false, "未知的能力");

        LastGrant = (groupId, deviceId, capability);
        return new PairingActionResult(true, "已授予");
    }

    public PairingActionResult Withdraw(string groupId, string deviceId, string capability)
    {
        if (!Enum.TryParse<PairingCapability>(capability, out var parsed) || !Enum.IsDefined(parsed))
            return new PairingActionResult(false, "未知的能力");

        LastWithdraw = (groupId, deviceId, capability);
        return new PairingActionResult(true, "已收回");
    }

    public PairingActionResult RemoveMember(string groupId, string deviceId)
    {
        LastRemoved = (groupId, deviceId);
        return new PairingActionResult(true, "已移除并更换组密钥");
    }

    public PairingActionResult RotateKey(string groupId) => new(true, "组密钥已更换");
}
internal sealed class FakeTransferControl : ITransferControl
{
    public (string DeviceId, int PathCount)? LastSend { get; private set; }

    public TransferView Read() => new(
        false,
        null,
        "DEVHOST0001",
        @"D:\received",
        [new TransferPeer("DEVPIXEL", "平板", "GRPHOME", "家用")],
        [new TransferJob("t0001", "DEVPIXEL", "接收", "已完成", 1024, null, DateTimeOffset.UtcNow)],
        [new ReceivedFileView("a.png", 1024, true, @"D:\received\a.png")]);

    public Task<TransferCommandResult> SendAsync(string deviceId, IReadOnlyList<string> paths)
    {
        if (deviceId == "GONE") return Task.FromResult(new TransferCommandResult(false, "这台设备不在任何已配对的设备组里"));

        LastSend = (deviceId, paths.Count);
        return Task.FromResult(new TransferCommandResult(true, $"已发送 {paths.Count} 个文件"));
    }
}
internal sealed class FakeNotificationSettings : MyAiAssistant.Services.Notifications.INotificationSettings
{
    public MyAiAssistant.Services.Notifications.NotificationPreferences Current { get; private set; } =
        MyAiAssistant.Services.Notifications.NotificationPreferences.Defaults;

    public MyAiAssistant.Services.Notifications.NotificationPreferences Read() => Current;

    public (bool Ok, string Message) Apply(MyAiAssistant.Services.Notifications.NotificationPreferences preferences)
    {
        Current = preferences;
        return (true, "已保存通知设置");
    }
}
internal sealed class FakeAccountControl : MyAiAssistant.Services.Dashboard.IAccountControl
{
    public (string Email, string Password)? LastSignIn { get; private set; }

    public bool LastSignOutEverywhere { get; private set; }

    public MyAiAssistant.Services.Dashboard.AccountViewState ReadAccount() => new(
        Configured: true,
        SignedIn: true,
        State: MyAiAssistant.Services.Account.AccountState.Verified,
        Email: "ada@example.com",
        StatusLine: "已登录，邮箱已验证。",
        MaySync: true,
        SyncBlockedReason: null,
        SyncStatus: "已连接，还没同步过",
        KnownItems: 2,
        Conflicts: 0,
        SyncMessage: null,
        VaultLimits: new[] { "保险库密码和恢复密钥同时丢失时，云端密文不可恢复。" });

    public Task<MyAiAssistant.Services.Dashboard.AccountActionResult> SignInAsync(string email, string password,
        CancellationToken cancellationToken = default)
    {
        LastSignIn = (email, password);
        return Task.FromResult(new MyAiAssistant.Services.Dashboard.AccountActionResult(true, "登录成功"));
    }

    public Task<MyAiAssistant.Services.Dashboard.AccountActionResult> SignUpAsync(string email, string password,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new MyAiAssistant.Services.Dashboard.AccountActionResult(true, "注册成功"));

    public Task<MyAiAssistant.Services.Dashboard.AccountActionResult> SignOutAsync(bool everywhere,
        CancellationToken cancellationToken = default)
    {
        LastSignOutEverywhere = everywhere;
        return Task.FromResult(new MyAiAssistant.Services.Dashboard.AccountActionResult(true, "已退出"));
    }

    public Task<MyAiAssistant.Services.Dashboard.AccountActionResult> RefreshAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new MyAiAssistant.Services.Dashboard.AccountActionResult(true, "登录已续期"));
}

internal sealed class FakeWallpaperControl : MyAiAssistant.Services.Dashboard.IWallpaperControlView
{
    public bool LastEnabled { get; private set; }

    public MyAiAssistant.Services.Wallpaper.WallpaperQuality LastQuality { get; private set; } =
        MyAiAssistant.Services.Wallpaper.WallpaperQuality.FullHd30;

    public bool Cleared { get; private set; }

    public MyAiAssistant.Services.Dashboard.WallpaperViewState ReadWallpaper() => new(
        Enabled: true,
        File: "wallpaper-abc.mp4",
        Quality: "2K / 60 FPS",
        EffectiveQuality: "2K / 60 FPS",
        Playing: true,
        Status: "2K / 60 FPS；正在播放",
        Notes: Array.Empty<string>(),
        Tiers: MyAiAssistant.Services.Wallpaper.WallpaperMedia.Tiers
            .Select(tier => MyAiAssistant.Services.Wallpaper.WallpaperQualityText.Describe(tier)).ToArray());

    public string SetEnabled(bool enabled)
    {
        LastEnabled = enabled;
        return enabled ? "动态壁纸：已开启" : "动态壁纸：已关闭";
    }

    public string SetQuality(MyAiAssistant.Services.Wallpaper.WallpaperQuality quality)
    {
        LastQuality = quality;
        return MyAiAssistant.Services.Wallpaper.WallpaperQualityText.Describe(quality);
    }

    public string Import(string path) => "已导入 " + path;

    public string Clear()
    {
        Cleared = true;
        return "已删除 1 个导入的视频";
    }
}