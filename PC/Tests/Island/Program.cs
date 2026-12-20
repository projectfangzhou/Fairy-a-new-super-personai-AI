// 第四步的纯几何与手势判定：不动真实窗口，只验证「药丸 → 面板 → 全屏」的每一帧、
// 拖动阈值、审批区高度与待办文案。真实窗口的观感与答题另由界面验收脚本覆盖。
using System.Text;
using MyAiAssistant.Services;
using MyAiAssistant.Windows;

Console.OutputEncoding = Encoding.UTF8;
var checks = 0;
var failed = 0;

void Check(string name, bool ok, string detail = "")
{
    checks++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
    if (!ok) failed++;
}

bool Near(double a, double b, double tolerance = 0.001) => Math.Abs(a - b) <= tolerance;

Console.WriteLine("=== 收起态：药丸 ===");
{
    var frame = IslandLayout.ForCompact(1920, 70);
    Check("药丸窗口 = 边框 70 + 两侧投影 12", Near(frame.WindowWidth, 94) && Near(frame.WindowHeight, 64));
    Check("药丸窗口水平居中、贴顶", Near(frame.WindowLeft, 913) && Near(frame.WindowTop, 0));
    Check("药丸边框屏幕位置 (925, 8)，尺寸 70×38",
        Near(frame.BorderLeft, 925) && Near(frame.BorderTop, 8) && Near(frame.BorderWidth, 70) && Near(frame.BorderHeight, 38));
    Check("药丸圆角 18、无全屏遮罩", Near(frame.CornerRadius, 18) && Near(frame.ScrimOpacity, 0));
    Check("药丸左右投影与底部投影分别是 12 / 18",
        Near(frame.BorderLeft - frame.WindowLeft, 12) && Near(frame.WindowHeight - frame.BorderBottom, 18));

    var wide = IslandLayout.ForCompact(1920, 110);
    Check("标签变长时宽度贴合内容且中心不变",
        Near(wide.BorderWidth, 110) && Near(wide.WindowLeft + wide.WindowWidth / 2, 960));
}

Console.WriteLine();
Console.WriteLine("=== 展开态：面板 ===");
{
    var frame = IslandLayout.ForPanel(1920, 302);
    Check("面板窗口 464×328、居中、贴顶", Near(frame.WindowWidth, 464) && Near(frame.WindowHeight, 328) && Near(frame.WindowLeft, 728) && Near(frame.WindowTop, 0));
    Check("面板边框 440×302，位于 (740, 8)", Near(frame.BorderWidth, 440) && Near(frame.BorderHeight, 302) && Near(frame.BorderLeft, 740) && Near(frame.BorderTop, 8));
    Check("面板内容列宽 412，左右各缩进 14", Near(frame.ContentWidth, 412) && Near(frame.ContentLeft - frame.BorderLeft, 14));
    Check("面板内容上 10 / 下 12", Near(frame.ContentMarginTop, 10) && Near(frame.ContentMarginBottom, 12));
    Check("面板圆角 16、无全屏遮罩", Near(frame.CornerRadius, 16) && Near(frame.ScrimOpacity, 0));

    var tall = IslandLayout.ForPanel(1920, 408);
    Check("审批区撑高面板高度、不改变宽度和顶边", Near(tall.BorderHeight, 408) && Near(tall.BorderTop, 8) && Near(tall.BorderWidth, 440));
    Check("面板变高时窗口跟着变高", Near(tall.WindowHeight, 408 + 26) && Near(tall.WindowTop, 0));
}

