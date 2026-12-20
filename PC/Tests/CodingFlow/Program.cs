// 第五步的纯逻辑：派发选择（Q15）、编码任务的改动/摘要收集，以及任务结束时交给对话的
// outcome（Q16/Q28）。不启动真实引擎，不依赖 WPF；真实窗口与 ViewModel 的联动由界面夹具验证。
using System.Text;
using MyAiAssistant.Services.AgentControl;
using MyAiAssistant.Services.FairyCode;
using MyAiAssistant.Services.Permissions;

Console.OutputEncoding = Encoding.UTF8;
var checks = 0;
var failed = 0;

void Check(string name, bool ok, string detail = "")
{
    checks++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
    if (!ok) failed++;
}

Console.WriteLine("=== Q15：这句话更像给 coding 的，还是普通聊天？ ===");
{
    Check("函数 + 测试 + 改一下 → 派给 coding 作主按钮",
        CodingFollowUpHeuristic.LooksLikeCodingInstruction("再改一下那个函数，顺便把测试补上"));
    Check("文件路径 / 扩展名 → coding",
        CodingFollowUpHeuristic.LooksLikeCodingInstruction("把 src/Login.cs 的重试次数改成 5"));
    Check("反引号里的符号 / 调用 → coding",
        CodingFollowUpHeuristic.LooksLikeCodingInstruction("看看 `RetryAsync` 为什么没生效"));
    Check("英文 bug / fix / test → coding",
        CodingFollowUpHeuristic.LooksLikeCodingInstruction("fix the failing login test"));
    Check("普通闲聊不抢主按钮",
        !CodingFollowUpHeuristic.LooksLikeCodingInstruction("今天天气怎么样？") &&
        !CodingFollowUpHeuristic.LooksLikeCodingInstruction("给我讲个笑话") &&
        !CodingFollowUpHeuristic.LooksLikeCodingInstruction("帮我写一首关于秋天的诗") &&
        !CodingFollowUpHeuristic.LooksLikeCodingInstruction("谢谢"));
    Check("空文本不算 coding", !CodingFollowUpHeuristic.LooksLikeCodingInstruction("") &&
        !CodingFollowUpHeuristic.LooksLikeCodingInstruction("   "));
    Check("普通括号不是函数调用",
        !CodingFollowUpHeuristic.LooksLikeCodingInstruction("今天好热（三十度）"));
}

Console.WriteLine();
Console.WriteLine("=== Q15：派发选择状态机 —— 一条消息只能被路由一次 ===");
{
    var gate = new CodingDispatchGate();
    Check("初始没有待选择", !gate.IsAwaiting && gate.Resolve(CodingDispatchChoice.Coding) is null && gate.Cancel() is null);

    var question = gate.Ask("再改一下那个函数", false, "task-1", "修复登录重试");
    Check("Ask 生成建议：coding 意图 → 主按钮派给 coding", question.SuggestCoding);
    Check("待选择指向运行中的任务", gate.IsAwaiting && gate.IsAwaitingFor("task-1") && !gate.IsAwaitingFor("task-2"));
    Check("已有待选择时再 Ask 被拒绝",
        Throws<InvalidOperationException>(() => gate.Ask("另一条", false, "task-1", "修复登录重试")));

    var resolved = gate.Resolve(CodingDispatchChoice.Coding);
    Check("Resolve 拿走待选文本并清空状态",
        resolved is not null && resolved.Question.Text == "再改一下那个函数" && resolved.Choice == CodingDispatchChoice.Coding && !gate.IsAwaiting);
    Check("重复 Resolve 不会路由第二次", gate.Resolve(CodingDispatchChoice.Chat) is null);

    var casual = gate.Ask("今天天气怎么样？", true, "task-1", "修复登录重试");
    Check("闲聊 → 建议主按钮开始新对话，且记住来自语音", !casual.SuggestCoding && casual.FromVoice);
    var chat = gate.Resolve(CodingDispatchChoice.Chat);
    Check("选择开始新对话", chat is not null && chat.Choice == CodingDispatchChoice.Chat && chat.Question.FromVoice);

    var waiting = gate.Ask("把测试也补上", false, "task-1", "修复登录重试");
    var cancelled = gate.Cancel();
    Check("Cancel 会把未发出的消息交还，不静默丢失",
        cancelled is not null && cancelled.Text == waiting.Text && !gate.IsAwaiting);
}

