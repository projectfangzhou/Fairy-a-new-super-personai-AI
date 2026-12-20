using System.Text.RegularExpressions;

namespace MyAiAssistant.Services.FairyCode;

/// <summary>
/// A cheap, local guess at whether the user's sentence is aimed at the running coding task.
///
/// It only decides which of the two buttons gets the accent (Q15: "提到文件/函数/改 →
/// 「派给 Fairy Code」作为主按钮"). Both buttons are always present and either can be clicked,
/// so a wrong guess costs one click, never a lost message. No model is consulted: the question
/// must be on screen the moment the user sends, even when the model endpoint is slow or down.
/// </summary>
public static class CodingFollowUpHeuristic
{
    private static readonly string[] ChineseSignals =
    [
        "修复", "修改", "改动", "改一下", "改下", "改成", "改掉", "改改", "改这里", "改那个", "改这个",
        "重构", "实现", "补测试", "补上", "补充", "加上", "新增", "删掉", "删除", "移除",
        "测试", "用例", "报错", "异常", "编译", "构建", "函数", "方法", "接口", "模块",
        "文件", "代码", "项目", "工作区", "提交", "分支", "依赖", "日志", "页面", "组件",
        "样式", "路由", "配置", "脚本", "命令", "运行", "执行", "重试", "调用", "参数",
        "返回值", "类型", "变量", "类名", "字段", "数据库", "查询", "迁移", "部署", "打包",
        "排查", "调试", "单元测试"
    ];

    private static readonly Regex EnglishSignals = new(
        @"\b(fix|fixes|fixed|bug|bugs|refactor|implement|test|tests|compile|build|error|errors|exception|function|method|class|file|files|code|repo|repository|commit|branch|dependency|component|style|route|config|script|command|debug|crash|failing|rename|patch|edit|update|change|add|remove|delete|endpoint|api|database|query|migration|deploy|review|retry|syntax|lint|npm|dotnet|node|git|stacktrace|stack trace)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CodeFile = new(
        @"\b[\w.-]+\.(cs|csproj|sln|slnx|xaml|ts|tsx|js|jsx|mjs|cjs|py|go|rs|java|kt|kts|cpp|cc|cxx|c|h|hpp|json|jsonc|yml|yaml|xml|md|sql|sh|bash|ps1|psm1|html|htm|css|scss|sass|less|vue|svelte|rb|php|swift|dart|toml|ini|cfg|conf|props|targets|gradle|lock)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PathLike = new(
        @"(?:^|[\s`""'(])(?:src|tests?|app|lib|packages?|scripts?|components?|modules?|docs?)[/\\][\w./\\-]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A bare call such as RetryAsync( — no space before the paren, so ordinary prose with a
    // parenthetical does not count.
    private static readonly Regex CallLike = new(@"[A-Za-z_]\w*\(", RegexOptions.Compiled);

    public static bool LooksLikeCodingInstruction(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim();
        if (value.Contains('`')) return true;
        if (CodeFile.IsMatch(value)) return true;
        if (PathLike.IsMatch(value)) return true;
        if (CallLike.IsMatch(value)) return true;
        if (EnglishSignals.IsMatch(value)) return true;
        foreach (var signal in ChineseSignals)
        {
            if (value.Contains(signal, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}

public enum CodingDispatchChoice
{
    /// <summary>Send the pending message into the running Fairy Code task.</summary>
    Coding,

    /// <summary>Handle it as a normal chat turn; the coding task keeps running.</summary>
    Chat
}

/// <summary>One pending routing question. It is a local UI decision, not an AgentControlCenter interaction.</summary>
public sealed record CodingDispatchQuestion(
    string Text,
    bool FromVoice,
    string TaskId,
    string TaskTitle,
    bool SuggestCoding);

public sealed record CodingDispatchResolution(CodingDispatchQuestion Question, CodingDispatchChoice Choice);

/// <summary>
/// The state machine behind Q15: while a chat-dispatched coding task runs, the next message is
/// held just long enough to ask whether it belongs to Fairy Code or to a new conversation.
///
/// Kept UI-free and synchronous so the "never lose the message" paths (task ends before the
/// user chooses; follow-up send fails) can be tested without a window or an engine.
/// </summary>
public sealed class CodingDispatchGate
{
    public CodingDispatchQuestion? Pending { get; private set; }

    public bool IsAwaiting => Pending is not null;

    public bool IsAwaitingFor(string taskId) =>
        Pending is not null && string.Equals(Pending.TaskId, taskId, StringComparison.Ordinal);

    public CodingDispatchQuestion Ask(string text, bool fromVoice, string taskId, string taskTitle)
    {
        if (Pending is not null)
            throw new InvalidOperationException("已经有一条消息在等用户选择去向。");
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        Pending = new CodingDispatchQuestion(
            text.Trim(),
            fromVoice,
            taskId,
            string.IsNullOrWhiteSpace(taskTitle) ? "Fairy Code" : taskTitle.Trim(),
            CodingFollowUpHeuristic.LooksLikeCodingInstruction(text));
        return Pending;
    }

    /// <summary>Takes the pending question and clears it, so a double-click can never route twice.</summary>
    public CodingDispatchResolution? Resolve(CodingDispatchChoice choice)
    {
        var pending = Pending;
        if (pending is null) return null;
        Pending = null;
        return new CodingDispatchResolution(pending, choice);
    }

    /// <summary>Withdraws the pending question; returns it so the caller can put the text back in the input.</summary>
    public CodingDispatchQuestion? Cancel()
    {
        var pending = Pending;
        Pending = null;
        return pending;
    }
}
