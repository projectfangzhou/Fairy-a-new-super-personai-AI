using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using MyAiAssistant.Services.FairyCode;

namespace MyAiAssistant.Services;

/// <summary>
/// Dispatches a coding task to the Fairy Code engine from inside a chat turn and returns at
/// once, so the user can keep talking.
///
/// Why it does not wait (DESIGN decision Q24/Q28): a coding task runs for minutes and the
/// engine belongs to the conversation that started it. Blocking the turn would freeze the chat
/// for exactly as long, with no way out, so the tool launches and hands back a task id the
/// model can report and later query with <c>fairy_code_status</c>. Completion is not lost: the
/// task is tracked by <see cref="FairyCodeChatTasks"/>, which hands its outcome back into the
/// conversation when it ends (Q16).
///
/// Why it refuses without a workspace (Q23/Q27): the workspace is the user's decision and is
/// configured in the control centre. Guessing a directory would mean editing a project the user
/// never named, so a missing workspace is a refusal with an instruction, not a default.
///
/// Only engines that pass every tool call through the approval gate are dispatchable
/// (Q32/Q33) — today that is Pi Agent alone.
/// </summary>
public sealed class FairyCodeTool : ITool
{
    private readonly FairyCodeSessionManager _manager;
    private readonly CodingEngineRegistry _engines;
    private readonly FairyCodeChatTasks _chatTasks;
    private readonly Func<string> _configuredWorkspace;
    private readonly Func<string> _configuredEngine;
    private readonly Action<string, string>? _notify;

    public FairyCodeTool(
        FairyCodeSessionManager manager,
        CodingEngineRegistry engines,
        FairyCodeChatTasks chatTasks,
        Func<string> configuredWorkspace,
        Func<string> configuredEngine,
        Action<string, string>? notify = null)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _engines = engines ?? throw new ArgumentNullException(nameof(engines));
        _chatTasks = chatTasks ?? throw new ArgumentNullException(nameof(chatTasks));
        _configuredWorkspace = configuredWorkspace ?? throw new ArgumentNullException(nameof(configuredWorkspace));
        _configuredEngine = configuredEngine ?? throw new ArgumentNullException(nameof(configuredEngine));
        _notify = notify;
    }

    public string Name => "fairy_code";

    public string Description =>
        "把编码任务派发给工作区里的编码 agent（Fairy Code）。用于改代码、修 bug、重构、补测试。" +
        "派发后立即返回任务编号，任务在后台跑；结束后结果（改动文件与摘要）会回到当前对话，并弹出通知；" +
        "运行期间用户再说的话会先问是派给 Fairy Code 还是开始新对话。用 fairy_code_status 查询进度。" +
        "不适合问知识、查文档或闲聊——那些直接回答。";

    public List<ToolParameter> Parameters =>
    [
        new()
        {
            Name = "prompt",
            Type = "string",
            Description = "要在工作区里完成的任务，写清楚改什么、达到什么效果。例如「修复 Tests/Foo 里失败的用例」。",
            Required = true
        }
    ];

    public async Task<string> ExecuteAsync(JsonObject args)
    {
        var prompt = (args["prompt"]?.GetValue<string>() ?? string.Empty).Trim();
        if (prompt.Length == 0)
            return "未派发：没有说明要做什么。";

        var workspace = _configuredWorkspace().Trim();
        if (workspace.Length == 0)
            return "未派发：还没有配置工作区。请在 Agent 控制中心 → Fairy Code → 默认工作区 里填上项目目录，再让我做。";

        if (!Directory.Exists(workspace))
            return $"未派发：配置的工作区不存在（{workspace}）。请在控制中心改成已存在的目录。";

        var engine = _engines.DefaultDispatchable(_configuredEngine());
        if (engine is null)
            return "未派发：没有可用的编码引擎。请确认 Pi Agent 已安装（node + pi CLI）。";

        void OnUi(FairyCodeUiEvent uiEvent)
        {
            // Events arrive on the engine's thread; nothing here reads them back, so the only
            // job is to ignore them rather than let an exception escape into the engine.
            _ = uiEvent;
        }

        var (result, session) = await _manager
            .OpenAsync(workspace, OnUi, Shorten(prompt, 48), interactive: false)
            .ConfigureAwait(false);

        if (!result.Ok || session is null)
            return $"未启动：{result.Message}";

        try
        {
            await session.SendPromptAsync(prompt).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            session.Fail($"发送任务失败：{ex.GetType().Name}");
            return $"任务 {result.TaskId} 启动后发送失败：{ex.Message}";
        }

        // From here on the task belongs to this conversation: the next user message may be a
        // follow-up for it (Q15), and its terminal outcome is handed back as a block (Q16/Q28).
        _chatTasks.Track(result.TaskId!, session, prompt);
        WatchForCompletion(result.TaskId!, session, prompt);

        var builder = new StringBuilder()
            .AppendLine($"已派发，任务编号 {result.TaskId}，引擎 {engine.DisplayName}。")
            .AppendLine($"工作区：{workspace}");
        if (!string.IsNullOrWhiteSpace(result.Note))
            builder.AppendLine(result.Note);
        return builder
            .AppendLine("任务在后台运行，结束后结果会带回当前对话，并弹出通知。你可以继续聊别的。")
            .Append("查看进度：调用 fairy_code_status，task_id 传上面的编号。")
            .ToString();
    }

    /// <summary>
    /// Watches the session off the tool's own call stack so the chat turn can return. The tray
    /// notification (Q34) lives here; the in-conversation handoff (Q16) is driven separately by
    /// <see cref="FairyCodeChatTasks"/> so it does not depend on the tool still being alive.
    /// </summary>
    private void WatchForCompletion(string taskId, FairyCodeSession session, string prompt)
    {
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 60 * 60 * 12; i++)
            {
                var snapshot = session.Handle.Snapshot();
                if (snapshot.IsTerminal || !session.IsRunning)
                {
                    var title = snapshot.State.ToString() switch
                    {
                        "Completed" => "Fairy Code 已完成",
                        "Failed" => "Fairy Code 失败",
                        "Cancelled" => "Fairy Code 已停止",
                        _ => "Fairy Code 已结束"
                    };
                    _notify?.Invoke(title, $"{taskId} · {Shorten(prompt, 60)}");
                    return;
                }
                await Task.Delay(1000).ConfigureAwait(false);
            }
        });
    }

    private static string Shorten(string value, int max)
    {
        var single = value.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= max ? single : single[..max] + "…";
    }
}