Console.WriteLine();
Console.WriteLine("=== Q16：任务产物格式与路径 ===");
{
    var outcome = new CodingTaskOutcome(
        "abc123def456",
        "修复登录重试",
        "修复登录重试",
        @"C:\work\project",
        "Pi Agent",
        AgentTaskState.Completed,
        ["src/Login.cs", "Tests/LoginTests.cs"],
        "已把重试次数改为 5，并补了缓存回退。",
        null,
        DateTimeOffset.UtcNow.AddMinutes(-2),
        DateTimeOffset.UtcNow);
    var text = outcome.ToChatText();
    Check("交回聊天历史的文本带任务结果标记", text.Contains("[Fairy Code 任务结果]", StringComparison.Ordinal));
    Check("文本里有任务编号、状态、改动文件与摘要",
        text.Contains("abc123def456", StringComparison.Ordinal) &&
        text.Contains("已完成", StringComparison.Ordinal) &&
        text.Contains("src/Login.cs", StringComparison.Ordinal) &&
        text.Contains("Tests/LoginTests.cs", StringComparison.Ordinal) &&
        text.Contains("已把重试次数改为 5", StringComparison.Ordinal));
    Check("短摘要点明状态与文件数", outcome.ShortSummary == "已完成 · 改动 2 个文件");

    var failedOutcome = outcome with { State = AgentTaskState.Failed, ChangedFiles = [], Summary = "", Error = "引擎进程已退出" };
    var failedText = failedOutcome.ToChatText();
    Check("失败任务也交回，并带上错误与「未改动文件」",
        failedText.Contains("失败", StringComparison.Ordinal) &&
        failedText.Contains("错误：引擎进程已退出", StringComparison.Ordinal) &&
        failedText.Contains("改动文件：无", StringComparison.Ordinal));
    Check("失败任务的短摘要", failedOutcome.ShortSummary == "失败 · 未改动文件");

    Check("工作区内路径显示为相对路径（/）",
        CodingTaskOutcome.DisplayPath(@"C:\work\project\src\Login.cs", @"C:\work\project") == "src/Login.cs");
    Check("工作区外路径保持绝对路径，提醒越界",
        CodingTaskOutcome.DisplayPath(@"C:\Windows\System32\drivers\etc\hosts", @"C:\work\project") == @"C:\Windows\System32\drivers\etc\hosts");
    Check("空路径不产生脏条目", CodingTaskOutcome.DisplayPath("", @"C:\work\project") == "");
}