Console.WriteLine();
Console.WriteLine("=== 全屏态 ===");
{
    var full = IslandLayout.ForFullscreen(1920, 1080);
    Check("全屏窗口铺满整屏，边到边", Near(full.WindowLeft, 0) && Near(full.WindowTop, 0) && Near(full.WindowWidth, 1920) && Near(full.WindowHeight, 1080));
    Check("全屏边框与窗口同大、无投影留边", Near(full.BorderLeft, 0) && Near(full.BorderTop, 0) && Near(full.BorderWidth, 1920) && Near(full.BorderHeight, 1080) && Near(full.MarginLeft, 0) && Near(full.MarginTop, 0));
    Check("全屏内容列收窄到 760 并居中", Near(full.ContentWidth, 760) && Near(full.ContentLeft, 580));
    Check("全屏内容上下各 24", Near(full.ContentMarginTop, 24) && Near(full.ContentMarginBottom, 24));
    Check("全屏圆角归零、遮罩 0.94", Near(full.CornerRadius, 0) && Near(full.ScrimOpacity, 0.94));

    var small = IslandLayout.ForFullscreen(800, 600);
    Check("窄屏上内容列缩到屏幕内（800-64=736）", Near(small.ContentWidth, 736) && Near(small.ContentLeft, 32));
    var tiny = IslandLayout.ForFullscreen(40, 300);
    Check("极窄屏上内容列宽不出现负数", Near(tiny.ContentWidth, 0));
}

Console.WriteLine();
Console.WriteLine("=== 拖动插值：每一帧都居中、贴顶 ===");
{
    var panel = IslandLayout.ForPanel(1920, 302);
    var full = IslandLayout.ForFullscreen(1920, 1080);

    Check("进度 0 就是面板", Same(IslandLayout.Lerp(panel, full, 0), panel));
    Check("进度 1 就是全屏", Same(IslandLayout.Lerp(panel, full, 1), full));

    foreach (var t in new[] { 0.25, 0.5, 0.75 })
    {
        var frame = IslandLayout.Lerp(panel, full, t);
        Check($"进度 {t:0.00}：边框中心仍在屏幕中线",
            Near((frame.BorderLeft + frame.BorderRight) / 2, 960, 0.01),
            $"center={(frame.BorderLeft + frame.BorderRight) / 2:0.00}");
        Check($"进度 {t:0.00}：内容列中心仍在屏幕中线",
            Near((frame.ContentLeft + frame.ContentLeft + frame.ContentWidth) / 2, 960, 0.01));
        Check($"进度 {t:0.00}：窗口贴顶、边框顶 = 8×(1-t)",
            Near(frame.WindowTop, 0) && Near(frame.BorderTop, 8 * (1 - t), 0.01),
            $"top={frame.BorderTop:0.00}");
        Check($"进度 {t:0.00}：窗口仍包住边框（左右各 12×(1-t)）",
            Near(frame.WindowLeft, frame.BorderLeft - 12 * (1 - t), 0.01) &&
            Near(frame.WindowWidth, frame.BorderWidth + 24 * (1 - t), 0.01));
    }

    var mid = IslandLayout.Lerp(panel, full, 0.5);
    Check("中点边框宽高是两端平均", Near(mid.BorderWidth, 1180) && Near(mid.BorderHeight, 691));
    Check("中点内容列宽是两端平均", Near(mid.ContentWidth, 586));
    Check("中点遮罩是 0.47", Near(mid.ScrimOpacity, 0.47));
    Check("进度超出范围会被夹住", Same(IslandLayout.Lerp(panel, full, -3), panel) && Same(IslandLayout.Lerp(panel, full, 9), full));
}

