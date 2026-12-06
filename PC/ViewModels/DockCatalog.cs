namespace MyAiAssistant.ViewModels;

public enum DockAction
{
    ControlCenter = 0,
    Chat,
    Terminal,
    FairyCode,
    ModelLibrary,
    Settings
}

/// <summary>
/// One desktop-dock entry. <see cref="IconData"/> is a stroked vector path on a 24x24 grid rather
/// than a glyph or an emoji, so the rail stays line-art and matches any DPI.
///
/// 这一组图标只有一个分量：描边。旧版本另外带一份 <c>AccentData</c> 去填「点、滑块、光标块」，
/// 结果在停靠条里出现了实心方块和实心六边形，和同一排的线稿像两套图标——DESIGN.md 第 4 节
/// 第 13 条要的是单色线性图标，所以填充层已经删掉，圆点也改成 1.5px 的圆头短划。
/// </summary>
public sealed record DockEntry(
    DockAction Action,
    string Title,
    string IconKey,
    string IconData,
    bool IsEnabled,
    string? UnavailableReason);

public static class DockCatalog
{
    public static IReadOnlyList<DockEntry> Entries { get; } =
    [
        // 控制中心：仪表盘 —— 表盘弧线 + 指针 + 轴心点。
        new(DockAction.ControlCenter, "控制中心", "control-center",
            "M4 17a8 8 0 0 1 16 0 " +
            "M12 17l3.2-5.2 " +
            "M10.9 17a1.1 1.1 0 1 0 2.2 0a1.1 1.1 0 1 0-2.2 0",
            true, null),

        // 聊天：气泡轮廓 + 三个圆点（圆头短划，不填实心）。
        new(DockAction.Chat, "聊天", "chat",
            "M5 4.5h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-8l-4.5 4v-4H5a2 2 0 0 1-2-2v-8a2 2 0 0 1 2-2z " +
            "M8 10.5h.01 M12 10.5h.01 M16 10.5h.01",
            true, null),

        // 终端：尖括号 + 下划线。Fairy Code 本身就是终端（见下面那条），
        // 再单开一个「终端」唯一剩下的含义是任意 shell 执行——那会绕过审批门，
        // 所以这里明确说"不提供"，而不是含糊地写"计划中"。
        new(DockAction.Terminal, "终端", "terminal",
            "M4 7.5l4.5 4.5L4 16.5 M11.5 17H20",
            false, "暂不提供 · Fairy Code 已内置终端"),

        // Fairy Code：代码括号 + 斜杠。
        new(DockAction.FairyCode, "Fairy Code", "fairy-code",
            "M9 6L4 12l5 6 M15 6l5 6-5 6 M13.5 4.5l-3 15",
            true, null),

        // 模型库：立方体。
        new(DockAction.ModelLibrary, "模型库", "model-library",
            "M12 2.5L20.5 7.25V16.75L12 21.5L3.5 16.75V7.25z " +
            "M3.5 7.25L12 12l8.5-4.75 M12 12v9.5",
            true, null),

        // 设置：三条滑轨 + 三个圆头旋钮。
        new(DockAction.Settings, "设置", "settings",
            "M4 7h3 M7 7a2 2 0 1 0 4 0a2 2 0 1 0-4 0 M11 7h9 " +
            "M4 12h9 M13 12a2 2 0 1 0 4 0a2 2 0 1 0-4 0 M17 12h3 " +
            "M4 17h2 M6 17a2 2 0 1 0 4 0a2 2 0 1 0-4 0 M10 17h10",
            false, "请在控制中心内修改设置")
    ];

    public static DockEntry Find(DockAction action) => Entries.First(e => e.Action == action);
}
