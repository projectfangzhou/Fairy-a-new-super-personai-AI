// 第一步实证：引擎探测 + 工作区放行规则。只读，不启动任何编码任务。
using System.Text;
using MyAiAssistant.Services;
using MyAiAssistant.Services.FairyCode;
using MyAiAssistant.Services.Permissions;

Console.OutputEncoding = Encoding.UTF8;
var failed = 0;
var checks = 0;

void Check(string name, bool ok, string detail = "")
{
    checks++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
    if (!ok) failed++;
}

Console.WriteLine("=== 引擎注册表（真实探测本机）===");
var registry = new CodingEngineRegistry();
var engines = registry.Refresh();
foreach (var e in engines)
{
    Console.WriteLine($"  {e.Id,-11} {e.DisplayName,-18} {e.Version,-10} dispatch={e.CanDispatch,-5} {e.Locator}");
    Console.WriteLine($"              备注：{e.Note}");
}

var pi = engines.First(e => e.Id == "pi");
Check("Pi Agent 被探测到且可派发", pi.CanDispatch && pi.Version != "未安装" && pi.Version != "不可用",
    $"version={pi.Version}");

var dispatchable = engines.Where(e => e.CanDispatch).Select(e => e.Id).ToArray();
Check("只有 Pi Agent 可派发（Q32/Q33）", dispatchable.Length == 1 && dispatchable[0] == "pi",
    string.Join(",", dispatchable));

var claude = engines.First(e => e.Id == "claude");
Check("Claude Code 被探测到但不派发（拦不到它的写入）",
    claude.Version != "未安装" && !claude.CanDispatch, $"version={claude.Version}");

Check("默认派发引擎是 pi", registry.DefaultDispatchable(null)?.Id == "pi");
Check("配置一个不可派发的引擎时回退到 pi", registry.DefaultDispatchable("claude")?.Id == "pi");

// The registry has to resolve the same engine PiAgentLocator starts: the bundled copy (or an
// explicit FAIRY_PI_CLI), not only whatever global `pi` happens to be on PATH. On a machine with
// just the bundled engine the old lookup found nothing and FairyCodeTool refused every dispatch.
Console.WriteLine();
Console.WriteLine("=== 派发注册表认环境变量指定的 Pi ===");
var fakeCli = Path.Combine(Path.GetTempPath(), "fairy-pi-fake-" + Guid.NewGuid().ToString("N") + ".js");
File.WriteAllText(fakeCli, "console.log('9.9.9');");
var previousPiOverride = Environment.GetEnvironmentVariable("FAIRY_PI_CLI");
try
{
    Environment.SetEnvironmentVariable("FAIRY_PI_CLI", fakeCli);
    var overridden = new CodingEngineRegistry().DefaultDispatchable("pi");
    Check("FAIRY_PI_CLI 指定的 Pi 被派发注册表认到", overridden is not null && overridden.Locator == fakeCli,
        overridden?.Locator ?? "null");
    Check("实际运行 cli 的版本被报告", overridden?.Version == "9.9.9", overridden?.Version ?? "");
}
finally
{
    Environment.SetEnvironmentVariable("FAIRY_PI_CLI", previousPiOverride);
    try { File.Delete(fakeCli); } catch { }
}