Console.WriteLine();
Console.WriteLine("=== 拖动阈值 ===");
{
    Check("向下 6px 内不算拖动（死区）", Near(IslandMotion.FullscreenProgress(0), 0) && Near(IslandMotion.FullscreenProgress(6), 0));
    Check("向下 106px 到一半（200px 参考行程）", Near(IslandMotion.FullscreenProgress(106), 0.5));
    Check("向下 206px 拉满、再拉仍为 1", Near(IslandMotion.FullscreenProgress(206), 1) && Near(IslandMotion.FullscreenProgress(900), 1));
    Check("向下 106px 过线，100px 不过线",
        IslandMotion.Commits(IslandMotion.FullscreenProgress(106), IslandMotion.FullscreenCommitRatio) &&
        !IslandMotion.Commits(IslandMotion.FullscreenProgress(100), IslandMotion.FullscreenCommitRatio));

    Check("向上 6px 内不算拖动（死区）", Near(IslandMotion.HideProgress(0), 0) && Near(IslandMotion.HideProgress(6), 0));
    Check("向上 66px 到一半（120px 参考行程）", Near(IslandMotion.HideProgress(66), 0.5));
    Check("向上 126px 拉满、再拉仍为 1", Near(IslandMotion.HideProgress(126), 1) && Near(IslandMotion.HideProgress(900), 1));
    Check("向上 66px 过线，60px 不过线",
        IslandMotion.Commits(IslandMotion.HideProgress(66), IslandMotion.HideCommitRatio) &&
        !IslandMotion.Commits(IslandMotion.HideProgress(60), IslandMotion.HideCommitRatio));
    Check("顶栏拉到屏幕顶边也算隐藏（拉 24、指针到 y=2）", IslandMotion.CommitsHideFromEdge(24, 2));
    Check("拉得不够或没到顶边不算隐藏",
        !IslandMotion.CommitsHideFromEdge(10, 2) && !IslandMotion.CommitsHideFromEdge(30, 8));

    Check("隐藏预览：边框向上跟手且有阻尼", Near(IslandMotion.DismissTranslate(60, 302), -72));
    Check("隐藏预览：边框不会被拖过自身高度的 80%", Near(IslandMotion.DismissTranslate(900, 300), -240));
    Check("隐藏预览：起点全不透明，过线时 0.65，拉满 0.3",
        Near(IslandMotion.DismissOpacity(0), 1) && Near(IslandMotion.DismissOpacity(66), 0.65) && Near(IslandMotion.DismissOpacity(200), 0.3));
}

Console.WriteLine();
Console.WriteLine("=== 审批区高度 ===");
{
    Check("无审批块时面板保持 302 / 268", Near(IslandLayout.PanelBorderHeight(true, 0), 302) && Near(IslandLayout.PanelBorderHeight(false, 0), 268));
    Check("审批区 106 高时面板长到 408", Near(IslandLayout.PanelBorderHeight(true, 106), 408));
    Check("审批区实际行高 = 内容 + 6", Near(IslandLayout.ApprovalRowHeight(100, 380), 106));
    Check("超长审批区在面板里封顶 380（行高 386）", Near(IslandLayout.ApprovalRowHeight(900, 380), 386));
    Check("没有审批内容或上限为 0 时不占行", Near(IslandLayout.ApprovalRowHeight(0, 380), 0) && Near(IslandLayout.ApprovalRowHeight(120, 0), 0));

    Check("1080 高屏幕面板审批区上限 380（两个完整审批块）", Near(IslandLayout.PanelApprovalCap(302, 1080), 380));
    Check("768 高屏幕仍能放下 380", Near(IslandLayout.PanelApprovalCap(302, 768), 380));
    Check("600 高屏幕审批区收到 222，面板不超过屏幕底 70", Near(IslandLayout.PanelApprovalCap(302, 600), 222) && Near(302 + 222 + 6, 530));
    Check("无输入行时上限略高（600 高屏幕为 256）", Near(IslandLayout.PanelApprovalCap(268, 600), 256));
    Check("极矮屏幕审批区上限归零，不占行", Near(IslandLayout.PanelApprovalCap(302, 350), 0));
    Check("全屏审批区上限 380（1080 高）", Near(IslandLayout.FullscreenApprovalCap(1080), 380));
    Check("全屏审批区在 600 高屏幕收到 322，给记录留空间", Near(IslandLayout.FullscreenApprovalCap(600), 322));
}

Console.WriteLine();
Console.WriteLine("=== 待办文案 ===");
{
    Check("无待办：药丸用基础标签「仙灵」", IslandPendingText.PillLabel(0, 0) == "仙灵");
    Check("一个审批：待确认 1", IslandPendingText.PillLabel(1, 0) == "待确认 1");
    Check("两个提问：待回答 2", IslandPendingText.PillLabel(0, 2) == "待回答 2");
    Check("审批与提问并存：待处理 3", IslandPendingText.PillLabel(2, 1) == "待处理 3");
    Check("顶栏状态：等待你确认 / 等待你回答 / 等待你处理",
        IslandPendingText.StatusLabel(1, 0) == "等待你确认" &&
        IslandPendingText.StatusLabel(0, 2) == "等待你回答" &&
        IslandPendingText.StatusLabel(2, 1) == "等待你处理");
    Check("无待办时状态也回落到基础「仙灵」", IslandPendingText.StatusLabel(0, 0) == "仙灵");
    Check("只有派发选择：待选择 / 等待你选择",
        IslandPendingText.PillLabel(0, 0, 1) == "待选择" && IslandPendingText.StatusLabel(0, 0, 1) == "等待你选择");
    Check("派发选择 + 一个审批：待处理 2 / 等待你处理",
        IslandPendingText.PillLabel(1, 0, 1) == "待处理 2" && IslandPendingText.StatusLabel(1, 0, 1) == "等待你处理");
    Check("两个派发选择：待选择 2", IslandPendingText.PillLabel(0, 0, 2) == "待选择 2");
}

