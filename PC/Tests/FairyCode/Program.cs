using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MyAiAssistant.Services.AgentControl;
using MyAiAssistant.Services.Dashboard;
using MyAiAssistant.Services.FairyCode;
using MyAiAssistant.Services.Http;
using MyAiAssistant.Services.Permissions;

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

var tempRoot = Path.Combine(Path.GetTempPath(), "fairyai-fairycode-" + Guid.NewGuid().ToString("N"));
var workspace = Path.Combine(tempRoot, "workspace");
Directory.CreateDirectory(workspace);
var existingFile = Path.Combine(workspace, "existing.txt");
File.WriteAllText(existingFile, "hello");

try
{
    // ---- 1. The classifier: what needs the user and what does not ----
    {
        var classifier = new FairyToolClassifier(workspace);

        var readExisting = classifier.Classify(new EngineToolCall("read", new Dictionary<string, string>
        {
            ["path"] = existingFile
        }));
        Assert(readExisting.IsReadOnly && readExisting.Request.Category == RiskCategory.None,
            "reading a normal file is not a risk category");

        var readSecret = classifier.Classify(new EngineToolCall("read", new Dictionary<string, string>
        {
            ["path"] = Path.Combine(workspace, ".env")
        }));
        Assert(readSecret.Request.Category == RiskCategory.ReadWriteCredentials,
            "reading a credential-shaped path needs approval");

        var newFile = classifier.Classify(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = Path.Combine(workspace, "brand-new.txt")
        }));
        Assert(newFile.Request.Category == RiskCategory.None, "creating a new file inside the workspace is additive");

        var overwrite = classifier.Classify(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = existingFile
        }));
        // Q21：工作区内的写入自动放行，覆盖既有文件也算——打开一个项目就是「可以改它」的意思。
        // 代价是提示注入也能在工作区内任意改文件；边界之外的写入仍然逐次确认，见下面几条。
        Assert(overwrite.Request.Category == RiskCategory.None,
            "overwriting a file inside the workspace is the requested work, not a separate consent");

        // 覆盖工作区外的既有文件仍然要审批：那才是真正的「丢数据」风险。
        var outsideExisting = Path.Combine(tempRoot, "outside-existing.txt");
        File.WriteAllText(outsideExisting, "keep me");
        var overwriteOutside = classifier.Classify(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = outsideExisting
        }));
        Assert(overwriteOutside.Request.Category == RiskCategory.DeleteOrOverwriteData,
            "overwriting an existing file outside the workspace still needs approval");

        // 工作区内的凭据文件仍要审批：项目里合法的 .env 正是注入最想改的目标。
        var envInside = classifier.Classify(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = Path.Combine(workspace, ".env")
        }));
        Assert(envInside.Request.Category == RiskCategory.ReadWriteCredentials,
            "a credential file inside the workspace is never auto-allowed");

        // 用 .. 逃出工作区必须被拦住，而不是被当成工作区内路径。
        var escape = classifier.Classify(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = Path.Combine("..", "..", "escaped.txt")
        }));
        Assert(escape.Request.Category == RiskCategory.DeleteOrOverwriteData,
            "a relative path that climbs out of the workspace needs approval");

        var outside = classifier.Classify(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = Path.Combine(tempRoot, "outside.txt")
        }));
        Assert(outside.Request.Category == RiskCategory.DeleteOrOverwriteData,
            "writing outside the workspace needs approval");

        var unknownTool = classifier.Classify(new EngineToolCall("shell_exec_whatever", new Dictionary<string, string>()));
        Assert(unknownTool.Request.Category == RiskCategory.InstallOrRunUnverifiedCode,
            "an unregistered tool fails closed as unverified code");

        // Read-only commands stay usable; anything that can chain or write does not.
        Assert(classifier.Classify(Command("ls -la")).Request.Category == RiskCategory.None, "listing is read-only");
        Assert(classifier.Classify(Command("git status")).Request.Category == RiskCategory.None, "git status is read-only");
        Assert(classifier.Classify(Command("git log --oneline -5")).Request.Category == RiskCategory.None, "git log is read-only");
        Assert(classifier.Classify(Command("rm -rf build")).Request.Category == RiskCategory.InstallOrRunUnverifiedCode,
            "removal needs approval");
        Assert(classifier.Classify(Command("ls && rm -rf build")).Request.Category == RiskCategory.InstallOrRunUnverifiedCode,
            "command chaining is never read-only");
        Assert(classifier.Classify(Command("git push origin main")).Request.Category == RiskCategory.InstallOrRunUnverifiedCode,
            "publishing needs approval");
        Assert(classifier.Classify(Command("find . -exec rm {} ;")).Request.Category == RiskCategory.InstallOrRunUnverifiedCode,
            "find -exec is execution, not search");
        Assert(classifier.Classify(Command("cat ~/.ssh/id_rsa")).Request.Category == RiskCategory.ReadWriteCredentials,
            "reading a key through the shell needs approval");
        Assert(classifier.Classify(Command("echo hi > out.txt")).Request.Category == RiskCategory.InstallOrRunUnverifiedCode,
            "redirection is a write");
        Assert(classifier.Classify(Command("node --version")).Request.Category == RiskCategory.None, "a version probe is read-only");
        Assert(!FairyToolClassifier.IsReadOnlyCommand(""), "empty command is not read-only");
    }

    // ---- 2. The gate honours a task-scoped approver, and still fails closed ----
    {
        var auditDir = Path.Combine(tempRoot, "audit1");
        var audit = new OperationAudit(auditDir);
        var gate = new ApprovalGate(new PermissionPolicy(), audit);
        var center = new AgentControlCenter();
        var task = center.Enqueue("approval test");
        task.Start();

        var request = new ActionRequest("test.delete", RiskCategory.DeleteOrOverwriteData, "删除文件", existingFile);

        // No approver supplied and none registered => denied, not allowed.
        var noApprover = await gate.AuthorizeAsync(request);
        Assert(!noApprover.IsAllowed && noApprover.Decision == "no-approver", "no approver is a denial");

        var approveTask = gate.AuthorizeAsync(request, CancellationToken.None, TaskApproval.For(task));
        await Task.Delay(200);
        Assert(center.Pending().Count == 1, "the gate surfaced a pending approval for the task");
        var interaction = center.Pending()[0];
        Assert(center.Answer(interaction.Id, approved: true), "the pending approval can be answered");
        var approved = await approveTask;
        Assert(approved.IsAllowed, "answering yes lets the action through");

        // Stopping the task while it waits must deny, not leave a zombie approval.
        var stopTask = gate.AuthorizeAsync(request, CancellationToken.None, TaskApproval.For(task));
        await Task.Delay(200);
        center.RequestStop(task.Id);
        var stopped = await stopTask;
        Assert(!stopped.IsAllowed, "stopping the task denies the waiting action");
        Assert(center.Pending().Count == 0, "the withdrawn approval leaves no orphan");
    }

    // ---- 3. Session: pause is enforced at the tool-call boundary ----
    {
        var audit = new OperationAudit(Path.Combine(tempRoot, "audit2"));
        var gate = new ApprovalGate(new PermissionPolicy(), audit);
        var center = new AgentControlCenter();
        var entity = center.Enqueue("paused session", "Pi Agent", "test/model");
        entity.Start();
        var session = new FairyCodeSession(
            entity.Id, entity.Title, workspace, "Pi Agent", "test/model", entity, gate, audit, _ => { });

        var classify = new EngineToolCall("bash", new Dictionary<string, string> { ["command"] = "rm -rf build" });

        center.RequestPause(entity.Id);
        var pendingDecision = session.DecideAsync(classify);
        await Task.Delay(300);
        Assert(!pendingDecision.IsCompleted, "a paused task does not start the next tool call");
        Assert(center.Pending().Count == 0, "a paused task has not asked for approval yet");

        center.RequestResume(entity.Id);
        await Task.Delay(200);
        Assert(center.Pending().Count == 1, "resuming lets the tool call reach the approval gate");
        center.Answer(center.Pending()[0].Id, approved: false);
        var denied = await pendingDecision;
        Assert(!denied.Allowed, "a denied approval blocks the tool call");

        // A stopped task refuses every further tool call outright.
        center.RequestStop(entity.Id);
        var afterStop = await session.DecideAsync(classify);
        Assert(!afterStop.Allowed, "a stopped task cannot run tool calls");
        session.Dispose();
    }

    // ---- 4. The bridge: token, loopback discipline, and fail-closed behaviour ----
    {
        var oracle = new FakeOracle((taskId, call, _) =>
            Task.FromResult(call.ToolName == "bash"
                ? (false, "需要用户确认")
                : (true, "只读操作")));
        var bridge = new FairyCodeBridgeServer(oracle);
        Assert(bridge.Start(), "the loopback bridge binds: " + bridge.LastError);
        try
        {
            using var http = new HttpClient();
            var url = bridge.Url! + "decide";

            var noToken = await http.SendAsync(JsonPost(url, new { taskId = "t1", toolName = "read", input = new { } }));
            Assert((int)noToken.StatusCode == 401, "a request without the token is rejected");

            var wrong = await http.SendAsync(JsonPost(url, new { taskId = "t1", toolName = "read", input = new { } }, "not-the-token"));
            Assert((int)wrong.StatusCode == 401, "a wrong token is rejected");

            var allowResponse = await http.SendAsync(
                JsonPost(url, new { taskId = "t1", toolName = "read", input = new { path = existingFile } }, bridge.Token));
            using var allowJson = JsonDocument.Parse(await allowResponse.Content.ReadAsStringAsync());
            Assert(allowJson.RootElement.GetProperty("allow").GetBoolean(), "an allowed call answers allow=true");

            var denyResponse = await http.SendAsync(
                JsonPost(url, new { taskId = "t1", toolName = "bash", input = new { command = "rm -rf build" } }, bridge.Token));
            using var denyJson = JsonDocument.Parse(await denyResponse.Content.ReadAsStringAsync());
            Assert(!denyJson.RootElement.GetProperty("allow").GetBoolean(), "a denied call answers allow=false");
            Assert(denyJson.RootElement.GetProperty("reason").GetString()!.Length > 0, "a denial carries a reason");

            var badBody = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/json")
            };
            badBody.Headers.Add("X-Fairy-Bridge", bridge.Token);
            Assert((int)(await http.SendAsync(badBody)).StatusCode == 400, "a malformed body is a 400");

            var missingFields = await http.SendAsync(JsonPost(url, new { toolName = "read" }, bridge.Token));
            Assert((int)missingFields.StatusCode == 400, "a request without a task id is a 400");

            var wrongMethod = new HttpRequestMessage(HttpMethod.Get, bridge.Url! + "decide");
            wrongMethod.Headers.Add("X-Fairy-Bridge", bridge.Token);
            Assert((int)(await http.SendAsync(wrongMethod)).StatusCode == 405, "only POST is accepted");
        }
        finally
        {
            bridge.Stop();
        }

        // An oracle that throws must never turn into an approval.
        var throwing = new FairyCodeBridgeServer(new FakeOracle((_, _, _) => throw new InvalidOperationException("boom")));
        Assert(throwing.Start(), "second bridge binds");
        try
        {
            using var http = new HttpClient();
            var response = await http.SendAsync(
                JsonPost(throwing.Url! + "decide", new { taskId = "t1", toolName = "read", input = new { } }, throwing.Token));
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert(!json.RootElement.GetProperty("allow").GetBoolean(), "an oracle failure fails closed");
        }
        finally
        {
            throwing.Stop();
        }
    }

    // ---- 5. Session manager: unknown workspace and missing engine are reported, not faked ----
    {
        var audit = new OperationAudit(Path.Combine(tempRoot, "audit3"));
        var gate = new ApprovalGate(new PermissionPolicy(), audit);
        var center = new AgentControlCenter();
        var extension = FindAsset("Assets", "Pi", "fairy-approval.ts");
        Assert(extension is not null, "the approval extension is present for the manager tests");
        var manager = new FairyCodeSessionManager(
            center, gate, audit, new FakeModels(), new UnavailableEngine(), extension);
        try
        {
            var missingWorkspace = await manager.StartAsync("do something", Path.Combine(tempRoot, "missing"));
            Assert(!missingWorkspace.Ok && missingWorkspace.Message.Contains("工作区"), "a missing workspace is refused");

            var rootRefusal = await manager.StartAsync("do something", Path.GetPathRoot(tempRoot));
            Assert(!rootRefusal.Ok && rootRefusal.Message.Contains("根目录"), "a drive root is refused as a workspace");

            var noEngine = await manager.StartAsync("do something", workspace);
            Assert(!noEngine.Ok, "a missing engine refuses the start");
            Assert(noEngine.Message.Contains("Node", StringComparison.Ordinal)
                   || noEngine.Message.Contains("Pi Agent CLI", StringComparison.Ordinal),
                "the refusal names what is missing");

            var unknown = await manager.DecideAsync("no-such-task",
                new EngineToolCall("bash", new Dictionary<string, string>()), CancellationToken.None);
            Assert(!unknown.Allowed, "the manager denies tool calls for unknown tasks");
        }
        finally
        {
            manager.Dispose();
        }
    }

    // ---- 6. Event parsing ----
    {
        Assert(PiRpcParser.Parse("{\"type\":\"message_update\",\"assistantMessageEvent\":{\"type\":\"text_delta\",\"delta\":\"hi\"}}").Kind
               == PiEventKind.Text, "text deltas are recognised");
        Assert(PiRpcParser.Parse("{\"type\":\"tool_execution_start\",\"toolName\":\"bash\"}").ToolName == "bash",
            "tool starts carry the tool name");
        Assert(PiRpcParser.Parse("{\"type\":\"agent_settled\"}").Kind == PiEventKind.Settled, "settling is recognised");
        Assert(PiRpcParser.Parse("{\"type\":\"extension_error\",\"error\":\"boom\"}").Kind == PiEventKind.Error,
            "extension errors are surfaced");
        var failedMessage = PiRpcParser.Parse(
            "{\"type\":\"message_end\",\"message\":{\"role\":\"assistant\",\"stopReason\":\"error\",\"errorMessage\":\"invalid api key\"}}");
        Assert(failedMessage.Kind == PiEventKind.Error && failedMessage.Detail == "invalid api key",
            "a failed model call is reported with its error instead of settling as an empty answer");
        Assert(PiRpcParser.Parse(
                   "{\"type\":\"message_end\",\"message\":{\"role\":\"assistant\",\"stopReason\":\"stop\",\"content\":[]}}").Kind
               == PiEventKind.Other, "a normal assistant message end is not an error");
        Assert(PiRpcParser.Parse("not json").Kind == PiEventKind.Other, "a malformed line is ignored, not fatal");
        Assert(PiRpcParser.Parse("").Kind == PiEventKind.Other, "an empty line is ignored");
    }

    // ---- 7. Model binding ----
    {
        var canonical = PiModelBindingFactory.Create(
            new EndpointSettings("DeepSeek", "https://api.deepseek.com/v1/chat/completions", "deepseek-chat", null, true),
            "sk-test");
        Assert(canonical is not null, "a canonical provider produces a binding");
        Assert(canonical!.ProviderArgument == "deepseek", "the canonical provider id is used");
        Assert(canonical.Environment["DEEPSEEK_API_KEY"] == "sk-test", "the key travels in the environment");
        Assert(canonical.Environment.Values.Contains("sk-test"), "the key really reaches the child environment");

        var proxied = PiModelBindingFactory.Create(
            new EndpointSettings("DeepSeek", "https://proxy.example.com/v1", "deepseek-chat", null, true),
            "sk-test");
        Assert(proxied is not null && proxied.ProviderArgument == "fairy-endpoint",
            "a provider behind a different host becomes an explicit custom endpoint");
        Assert(proxied!.Environment["FAIRY_CUSTOM_BASE_URL"] == "https://proxy.example.com/v1", "custom base url is passed");

        var trimmed = PiModelBindingFactory.Create(
            new EndpointSettings("Kimi", "https://api.moonshot.cn/v1/chat/completions", "kimi-k2", null, true), "k");
        Assert(trimmed!.Environment["FAIRY_CUSTOM_BASE_URL"] == "https://api.moonshot.cn/v1",
            "a full completions URL is trimmed to the API root");

        Assert(PiModelBindingFactory.Create(
            new EndpointSettings("Whatever", "", "some-model", null, true), "k") is null,
            "an unknown provider without a base url is refused instead of guessing");
        Assert(PiModelBindingFactory.Create(
            new EndpointSettings("DeepSeek", "https://api.deepseek.com", "", null, true), "k") is null,
            "a missing model name is refused");
    }

    // ---- 7b. Engine argv: approval extension + the catalog's global extension allow-list ----
    {
        var launch = new PiLaunchOptions(
            "node", "cli.js", "fairy-approval.ts", "ws", "task", "http://127.0.0.1:1/", "token",
            new PiModelBinding("deepseek", "deepseek-flash", new Dictionary<string, string>(),
                "deepseek/deepseek-flash"));
        var engineArgs = PiAgentProcess.BuildArguments(launch).ToList();
        Assert(engineArgs[0] == "cli.js" && engineArgs.Contains("--mode") && engineArgs.Contains("rpc"),
            "the engine starts in rpc mode");
        Assert(engineArgs.Contains("--no-extensions"),
            "Pi's own discovery is off: only the explicit allow-list is loaded");
        var extensionFlag = engineArgs.IndexOf("-e");
        Assert(extensionFlag >= 0 && engineArgs[extensionFlag + 1] == "fairy-approval.ts",
            "the approval extension is loaded explicitly with -e");
        Assert(engineArgs.Contains("--provider") && engineArgs.Contains("deepseek"), "the provider reaches the engine");
        Assert(engineArgs.Contains("--model") && engineArgs.Contains("deepseek-flash"), "the model reaches the engine");

        var withExtensions = PiAgentProcess.BuildArguments(launch with
        {
            UserExtensions = ["ext-a.ts", "ext-b.js"]
        }).ToList();
        var extensionArguments = Enumerable.Range(0, withExtensions.Count - 1)
            .Where(index => withExtensions[index] == "-e")
            .Select(index => withExtensions[index + 1])
            .ToList();
        Assert(extensionArguments.SequenceEqual(["fairy-approval.ts", "ext-a.ts", "ext-b.js"]),
            "the approval extension and every catalog entry are passed explicitly, in order");

        var unboundArgs = PiAgentProcess.BuildArguments(launch with
        {
            Model = new PiModelBinding(null, null, new Dictionary<string, string>(), "x")
        }).ToList();
        Assert(!unboundArgs.Contains("--provider") && !unboundArgs.Contains("--model"),
            "an unbound engine gets no provider/model flags");
    }

    // ---- 7c. The global extension catalog: packages, settings paths, auto dir, filters ----
    {
        var catalogRoot = Path.Combine(tempRoot, "pi-catalog");
        var alpha = Path.Combine(catalogRoot, "npm", "node_modules", "alpha");
        var beta = Path.Combine(catalogRoot, "npm", "node_modules", "beta");
        var localPkg = Path.Combine(catalogRoot, "pkg");
        var autoDir = Path.Combine(catalogRoot, "extensions");
        foreach (var dir in new[] { alpha, beta, localPkg, autoDir }) Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(beta, "dist"));

        File.WriteAllText(Path.Combine(alpha, "package.json"),
            """{ "name": "alpha", "pi": { "extensions": ["./alpha-ext.ts"] } }""");
        File.WriteAllText(Path.Combine(alpha, "alpha-ext.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(beta, "package.json"),
            """{ "name": "beta", "pi": { "extensions": ["./dist"] } }""");
        File.WriteAllText(Path.Combine(beta, "dist", "index.js"), "export default function () {}");
        File.WriteAllText(Path.Combine(localPkg, "package.json"),
            """{ "name": "pkg", "pi": { "extensions": ["./entry.ts"] } }""");
        File.WriteAllText(Path.Combine(localPkg, "entry.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(autoDir, "auto.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(autoDir, "disabled.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(catalogRoot, "top.ts"), "export default function () {}");
        File.WriteAllText(Path.Combine(catalogRoot, "settings.json"), """
            {
              "packages": ["npm:alpha", { "source": "npm:beta", "extensions": ["-dist/index.js"] }, "pkg", "npm:missing"],
              "extensions": ["top.ts", "-extensions/disabled.ts"]
            }
            """);

        var catalog = PiExtensionCatalog.Discover(catalogRoot);
        var files = catalog.Entries.Select(entry => Path.GetFileName(entry.Path)).ToList();
        Assert(files.SequenceEqual(["auto.ts", "top.ts", "alpha-ext.ts", "entry.ts"]),
            "auto dir, top-level path and packages are all discovered, in conflict-priority order: " + string.Join(", ", files));
        Assert(catalog.Entries.All(entry => entry.Path.Length > 0),
            "every catalog entry is an absolute, existing path");
        Assert(catalog.Entries.Single(entry => entry.Path.EndsWith("alpha-ext.ts", StringComparison.Ordinal)).Group == "package:npm:alpha",
            "entries from one package share a drop group");
        Assert(catalog.Warnings.Any(warning => warning.Contains("npm:missing", StringComparison.Ordinal)),
            "a missing package is reported as a warning instead of silently vanishing");
        Assert(!files.Contains("disabled.ts") && !files.Contains("index.js"),
            "settings and package filters disable an auto entry and a package entry");

        // The auto directory really is auto-discovered: an entry not in settings.json still loads.
        Assert(catalog.Entries.Any(entry => entry.Label == "extensions/auto.ts"),
            "a file in extensions/ is loaded even without a settings entry");
        // A manifest entry that points at a directory resolves to that directory's index file.
        File.WriteAllText(Path.Combine(catalogRoot, "settings.json"),
            """{ "packages": ["npm:beta"], "extensions": ["-extensions/auto.ts", "-extensions/disabled.ts"] }""");
        var betaOnly = PiExtensionCatalog.Discover(catalogRoot);
        Assert(betaOnly.Entries.Count == 1 && betaOnly.Entries[0].Path.EndsWith(Path.Combine("dist", "index.js"), StringComparison.OrdinalIgnoreCase),
            "a package manifest entry that is a directory resolves to its extension entry file");
    }

    // ---- 7d. Conflict parsing and resolution: the earlier owner is dropped ----
    {
        var parsed = PiExtensionFailureParser.TryParse(
            "Error: Failed to load extension \"C:\\x\\pi-web-access\\dist\\index.js\": Tool \"web_search\" conflicts with C:\\x\\@ollama\\pi-web-search\\index.ts\r\nHint: Start without extensions using \"pi -ne\".",
            out var conflict);
        Assert(parsed && conflict is not null, "a conflict line from Pi is parsed");
        Assert(conflict!.Kind == PiExtensionFailureKind.Conflict && conflict.ToolName == "web_search",
            "the conflicting tool name is extracted");
        Assert(conflict.OwnerPath!.EndsWith("pi-web-search\\index.ts", StringComparison.OrdinalIgnoreCase),
            "the existing owner path is extracted");
        Assert(PiExtensionFailureParser.TryParse(
                "Error: Failed to load extension \"C:\\x\\broken.ts\": Error: boom", out var loadFailure) &&
            loadFailure!.Kind == PiExtensionFailureKind.Load && loadFailure.Path.EndsWith("broken.ts", StringComparison.Ordinal),
            "a non-conflict extension load failure is recognised too");

        var owner = new PiExtensionEntry(@"C:\x\@ollama\pi-web-search\index.ts", "package:npm:@ollama/pi-web-search", "@ollama/pi-web-search");
        var later = new PiExtensionEntry(@"C:\x\pi-web-access\dist\index.js", "package:npm:pi-web-access", "pi-web-access");
        var entries = new List<PiExtensionEntry> { owner, later };
        Assert(PiExtensionConflictResolver.TryResolveDrop(entries, conflict!, @"C:\x\fairy-approval.ts", out var dropped, out var kept),
            "the resolver chooses a group to drop");
        Assert(dropped!.Group == owner.Group, "the earlier owner is the one dropped");
        Assert(kept!.Group == later.Group, "the later conflicting extension is kept");
        Assert(PiExtensionConflictResolver.TryResolveDrop(entries,
                conflict with { OwnerPath = @"C:\x\fairy-approval.ts" },
                @"C:\x\fairy-approval.ts", out var approvalDropped, out var keptOverApproval) &&
            approvalDropped!.Group == later.Group && keptOverApproval is null,
            "the approval extension is never dropped: the conflicting user extension is skipped instead");
    }

    // ---- 8. Locator honesty ----
    {
        // Whatever it finds, a "ready" answer must point at files that really exist, and a
        // "not ready" answer must say which piece is missing.
        foreach (var locator in new[] { new PiAgentLocator(), new PiAgentLocator("Z:\\nope\\node.exe", "Z:\\nope\\cli.js") })
        {
            var located = locator.Locate();
            if (located.IsReady)
            {
                Assert(File.Exists(located.NodePath!), "a ready node path points at a real file");
                Assert(File.Exists(located.CliPath!), "a ready cli path points at a real file");
            }
            else
            {
                Assert(located.State != EngineAvailabilityState.Ready, "an unusable engine is not reported as ready");
                Assert(located.Detail.Length > 0, "the failure carries a human-readable reason");
            }
        }

        // Probe the real install when it is actually there; skip honestly when it is not.
        var real = await new PiAgentLocator().ProbeAsync();
        if (real.IsReady)
        {
            Assert(!string.IsNullOrWhiteSpace(real.Version), "the real Pi CLI reports a version");
        }
        else
        {
            Console.WriteLine($"  note: Pi CLI unavailable here ({real.State}: {real.Detail})");
        }
    }

    // ---- 9. The approval extension shipped with the app ----
    {
        var extension = FindAsset("Assets", "Pi", "fairy-approval.ts");
        Assert(extension is not null, "the pi approval extension ships with the app");
        var text = File.ReadAllText(extension!);
        Assert(text.Contains("tool_call", StringComparison.Ordinal), "the extension hooks tool_call");
        Assert(text.Contains("payload.allow === true", StringComparison.Ordinal), "it only allows an explicit true");
        Assert(text.Contains("return block(", StringComparison.Ordinal), "every other path blocks");
        Assert(text.Contains("FAIRY_BRIDGE_TOKEN", StringComparison.Ordinal), "it authenticates to the bridge");
        Assert(!text.Contains("process.exit", StringComparison.Ordinal), "it never exits the engine to dodge a block");
    }

    // ---- 10. Real engine launch: the extension loads and the RPC channel answers ----
    {        var locator = new PiAgentLocator();
        var availability = await locator.ProbeAsync();
        var extension = FindAsset("Assets", "Pi", "fairy-approval.ts");
        if (!availability.IsReady || extension is null)
        {
            Console.WriteLine($"  note: engine launch not exercised ({availability.State}: {availability.Detail})");
        }
        else
        {
            var oracle = new FakeOracle((_, _, _) => Task.FromResult((false, "测试环境一律拦截")));
            var bridge = new FairyCodeBridgeServer(oracle);
            Assert(bridge.Start(), "bridge for the launch test binds");
            var events = new List<PiEvent>();
            var binding = new PiModelBinding(null, null, new Dictionary<string, string>
            {
                // Exercises the custom-provider registration path in the extension.
                ["FAIRY_CUSTOM_BASE_URL"] = "https://example.invalid/v1",
                ["FAIRY_CUSTOM_MODEL"] = "demo-model",
                ["FAIRY_CUSTOM_KEY"] = "sk-not-a-real-key",
                // Keep the test's engine off the user's real ~/.pi/agent: the sandbox cannot
                // create lock files there, and the user's global extensions are not part of the
                // system under test.
                ["PI_CODING_AGENT_DIR"] = Path.Combine(tempRoot, "pi-agent-launch")
            }, "custom");
            var process = PiAgentProcess.Start(
                new PiLaunchOptions(availability.NodePath!, availability.CliPath!, extension, workspace,
                    "launch-test", bridge.Url!, bridge.Token, binding),
                piEvent => { lock (events) events.Add(piEvent); },
                line => { lock (events) events.Add(new PiEvent(PiEventKind.Other, Detail: "stderr: " + line)); });
            try
            {
                await process.SendCommandAsync("""{"type":"get_state"}""");
                var deadline = Environment.TickCount64 + 40_000;
                while (Environment.TickCount64 < deadline)
                {
                    lock (events)
                    {
                        if (events.Any(e => e.Kind == PiEventKind.Response)) break;
                    }
                    await Task.Delay(100);
                }

                lock (events)
                {
                    var errors = events.Where(e => e.Kind == PiEventKind.Error).Select(e => e.Detail).ToArray();
                    var diagnostics = string.Join(" | ", events
                        .Where(e => e.Kind == PiEventKind.Other && e.Detail is not null)
                        .Select(e => e.Detail).Take(6));
                    Assert(errors.Length == 0, "the extension loads without an error event: " + string.Join(" / ", errors));
                    Assert(events.Any(e => e.Kind == PiEventKind.Response),
                        "the engine answers an RPC command (no response seen in 40s). " + diagnostics);
                }
            }
            finally
            {
                process.Dispose();
                bridge.Stop();
            }
        }
    }

    // ---- 10b. Real engine with global extensions: conflicts and broken extensions are skipped ----
    {
        var locator = new PiAgentLocator();
        var availability = await locator.ProbeAsync();
        var extension = FindAsset("Assets", "Pi", "fairy-approval.ts");
        if (!availability.IsReady || extension is null)
        {
            Console.WriteLine($"  note: global-extension launch not exercised ({availability.State}: {availability.Detail})");
        }
        else
        {
            var previousAgentDir = Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");
            try
            {
                // 1) Two global extensions register the same tool. Pi exits before RPC; the manager
                //    must drop the earlier owner, retry, and report the skip in the start result.
                var conflictAgent = Path.Combine(tempRoot, "pi-agent-conflict");
                var conflictExtensions = Path.Combine(conflictAgent, "extensions");
                Directory.CreateDirectory(conflictExtensions);
                const string duplicateTool = """
                    export default function (pi) {
                      pi.registerTool({
                        name: "dup_tool", label: "Dup", description: "duplicate tool",
                        parameters: { type: "object", properties: {} },
                        async execute() { return { content: [{ type: "text", text: "ok" }] }; }
                      });
                    }
                    """;
                File.WriteAllText(Path.Combine(conflictExtensions, "one.ts"), duplicateTool);
                File.WriteAllText(Path.Combine(conflictExtensions, "two.ts"), duplicateTool);

                Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", conflictAgent);
                var audit = new OperationAudit(Path.Combine(tempRoot, "audit-conflict"));
                var gate = new ApprovalGate(new PermissionPolicy(), audit);
                var center = new AgentControlCenter();
                var manager = new FairyCodeSessionManager(center, gate, audit, new FakeModels(), locator, extension);
                try
                {
                    var (result, session) = await manager.OpenAsync(workspace, null, "conflict test", interactive: false);
                    Assert(result.Ok && session is not null,
                        "the engine starts after skipping a conflicting global extension: " + result.Message);
                    Assert(result.Note is not null &&
                           result.Note.Contains("extensions/one.ts", StringComparison.Ordinal) &&
                           result.Note.Contains("extensions/two.ts", StringComparison.Ordinal),
                        "the skip names both the skipped and the kept extension: " + result.Note);
                    Assert(session!.IsRunning, "the session is live after the conflict retry");
                }
                finally
                {
                    manager.Dispose();
                }

                // 2) A broken global extension must not take the coding task down either.
                var brokenAgent = Path.Combine(tempRoot, "pi-agent-broken");
                var brokenExtensions = Path.Combine(brokenAgent, "extensions");
                Directory.CreateDirectory(brokenExtensions);
                File.WriteAllText(Path.Combine(brokenExtensions, "broken.ts"),
                    """export default function () { throw new Error("boom from broken extension"); }""");
                File.WriteAllText(Path.Combine(brokenExtensions, "good.ts"),
                    """export default function (pi) { pi.registerTool({ name: "good_tool", label: "Good", description: "good", parameters: { type: "object", properties: {} }, async execute() { return { content: [{ type: "text", text: "ok" }] }; } }); }""");

                Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", brokenAgent);
                var brokenAudit = new OperationAudit(Path.Combine(tempRoot, "audit-broken"));
                var brokenGate = new ApprovalGate(new PermissionPolicy(), brokenAudit);
                var brokenCenter = new AgentControlCenter();
                var brokenManager = new FairyCodeSessionManager(
                    brokenCenter, brokenGate, brokenAudit, new FakeModels(), locator, extension);
                try
                {
                    var (result, _) = await brokenManager.OpenAsync(workspace, null, "broken extension test", interactive: false);
                    Assert(result.Ok, "a broken global extension does not stop the engine: " + result.Message);
                    Assert(result.Note is not null && result.Note.Contains("extensions/broken.ts", StringComparison.Ordinal),
                        "the broken extension is reported as skipped: " + result.Note);
                }
                finally
                {
                    brokenManager.Dispose();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", previousAgentDir);
            }
        }
    }

    // ---- 11. The vendored runtime: it ships with the app and it is verifiable ----
    {
        var vendored = new PiAgentLocator().FindCliWithSource();
        Assert(vendored.Path is not null, "a Pi Agent runtime is found on this machine");
        Assert(vendored.Source == EngineSource.Vendored,
            $"the runtime comes from the bundled copy, not a global install (got {vendored.Source})");
        Assert(vendored.Path!.EndsWith(Path.Combine("ThirdParty", "PiAgent", "dist", "bundle", "cli.js"), StringComparison.OrdinalIgnoreCase),
            "the bundled copy is the one under ThirdParty/PiAgent");

        var problems = PiAgentVendored.Verify(vendored.Path);
        Assert(problems.Count == 0, "the vendored copy matches its manifest: " + string.Join(" / ", problems));

        // A tampered copy must be caught, otherwise "verified runtime" is just a claim.
        var fakeRoot = Path.Combine(tempRoot, "fake-vendor");
        Directory.CreateDirectory(fakeRoot);
        Directory.CreateDirectory(Path.Combine(fakeRoot, "dist", "bundle"));
        File.WriteAllText(Path.Combine(fakeRoot, "dist", "bundle", "cli.js"), "console.log('tampered')");
        File.WriteAllText(Path.Combine(fakeRoot, PiAgentVendored.ManifestFile), """
            {
              "package": "@earendil-works/pi-coding-agent",
              "version": "0.84.3",
              "files": [ { "path": "dist/bundle/cli.js", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "bytes": 1 } ]
            }
            """);
        var tampered = PiAgentVendored.Verify(Path.Combine(fakeRoot, "dist", "bundle", "cli.js"));
        Assert(tampered.Any(problem => problem.Contains("校验失败", StringComparison.Ordinal)),
            "a hash mismatch is reported instead of accepted");

        // A version drift is a failure too: the RPC contract is pinned to a version.
        var hashed = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            File.ReadAllBytes(Path.Combine(fakeRoot, "dist", "bundle", "cli.js")))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(fakeRoot, PiAgentVendored.ManifestFile), $$"""
            {
              "package": "@earendil-works/pi-coding-agent",
              "version": "9.9.9",
              "files": [ { "path": "dist/bundle/cli.js", "sha256": "{{hashed}}", "bytes": 1 } ]
            }
            """);
        var drifted = PiAgentVendored.Verify(Path.Combine(fakeRoot, "dist", "bundle", "cli.js"));
        Assert(drifted.Any(problem => problem.Contains("版本", StringComparison.Ordinal)),
            "a vendored version that differs from the expected one is reported");

        File.Delete(Path.Combine(fakeRoot, PiAgentVendored.ManifestFile));
        Assert(PiAgentVendored.Verify(Path.Combine(fakeRoot, "dist", "bundle", "cli.js")).Count > 0,
            "a copy without a manifest cannot be verified");
    }

    // ---- 12. Change previews: the approval prompt has to show what will change ----
    {
        var target = Path.Combine(workspace, "preview.txt");
        File.WriteAllText(target, "one\ntwo\nthree\n");

        var modify = FairyDiffPreview.Build(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = target,
            ["content"] = "one\nTWO\nthree\n"
        }), workspace);
        Assert(modify is not null, "a write call gets a preview");
        Assert(modify!.Text.Contains("修改文件", StringComparison.Ordinal), "an existing file is previewed as a modification");
        Assert(modify.Text.Contains("-two", StringComparison.Ordinal) &&
               modify.Text.Contains("+TWO", StringComparison.Ordinal),
            "the preview shows both sides of the change");

        var created = FairyDiffPreview.Build(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = Path.Combine(workspace, "brand-new-preview.txt"),
            ["content"] = "alpha\nbeta\n"
        }), workspace);
        Assert(created is not null && created.Text.Contains("新建文件", StringComparison.Ordinal),
            "a new file is previewed as a new file");
        Assert(created!.Text.Contains("+alpha", StringComparison.Ordinal), "new content is shown as additions");

        var edits = FairyDiffPreview.Build(new EngineToolCall("edit", new Dictionary<string, string>
        {
            ["path"] = target,
            ["edits"] = """[{"oldText":"two","newText":"deux"}]"""
        }), workspace);
        Assert(edits is not null && edits.Text.Contains("+deux", StringComparison.Ordinal),
            "an edit call is applied before diffing");

        var mismatched = FairyDiffPreview.Build(new EngineToolCall("edit", new Dictionary<string, string>
        {
            ["path"] = target,
            ["edits"] = """[{"oldText":"not in the file","newText":"x"}]"""
        }), workspace);
        Assert(mismatched is not null && mismatched.Text.Contains("无法解析", StringComparison.Ordinal),
            "an edit that does not match the file produces no fake diff");

        Assert(FairyDiffPreview.Build(Command("ls"), workspace) is null,
            "a read-only call has no change preview");

        var big = string.Join('\n', Enumerable.Range(0, 4500).Select(i => i.ToString()));
        File.WriteAllText(Path.Combine(workspace, "big.txt"), big);
        var oversized = FairyDiffPreview.Build(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = Path.Combine(workspace, "big.txt"),
            ["content"] = big + "\nextra"
        }), workspace);
        Assert(oversized is not null && oversized.Text.Contains("文件过大", StringComparison.Ordinal),
            "an oversized file is summarised instead of diffed line by line");

        // The prompt the user answers really contains the preview, through the same gate.
        // This has to target a path OUTSIDE the workspace: Q21 auto-allows workspace writes, so
        // an in-workspace write no longer opens a pending item to inspect.
        var outsideTarget = Path.Combine(tempRoot, "preview-outside.txt");
        File.WriteAllText(outsideTarget, "one\ntwo\nthree\n");
        var previewAudit = new OperationAudit(Path.Combine(tempRoot, "audit-preview"));
        var previewGate = new ApprovalGate(new PermissionPolicy(), previewAudit);
        var previewCenter = new AgentControlCenter();
        var previewTask = previewCenter.Enqueue("preview session", "Pi Agent", "test/model");
        previewTask.Start();
        var previewSession = new FairyCodeSession(
            previewTask.Id, previewTask.Title, workspace, "Pi Agent", "test/model",
            previewTask, previewGate, previewAudit, _ => { });
        var decision = previewSession.DecideAsync(new EngineToolCall("write", new Dictionary<string, string>
        {
            ["path"] = outsideTarget,
            ["content"] = "one\ntwo\nTHREE\n"
        }));
        await Task.Delay(300);
        var pendingPreview = previewCenter.Pending().Single();
        Assert(pendingPreview.Prompt.Contains("变更预览", StringComparison.Ordinal),
            "the pending approval carries the preview");
        Assert(pendingPreview.Prompt.Contains("+THREE", StringComparison.Ordinal), "the preview shows the new line");
        previewCenter.Answer(pendingPreview.Id, approved: false);
        var deniedPreview = await decision;
        Assert(!deniedPreview.Allowed, "denying the preview denies the write");
        previewSession.Dispose();
    }

    // ---- 13. Follow-ups while the agent is running (Q15): steer, not a bare prompt ----
    // The engine rejects a `prompt` while it is processing unless streamingBehavior says what to
    // do with it. This drives the real vendored Pi against a local OpenAI-compatible mock model:
    // the first answer is held open, a follow-up is sent mid-run, and the mock must receive that
    // follow-up in the next model request before the run settles.
    {
        var locator = new PiAgentLocator();
        var availability = await locator.ProbeAsync();
        var extension = FindAsset("Assets", "Pi", "fairy-approval.ts");
        if (!availability.IsReady || extension is null)
        {
            Console.WriteLine($"  note: follow-up delivery not exercised ({availability.State}: {availability.Detail})");
        }
        else
        {
            var firstSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var followUpSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requestBodies = new List<string>();
            var requestLog = new List<string>();
            var requestGate = new object();

            static string Sse(string text)
            {
                static string Chunk(object payload) => "data: " + JsonSerializer.Serialize(payload) + "\n\n";
                return Chunk(new
                       {
                           choices = new[]
                           {
                               new
                               {
                                   index = 0,
                                   delta = new { role = "assistant", content = text },
                                   finish_reason = (string?)null
                               }
                           }
                       })
                       + Chunk(new
                       {
                           choices = new[]
                           {
                               new { index = 0, delta = new { }, finish_reason = "stop" }
                           }
                       })
                       + "data: [DONE]\n\n";
            }

            var provider = new LocalHttpServer(async request =>
            {
                lock (requestGate)
                {
                    requestLog.Add($"{request.Method} {request.Path} ({request.Body.Length}B)");
                }
                if (request.Method != "POST") return new HttpResponseData(200, "{\"data\":[]}", "application/json");
                lock (requestGate) requestBodies.Add(request.Body);

                if (request.Body.Contains("follow-up instruction", StringComparison.Ordinal))
                {
                    followUpSeen.TrySetResult(true);
                    return new HttpResponseData(200, Sse("follow-up answer"), "text/event-stream");
                }

                if (!request.Body.Contains("initial question", StringComparison.Ordinal))
                    return new HttpResponseData(200, Sse("noop"), "text/event-stream");

                firstSeen.TrySetResult(true);
                await releaseFirst.Task.ConfigureAwait(false);
                return new HttpResponseData(200, Sse("initial answer"), "text/event-stream");
            });
            Assert(provider.Start(0, IPAddress.Loopback), "the mock model provider binds");

            var oracle = new FakeOracle((_, _, _) => Task.FromResult((false, "测试环境一律拦截")));
            var bridge = new FairyCodeBridgeServer(oracle);
            Assert(bridge.Start(), "bridge for the follow-up test binds");

            var binding = new PiModelBinding("fairy-endpoint", "mock-model", new Dictionary<string, string>
            {
                ["FAIRY_CUSTOM_BASE_URL"] = $"http://127.0.0.1:{provider.Port}/v1",
                ["FAIRY_CUSTOM_MODEL"] = "mock-model",
                ["FAIRY_CUSTOM_KEY"] = "sk-not-a-real-key",
                ["PI_CODING_AGENT_DIR"] = Path.Combine(tempRoot, "pi-agent-followup")
            }, "custom/mock-model");
            var events = new List<PiEvent>();
            var process = PiAgentProcess.Start(
                new PiLaunchOptions(availability.NodePath!, availability.CliPath!, extension, workspace,
                    "followup-test", bridge.Url!, bridge.Token, binding),
                piEvent => { lock (events) events.Add(piEvent); },
                line => { lock (events) events.Add(new PiEvent(PiEventKind.Other, Detail: "stderr: " + line)); });

            async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 30_000)
            {
                var deadline = Environment.TickCount64 + timeoutMs;
                while (Environment.TickCount64 < deadline)
                {
                    if (condition()) return true;
                    await Task.Delay(50);
                }
                return condition();
            }

            try
            {
                await process.SendPromptAsync("initial question");
                if (!await WaitUntil(() => firstSeen.Task.IsCompleted))
                {
                    string diag;
                    lock (events)
                    {
                        diag = string.Join(" || ", events
                            .Where(e => e.Kind is not PiEventKind.ToolStart)
                            .Select(e => $"{e.Kind}:{e.Detail}:{e.Text}").TakeLast(40));
                    }
                    string reqs;
                    lock (requestGate) reqs = string.Join(" || ", requestLog.TakeLast(10));
                    throw new Exception(
                        $"FAILED: the agent reaches the model while the session is running. events=[{diag}] requests=[{reqs}]");
                }

                // The old follow-up path: a bare prompt while the agent is processing. Pi refuses
                // it; the acknowledgement now turns that into an exception instead of a silent
                // "sent" the user would never see handled.
                var bareRefused = false;
                try { await process.SendPromptAsync("bare follow-up"); }
                catch (InvalidOperationException ex)
                {
                    bareRefused = ex.Message.Contains("already processing", StringComparison.OrdinalIgnoreCase);
                }
                Assert(bareRefused, "a prompt refused by the engine is reported to the caller");

                await process.SendPromptAsync("follow-up instruction", streamingBehavior: "steer");
                Assert(await WaitUntil(() =>
                        events.Count(e => e.Kind == PiEventKind.Response && e.Detail == "prompt" && e.Text is null) >= 2),
                    "Pi accepts the steered follow-up while streaming");

                releaseFirst.TrySetResult(true);
                Assert(await WaitUntil(() => followUpSeen.Task.IsCompleted),
                    "the steered follow-up reaches the next model step");
                Assert(await WaitUntil(() => events.Any(e => e.Kind == PiEventKind.Settled)),
                    "the run settles only after processing the follow-up");
                lock (requestGate)
                {
                    Assert(requestBodies.Any(b => b.Contains("follow-up instruction", StringComparison.Ordinal)),
                        "the follow-up text is in the model request");
                }
                lock (events)
                {
                    Assert(events.Any(e => e.Kind == PiEventKind.Text && e.Text == "initial answer"),
                        "the first answer is streamed");
                    Assert(events.Any(e => e.Kind == PiEventKind.Text && e.Text == "follow-up answer"),
                        "the follow-up's answer is streamed before the run settles");
                }
            }
            finally
            {
                process.Dispose();
                bridge.Stop();
                provider.Stop();
            }
        }
    }

    Console.WriteLine($"All {checks} Fairy Code checks passed.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{checks} checks passed, then: {ex.Message}");
    return 1;
}
finally
{
    try { Directory.Delete(tempRoot, true); } catch (IOException) { }
}