Console.WriteLine();
Console.WriteLine("=== Q16/Q28：聊天派发的任务跟踪与结束移交 ===");
var scratch = Path.Combine(Path.GetTempPath(), "fairyai-codingflow-" + Guid.NewGuid().ToString("N")[..8]);
var workspace = Path.Combine(scratch, "project");
Directory.CreateDirectory(Path.Combine(workspace, "src"));
Directory.CreateDirectory(Path.Combine(workspace, "Tests"));
try
{
    var center = new AgentControlCenter();
    var audit = new OperationAudit(Path.Combine(scratch, "audit"));
    var gate = new ApprovalGate(new PermissionPolicy(), audit);
    string? sentFollowUp = null;
    var tracker = new FairyCodeChatTasks(center, (_, text) =>
    {
        sentFollowUp = text;
        return Task.CompletedTask;
    });
    var outcomes = new List<CodingTaskOutcome>();
    tracker.Completed += outcome => outcomes.Add(outcome);

    (AgentTaskHandle Handle, FairyCodeSession Session) NewSession(string title)
    {
        var handle = center.Enqueue(title, "Pi Agent", "test-model");
        handle.Start();
        var session = new FairyCodeSession(
            handle.Id, handle.Title, workspace, "Pi Agent", "test-model", handle, gate, audit,
            _ => { }, interactive: false);
        return (handle, session);
    }

    var (handle, session) = NewSession("修复登录重试");
    tracker.Track(session.TaskId, session, "修复登录重试，把重试次数调到 5");

    Check("派发后任务被认作聊天任务", tracker.IsChatTask(session.TaskId) && tracker.LatestRunning()?.TaskId == session.TaskId);
    Check("运行中的任务带标题与原始指令",
        tracker.LatestRunning() is { Title: "修复登录重试" } running && running.Prompt == "修复登录重试，把重试次数调到 5");
    Check("未知任务不是聊天任务", !tracker.IsChatTask("nope") && !tracker.IsChatTask(null));

    var follow = await tracker.SendFollowUpAsync(session.TaskId, "再改一下那个函数");
    Check("后续指令被送进同一个任务（Q15 → 同一 session）", follow.Ok && sentFollowUp == "再改一下那个函数");

    // 两个工作区内的写/编辑：Q21 下自动放行，但必须进入移交清单。
    var write = await session.DecideAsync(new EngineToolCall("write", new Dictionary<string, string>
    {
        ["path"] = "src/Login.cs",
        ["content"] = "class Login {}"
    }));
    var edit = await session.DecideAsync(new EngineToolCall("edit", new Dictionary<string, string>
    {
        ["path"] = "Tests/LoginTests.cs",
        ["content"] = "class Tests {}"
    }));
    Check("工作区内写/编辑被放行，并记录到 ChangedFiles",
        write.Allowed && edit.Allowed &&
        session.ChangedFiles.Count == 2 &&
        session.ChangedFiles.Any(p => p.EndsWith("Login.cs", StringComparison.Ordinal)) &&
        session.ChangedFiles.Any(p => p.EndsWith("LoginTests.cs", StringComparison.Ordinal)));

    // 真正的对话文本：工具前的一句不算结论，最后一个工具之后的那段才是。
    session.OnEvent(new PiEvent(PiEventKind.Text, "我先看一下登录重试的实现。"));
    session.OnEvent(new PiEvent(PiEventKind.ToolStart, ToolName: "write"));
    session.OnEvent(new PiEvent(PiEventKind.Text, "已把重试次数改为 5，并补了缓存回退。"));
    session.OnEvent(new PiEvent(PiEventKind.Settled));

    Check("任务完成只交回一份 outcome", outcomes.Count == 1 && handle.Snapshot().State == AgentTaskState.Completed);
    var done = outcomes[0];
    Check("outcome 带任务编号、标题、原始指令、工作区、引擎",
        done.TaskId == session.TaskId && done.Title == "修复登录重试" &&
        done.Prompt == "修复登录重试，把重试次数调到 5" && done.Workspace == workspace && done.Engine == "Pi Agent");
    Check("outcome 状态为已完成", done.State == AgentTaskState.Completed && done.StateLabel == "已完成" && done.ShortSummary == "已完成 · 改动 2 个文件");
    Check("改动文件显示为相对路径", done.ChangedFiles.Count == 2 &&
        done.ChangedFiles.Contains("src/Login.cs") && done.ChangedFiles.Contains("Tests/LoginTests.cs"));
    Check("摘要取最后一个工具之后的最终回答，不夹带工具前的话",
        done.Summary == "已把重试次数改为 5，并补了缓存回退。");
    Check("任务结束后不再出现在运行列表中", tracker.LatestRunning() is null);
    Check("已结束的任务仍被认作聊天任务（供通知去重）", tracker.IsChatTask(session.TaskId));

    var lateFollow = await tracker.SendFollowUpAsync(session.TaskId, "还在吗");
    Check("任务结束后的后续指令明确失败，不假装送进去了", !lateFollow.Ok && lateFollow.Message.Contains("结束", StringComparison.Ordinal));
    session.OnEvent(new PiEvent(PiEventKind.Settled));
    Check("重复 Settled 不会再次交回", outcomes.Count == 1);

    // 失败也要交回：用户应该看到错误，而不是只收到一条“任务失败”的通知。
    var (failHandle, failSession) = NewSession("运行登录测试");
    tracker.Track(failSession.TaskId, failSession, "运行登录测试");
    failSession.OnEvent(new PiEvent(PiEventKind.Error, Detail: "引擎进程已退出"));
    Check("失败任务交回 outcome", outcomes.Count == 2 && outcomes[1].State == AgentTaskState.Failed);
    Check("失败 outcome 带错误、没有改动文件", outcomes[1].Error == "引擎进程已退出" && outcomes[1].ChangedFiles.Count == 0);
    Check("失败后不在运行列表", tracker.LatestRunning() is null && failHandle.Snapshot().State == AgentTaskState.Failed);

    // 被用户停止的任务也要交回，并明确标成已停止。
    var (_, stopSession) = NewSession("重构路由");
    tracker.Track(stopSession.TaskId, stopSession, "重构路由");
    center.RequestStop(stopSession.TaskId);
    Check("停止任务交回 outcome", outcomes.Count == 3 && outcomes[2].State == AgentTaskState.Cancelled &&
        outcomes[2].StateLabel == "已停止" && stopSession.Handle.Snapshot().State == AgentTaskState.Cancelled);
    var stoppedFollow = await tracker.SendFollowUpAsync(stopSession.TaskId, "继续");
    Check("停止后不能继续派发", !stoppedFollow.Ok && stoppedFollow.Message.Contains("结束", StringComparison.Ordinal));

    // 两个任务同时运行：后续消息默认去最近派发的那个；它结束以后回落到另一个。
    var (_, older) = NewSession("旧任务");
    var (_, newer) = NewSession("新任务");
    tracker.Track(older.TaskId, older, "旧任务");
    tracker.Track(newer.TaskId, newer, "新任务");
    Check("多个任务运行时，默认指向最近派发的那个", tracker.LatestRunning()?.TaskId == newer.TaskId);
    newer.Fail("先结束");
    Check("最近的任务结束后，指向仍在运行的旧任务", tracker.LatestRunning()?.TaskId == older.TaskId);
    older.Complete();
    Check("全部结束后运行列表为空", tracker.LatestRunning() is null);

    Check("全部结束后 tracker 仍可安全拒绝后续指令",
        !(await tracker.SendFollowUpAsync(older.TaskId, "x")).Ok);

    tracker.Dispose();
    Check("Dispose 后不再接收任务", !tracker.IsChatTask(older.TaskId) && tracker.LatestRunning() is null);
}
finally
{
    try { Directory.Delete(scratch, recursive: true); } catch { }
}

Console.WriteLine();
Console.WriteLine(failed == 0
    ? $"All {checks} coding-flow checks passed."
    : $"FAILED: {failed} of {checks} coding-flow checks failed.");
return failed == 0 ? 0 : 1;

static bool Throws<T>(Action action) where T : Exception
{
    try { action(); return false; }
    catch (T) { return true; }
}
