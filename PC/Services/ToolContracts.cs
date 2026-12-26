using System.Text.Json;
using System.Text.Json.Nodes;
using MyAiAssistant.Services.Permissions;

namespace MyAiAssistant.Services;

/// <summary>
/// The tool contract the agent sees. Deliberately dependency-free: the registry, the schemas it
/// serialises and the MCP adapter can all be exercised without dragging in the concrete tools.
/// </summary>
public interface ITool
{
    string Name { get; }
    string Description { get; }
    List<ToolParameter> Parameters { get; }
    Task<string> ExecuteAsync(JsonObject args);

    /// <summary>
    /// True only for tools whose <see cref="ExecuteAsync"/> already routes through
    /// <see cref="ApprovalGate"/> (the screen tools through ScreenActionRunner, MCP through
    /// McpToolBackend). The registry skips its own gate for those so one action is not approved
    /// twice; everything else, including new and unclassified tools, passes the registry gate.
    /// </summary>
    bool SelfGated => false;
}

public class ToolParameter
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "string";
    public string Description { get; set; } = "";
    public bool Required { get; set; } = true;
}

public class ToolRegistry
{
    private readonly Dictionary<string, ITool> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<ApprovalGate>? _gate;

    /// <summary>
    /// <paramref name="gate"/> is resolved at call time because the registry is created before the
    /// DI container exists. Every non-self-gated tool call goes through it: low-risk calls are
    /// allowed by rule and still audited, risky calls wait for the user, and a missing gate or
    /// approval surface fails closed instead of running the tool.
    /// </summary>
    public ToolRegistry(Func<ApprovalGate>? gate = null) => _gate = gate;

    public void Register(ITool tool) => _tools[tool.Name] = tool;

    /// <summary>Takes a tool back out. Used when an optional backend is stopped, so a dead server
    /// cannot keep advertising functions the agent would then fail to call.</summary>
    public bool Unregister(string name) => _tools.Remove(name);
    public ITool? GetTool(string name) => _tools.TryGetValue(name, out var t) ? t : null;
    public IReadOnlyCollection<ITool> GetAll() => _tools.Values;

    public string GetToolsJson()
    {
        var tools = _tools.Values.Select(tool => new
        {
            type = "function",
            function = new
            {
                name = tool.Name,
                description = tool.Description,
                parameters = new
                {
                    type = "object",
                    properties = tool.Parameters.ToDictionary(p => p.Name, p => new { type = p.Type, description = p.Description }),
                    required = tool.Parameters.Where(p => p.Required).Select(p => p.Name).ToList()
                }
            }
        });
        return JsonSerializer.Serialize(tools);
    }

    public async Task<string> ExecuteToolCallAsync(
        string functionName, string argumentsJson, CancellationToken cancellationToken = default)
    {
        var tool = GetTool(functionName);
        if (tool == null) return $"Error: unknown function '{functionName}'";

        JsonObject args;
        try
        {
            args = JsonSerializer.Deserialize<JsonObject>(argumentsJson) ?? new();
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }

        if (!tool.SelfGated)
        {
            var risk = ToolRisk.Describe(functionName, args);
            var request = new ActionRequest(
                $"tool.{functionName}", risk.Category, risk.Summary, risk.Target);

            if (_gate is null)
            {
                // Only a rule-allowed low-risk call may run without a gate. A risky or
                // unclassified tool must not become runnable just because a caller forgot one.
                if (risk.Category != RiskCategory.None)
                    return $"未执行：没有可用的审批门（{risk.Summary}）。";
            }
            else
            {
                ApprovalResult approval;
                try
                {
                    approval = await _gate().AuthorizeAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    return $"未执行：审批门不可用（{ex.GetType().Name}）。";
                }

                if (!approval.IsAllowed)
                    return $"未执行：{approval.Reason}";
            }
        }

        try
        {
            return await tool.ExecuteAsync(args);
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }
}

/// <summary>What the registry knows about one tool call before it runs.</summary>
public sealed record ToolRiskDecision(RiskCategory Category, string Summary, string? Target);

/// <summary>
/// Risk classification for every built-in tool the model can call from the main chat. This is a
/// closed, code-level list, not model output: low-risk tools are named explicitly, and anything
/// not on the list is treated as unclassified and therefore requires approval. That default is
/// deliberate — a newly registered tool must not inherit a silent allow.
/// </summary>
public static class ToolRisk
{
    private static readonly HashSet<string> LowRisk = new(StringComparer.OrdinalIgnoreCase)
    {
        "get_current_time",
        "calculate",
        "get_system_info",
        "create_note",
        "search_notes",
        "list_notes",
        "set_reminder",
        "list_reminders",
        "list_shortcuts",
        "create_shortcut",
        "list_skills",
        "get_token_usage",
        "set_token_limit",
        "get_office_info",
        "fairy_code_status"
    };