/// <summary>
/// Reads the state of a dispatched coding task. Exists because <see cref="FairyCodeTool"/>
/// returns immediately: without a way to ask later, "dispatched" would be the last thing the
/// model could ever say about the work it started.
/// </summary>
public sealed class FairyCodeStatusTool : ITool
{
    private readonly FairyCodeSessionManager _manager;

    public FairyCodeStatusTool(FairyCodeSessionManager manager) =>
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));

    public string Name => "fairy_code_status";

    public string Description =>
        "查询 Fairy Code 编码任务的进度。task_id 省略时列出全部会话。";

    public List<ToolParameter> Parameters =>
    [
        new()
        {
            Name = "task_id",
            Type = "string",
            Description = "fairy_code 返回的任务编号。省略则列出当前全部会话。",
            Required = false
        }
    ];

    public Task<string> ExecuteAsync(JsonObject args)
    {
        var taskId = (args["task_id"]?.GetValue<string>() ?? string.Empty).Trim();
        var sessions = _manager.Sessions();

        if (taskId.Length > 0)
        {
            var match = sessions.FirstOrDefault(s => string.Equals(s.TaskId, taskId, StringComparison.Ordinal));
            if (match is null) return Task.FromResult($"没有找到任务 {taskId}。");

            var handle = _manager.TryGet(taskId, out var session) ? session.Handle.Snapshot() : null;
            var state = handle?.State.ToString() ?? (match.IsRunning ? "Running" : "已结束");
            var builder = new StringBuilder()
                .AppendLine($"任务 {match.TaskId}：{state}")
                .AppendLine($"标题：{match.Title}")
                .AppendLine($"工作区：{match.Workspace}")
                .Append($"引擎：{match.Engine} · {match.Model ?? "未知模型"}");
            if (handle is { StepLabel: not null }) builder.Append($"\n当前步骤：{handle.StepLabel}");
            if (!string.IsNullOrWhiteSpace(match.LastError)) builder.Append($"\n错误：{match.LastError}");
            return Task.FromResult(builder.ToString());
        }

        if (sessions.Count == 0) return Task.FromResult("当前没有 Fairy Code 任务。");

        var listing = new StringBuilder("Fairy Code 任务：\n");
        foreach (var s in sessions.OrderByDescending(s => s.StartedAt).Take(10))
        {
            var state = _manager.TryGet(s.TaskId, out var live) ? live.Handle.Snapshot().State.ToString() : "已结束";
            listing.AppendLine($"· {s.TaskId} · {state} · {Shorten(s.Title, 40)}");
        }
        return Task.FromResult(listing.ToString().TrimEnd());
    }

    private static string Shorten(string value, int max)
    {
        var single = value.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= max ? single : single[..max] + "…";
    }
}
