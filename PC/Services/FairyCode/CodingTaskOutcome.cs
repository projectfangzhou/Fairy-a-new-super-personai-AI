using System.IO;
using System.Text;
using MyAiAssistant.Services.AgentControl;

namespace MyAiAssistant.Services.FairyCode;

/// <summary>
/// What a chat-dispatched Fairy Code task leaves behind when it ends (DESIGN decisions Q16/Q28).
///
/// It is deliberately a display-ready record: the chat surface renders it as one block, and the
/// same text goes into the conversation history so the next chat turn can pick up where the
/// coding task stopped. Changed files are workspace-relative display paths, never absolute
/// machine paths: the block is shown in the conversation and may be exported with it.
/// </summary>
public sealed record CodingTaskOutcome(
    string TaskId,
    string Title,
    string Prompt,
    string Workspace,
    string Engine,
    AgentTaskState State,
    IReadOnlyList<string> ChangedFiles,
    string Summary,
    string? Error,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt)
{
    public bool Succeeded => State == AgentTaskState.Completed;

    public string StateLabel => State switch
    {
        AgentTaskState.Completed => "已完成",
        AgentTaskState.Failed => "失败",
        AgentTaskState.Cancelled => "已停止",
        _ => "已结束"
    };

    /// <summary>One line a chat bubble can actually show.</summary>
    public string ShortSummary => StateLabel + " · " + (ChangedFiles.Count == 0 ? "未改动文件" : $"改动 {ChangedFiles.Count} 个文件");

    /// <summary>
    /// The handoff as plain text for the chat model. The UI has its own richer block; this is
    /// what the next chat turn reads, so it must stand on its own without the visual card.
    /// </summary>
    public string ToChatText()
    {
        var builder = new StringBuilder();
        builder.AppendLine("[Fairy Code 任务结果]");
        builder.AppendLine($"任务：{Title}（{TaskId}）");
        builder.AppendLine($"状态：{StateLabel}");
        builder.AppendLine($"引擎：{Engine}");
        builder.AppendLine($"工作区：{Workspace}");
        if (ChangedFiles.Count == 0)
        {
            builder.AppendLine("改动文件：无");
        }
        else
        {
            builder.AppendLine($"改动文件（{ChangedFiles.Count}）：");
            foreach (var file in ChangedFiles) builder.AppendLine($"- {file}");
        }

        if (!string.IsNullOrWhiteSpace(Error))
            builder.AppendLine($"错误：{Error}");

        if (!string.IsNullOrWhiteSpace(Summary))
        {
            builder.AppendLine("摘要：");
            builder.Append(Summary);
        }
        else if (string.IsNullOrWhiteSpace(Error))
        {
            builder.Append("摘要：（没有更多输出）");
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>
    /// Workspace-relative display path; a write outside the workspace stays absolute because
    /// "outside" is the part the reader needs to notice.
    /// </summary>
    public static string DisplayPath(string path, string workspace)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (string.IsNullOrWhiteSpace(workspace)) return path;
        try
        {
            var relative = Path.GetRelativePath(workspace, path);
            if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
                return path;
            return relative.Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