Console.WriteLine();
Console.WriteLine("=== 工作区放行规则（Q21）===");
var scratch = Path.Combine(AppContext.BaseDirectory, "ws-scratch");
Directory.CreateDirectory(scratch);
var workspace = Path.Combine(scratch, "fairy-ws-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(workspace);
var sub = Path.Combine(workspace, "src");
Directory.CreateDirectory(sub);
var outside = Path.Combine(scratch, "fairy-outside-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(outside);

try
{
    var classifier = new FairyToolClassifier(workspace);

    // 工作区内新建：放行
    var newFile = classifier.Classify(new EngineToolCall("write",
        new Dictionary<string, string> { ["path"] = Path.Combine(sub, "new.cs"), ["content"] = "x" }));
    Check("工作区内新建文件自动放行", newFile.Request.Category == RiskCategory.None,
        $"{newFile.Request.Summary}");

    // 工作区内覆盖既有文件：也放行（这是 Q21 的核心）
    var existing = Path.Combine(sub, "exists.cs");
    File.WriteAllText(existing, "old");
    var overwrite = classifier.Classify(new EngineToolCall("write",
        new Dictionary<string, string> { ["path"] = existing, ["content"] = "new" }));
    Check("工作区内覆盖既有文件自动放行", overwrite.Request.Category == RiskCategory.None,
        overwrite.Request.Summary);

    // 相对路径落到工作区内：放行
    var relative = classifier.Classify(new EngineToolCall("edit",
        new Dictionary<string, string> { ["path"] = @"src\relative.cs", ["content"] = "x" }));
    Check("相对路径解析到工作区内自动放行", relative.Request.Category == RiskCategory.None,
        relative.Request.Summary);

    // .. 逃逸到工作区外：必须拦
    var escape = classifier.Classify(new EngineToolCall("write",
        new Dictionary<string, string> { ["path"] = @"..\..\escape.cs", ["content"] = "x" }));
    Check(".. 逃逸到工作区外需要审批", escape.Request.Category != RiskCategory.None,
        escape.Request.Summary);

    // 绝对路径在工作区外：必须拦
    var absolute = classifier.Classify(new EngineToolCall("write",
        new Dictionary<string, string> { ["path"] = Path.Combine(outside, "x.cs"), ["content"] = "x" }));
    Check("工作区外绝对路径需要审批", absolute.Request.Category != RiskCategory.None,
        absolute.Request.Summary);

    // 工作区内的凭据文件：仍然拦
    var env = classifier.Classify(new EngineToolCall("write",
        new Dictionary<string, string> { ["path"] = Path.Combine(workspace, ".env"), ["content"] = "k=v" }));
    Check("工作区内的 .env 仍需审批（凭据豁免）", env.Request.Category == RiskCategory.ReadWriteCredentials,
        env.Request.Summary);

    // 命令执行：一律审批
    var command = classifier.Classify(new EngineToolCall("bash",
        new Dictionary<string, string> { ["command"] = "npm install left-pad" }));
    Check("命令执行一律需要审批", command.Request.Category != RiskCategory.None,
        command.Request.Summary);

    var readonlyCommand = classifier.Classify(new EngineToolCall("bash",
        new Dictionary<string, string> { ["command"] = "git status" }));
    Check("只读命令自动放行", readonlyCommand.Request.Category == RiskCategory.None,
        readonlyCommand.Request.Summary);

    // 只读读取：放行
    var read = classifier.Classify(new EngineToolCall("read",
        new Dictionary<string, string> { ["path"] = existing }));
    Check("只读读取自动放行", read.Request.Category == RiskCategory.None && read.IsReadOnly);

    Check("IsInsideWorkspace 接受工作区根目录", classifier.IsInsideWorkspace(workspace));
    Check("IsInsideWorkspace 接受工作区子目录", classifier.IsInsideWorkspace(sub));
    Check("IsInsideWorkspace 拒绝工作区外的同级目录", !classifier.IsInsideWorkspace(outside));
    Check("IsInsideWorkspace 拒绝前缀相同的伪子目录",
        !classifier.IsInsideWorkspace(workspace + "-evil" + Path.DirectorySeparatorChar + "x.cs"));
}
finally
{
    try { Directory.Delete(workspace, true); } catch { }
    try { Directory.Delete(outside, true); } catch { }
}

Console.WriteLine();
Console.WriteLine(failed == 0
    ? $"All {checks} Fairy Code step-1 checks passed."
    : $"FAILED: {failed} step-1 checks did not pass");
return failed == 0 ? 0 : 1;