static EngineToolCall Command(string command) =>
    new("bash", new Dictionary<string, string> { ["command"] = command });

static HttpRequestMessage JsonPost(string url, object payload, string? bridgeToken = null)
{
    var request = new HttpRequestMessage(HttpMethod.Post, url)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json")
    };
    if (bridgeToken is not null) request.Headers.Add("X-Fairy-Bridge", bridgeToken);
    return request;
}

static string? FindAsset(params string[] parts)
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
        if (File.Exists(candidate)) return candidate;
        dir = dir.Parent;
    }
    return null;
}

internal sealed class FakeOracle(
    Func<string, EngineToolCall, CancellationToken, Task<(bool, string)>> handler) : IToolOracle
{
    public Task<(bool Allowed, string Reason)> DecideAsync(
        string taskId, EngineToolCall call, CancellationToken cancellationToken) => handler(taskId, call, cancellationToken);
}

internal sealed class FakeModels : IFairyCodeModelSource
{
    public (EndpointSettings Endpoint, string? ApiKey)? Read() =>
        (new EndpointSettings("DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", null, true), "sk-test");
}

internal sealed class UnavailableEngine : IEngineLocator
{
    public Task<EngineAvailability> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(EngineAvailability.Unusable(EngineAvailabilityState.CliMissing,
            "未找到 Pi Agent CLI（@earendil-works/pi-coding-agent）：请先安装该包，或用 FAIRY_PI_CLI 指定 cli.js 路径"));
}