    public static ToolRiskDecision Describe(string toolName, JsonObject? args = null)
    {
        args ??= new();
        var name = (toolName ?? string.Empty).Trim();
        var lowered = name.ToLowerInvariant();

        if (LowRisk.Contains(lowered))
            return new(RiskCategory.None, LowRiskSummary(lowered), null);

        return lowered switch
        {
            "delete_note" => new(
                RiskCategory.DeleteOrOverwriteData,
                "删除一条笔记",
                Prefixed("note", Text(args, "id"))),
            "cancel_reminder" => new(
                RiskCategory.DeleteOrOverwriteData,
                "取消一条提醒",
                Prefixed("reminder", Text(args, "id"))),
            "take_screenshot" => new(
                RiskCategory.ExternalTransfer,
                "截取当前屏幕并交给视觉服务分析（可能发送到已配置的视觉模型）",
                null),
            "clipboard_copy" => new(
                RiskCategory.ExternalTransfer,
                ClipboardSummary(args),
                null),
            "translate" => new(
                RiskCategory.ExternalTransfer,
                "调用翻译服务（待翻译文本不写入审计）",
                null),
            "web_search" => new(
                RiskCategory.ExternalTransfer,
                "联网搜索（查询词发送给搜索服务）",
                null),
            "run_skill" => new(
                RiskCategory.InstallOrRunUnverifiedCode,
                "运行本地技能（技能提示词可引导后续工具调用）",
                Prefixed("skill", Text(args, "skill"))),
            "fairy_code" => new(
                RiskCategory.InstallOrRunUnverifiedCode,
                "启动 Fairy Code 编码任务（工作区写入与命令仍需逐次批准）",
                null),
            "open_office_document" => new(
                RiskCategory.InstallOrRunUnverifiedCode,
                "用 Office 打开文档并导入知识库（文档可能包含宏）",
                Clip(Text(args, "file_path"))),
            "convert_image_to_3d" => new(
                RiskCategory.InstallOrRunUnverifiedCode,
                "运行 Blender 将图片转换为 3D 模型",
                Clip(Text(args, "image_path"))),
            "open_application" => new(
                RiskCategory.InstallOrRunUnverifiedCode,
                "打开应用或文件",
                Clip(Text(args, "name"))),
            _ => new(
                RiskCategory.UnclassifiedTool,
                $"调用未分类工具 {name}（按未知风险处理）",
                null)
        };
    }

    private static string LowRiskSummary(string name) => name switch
    {
        "get_current_time" => "读取当前日期与时间",
        "calculate" => "计算数学表达式",
        "get_system_info" => "读取基本系统信息",
        "create_note" => "新建一条本地笔记",
        "search_notes" => "搜索本地笔记",
        "list_notes" => "列出本地笔记",
        "set_reminder" => "设置一条提醒",
        "list_reminders" => "列出提醒",
        "list_shortcuts" => "列出快捷指令",
        "create_shortcut" => "新建一条快捷指令",
        "list_skills" => "列出本地技能",
        "get_token_usage" => "读取令牌用量",
        "set_token_limit" => "设置令牌限额",
        "get_office_info" => "读取 Office 安装信息",
        "fairy_code_status" => "查询 Fairy Code 任务状态",
        _ => $"调用低风险工具 {name}"
    };

    private static string ClipboardSummary(JsonObject args)
    {
        var length = Text(args, "text").Length;
        return $"写入系统剪贴板（{length} 个字符，其他应用可读取）";
    }

    private static string Text(JsonObject args, string key)
    {
        try
        {
            return args[key]?.GetValue<string>() ?? string.Empty;
        }
        catch (Exception)
        {
            // A non-string argument is not worth failing the policy decision over; it is simply
            // not included in the summary/target.
            return string.Empty;
        }
    }

    private static string? Prefixed(string prefix, string value)
        => string.IsNullOrWhiteSpace(value) ? null : $"{prefix}:{Clip(value)}";

    /// <summary>Targets are shown to the user and written to audit; keep them short and content-free.</summary>
    private static string? Clip(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        return trimmed.Length <= 160 ? trimmed : trimmed[..160] + "…";
    }
}