Console.WriteLine();
Console.WriteLine("=== 审批 diff 分行 ===");
{
    Check("@@ 是 hunk", IslandPrompt.Classify("@@ -1,3 +1,3 @@") == IslandPromptLineKind.Hunk);
    Check("+ 是新增", IslandPrompt.Classify("+var x = 1;") == IslandPromptLineKind.Add);
    Check("- 是删除", IslandPrompt.Classify("-old") == IslandPromptLineKind.Remove);
    Check("普通行是正文", IslandPrompt.Classify("写入文件 D:\\Dev\\x.txt") == IslandPromptLineKind.Normal);
    Check("空行是正文", IslandPrompt.Classify("") == IslandPromptLineKind.Normal);
    Check("单独的 + / - 也按对应色处理", IslandPrompt.Classify("+") == IslandPromptLineKind.Add && IslandPrompt.Classify("-") == IslandPromptLineKind.Remove);
}

Console.WriteLine();
Console.WriteLine("=== 编码派发不经过屏幕自动化意图 ===");
{
    // 真实端到端里，带「派发任务/创建文件」的编码请求被意图模型判成了 control_screen，随后被
    // 套上电脑操作的系统提示。点名 fairy_code 的消息本地直接走 chat，不再问分类模型。
    Check("点名 fairy_code 的消息直接走 chat", IntentAnalyzer.IsExplicitCodingDispatch("请用 fairy_code 派发这个编码任务"));
    Check("大小写不敏感", IntentAnalyzer.IsExplicitCodingDispatch("Call FAIRY_CODE with the prompt"));
    Check("普通聊天不短路", !IntentAnalyzer.IsExplicitCodingDispatch("今天天气怎么样？"));
    Check("只是泛泛说代码不短路（仍由模型判断）", !IntentAnalyzer.IsExplicitCodingDispatch("帮我改一下这个文件里的代码"));
    Check("空消息不短路", !IntentAnalyzer.IsExplicitCodingDispatch("") && !IntentAnalyzer.IsExplicitCodingDispatch(null));
}

Console.WriteLine();
Console.WriteLine(failed == 0
    ? $"All {checks} island layout checks passed."
    : $"FAILED: {failed} of {checks} island layout checks failed.");
return failed == 0 ? 0 : 1;

static bool Same(IslandFrame a, IslandFrame b) =>
    Math.Abs(a.WindowLeft - b.WindowLeft) < 0.001 &&
    Math.Abs(a.WindowTop - b.WindowTop) < 0.001 &&
    Math.Abs(a.WindowWidth - b.WindowWidth) < 0.001 &&
    Math.Abs(a.WindowHeight - b.WindowHeight) < 0.001 &&
    Math.Abs(a.BorderWidth - b.BorderWidth) < 0.001 &&
    Math.Abs(a.BorderHeight - b.BorderHeight) < 0.001 &&
    Math.Abs(a.MarginLeft - b.MarginLeft) < 0.001 &&
    Math.Abs(a.MarginTop - b.MarginTop) < 0.001 &&
    Math.Abs(a.MarginRight - b.MarginRight) < 0.001 &&
    Math.Abs(a.MarginBottom - b.MarginBottom) < 0.001 &&
    Math.Abs(a.ContentWidth - b.ContentWidth) < 0.001 &&
    Math.Abs(a.ContentMarginTop - b.ContentMarginTop) < 0.001 &&
    Math.Abs(a.ContentMarginBottom - b.ContentMarginBottom) < 0.001 &&
    Math.Abs(a.CornerRadius - b.CornerRadius) < 0.001 &&
    Math.Abs(a.ScrimOpacity - b.ScrimOpacity) < 0.001;
