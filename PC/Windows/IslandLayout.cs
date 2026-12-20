namespace MyAiAssistant.Windows;

/// <summary>药丸窗口的三种形态。药丸与面板是同一个窗口的两个状态（决策 Q10），全屏是面板向下拉满后的第三个。</summary>
public enum IslandState
{
    Compact,
    Panel,
    Fullscreen
}

/// <summary>
/// 一帧的几何：窗口矩形、玻璃边框矩形（用窗口内边距表示）、内容列宽与圆角、全屏遮罩浓度。
/// 全部是屏幕 DIP；边框在窗口里水平居中、贴顶，所以边框左边 = 窗口左边 + (窗口宽 - 边框宽) / 2。
/// </summary>
public readonly record struct IslandFrame(
    double WindowLeft,
    double WindowTop,
    double WindowWidth,
    double WindowHeight,
    double BorderWidth,
    double BorderHeight,
    double MarginLeft,
    double MarginTop,
    double MarginRight,
    double MarginBottom,
    double ContentWidth,
    double ContentMarginTop,
    double ContentMarginBottom,
    double CornerRadius,
    double ScrimOpacity)
{
    public double BorderLeft => WindowLeft + MarginLeft + (WindowWidth - MarginLeft - MarginRight - BorderWidth) / 2;
    public double BorderTop => WindowTop + MarginTop;
    public double BorderRight => BorderLeft + BorderWidth;
    public double BorderBottom => BorderTop + BorderHeight;

    /// <summary>内容列在边框里水平居中，和边框同宽时贴边。</summary>
    public double ContentLeft => BorderLeft + (BorderWidth - ContentWidth) / 2;
}

/// <summary>
/// 药丸、面板、全屏三态的几何。把所有位置算在一处，是为了让「拉下去」的每一帧、动画的起止帧
/// 与静止态用同一个公式；否则窗口和边框各算各的，拖动时迟早会错位或露出空白。
/// </summary>
public static class IslandLayout
{
    // 投影留边：窗口 = 玻璃边框 + 这些留边。边框的 Margin 就是它们。
    public const double ShadowMarginX = 12;
    public const double ShadowMarginTop = 8;
    public const double ShadowMarginBottom = 18;

    public const double CompactBorderHeight = 38;
    public const double CompactCornerRadius = 18;
    public const double ExpandedBorderWidth = 440;
    public const double ExpandedBorderHeightWithInput = 302;
    public const double ExpandedBorderHeightWithoutInput = 268;
    public const double PanelCornerRadius = 16;

    public const double PanelContentInsetX = 14;
    public const double PanelContentInsetTop = 10;
    public const double PanelContentInsetBottom = 12;

    // 全屏时内容收成一列：屏幕再宽，正文也不铺满一行。两侧各留 32，上下各留 24。
    public const double FullscreenContentInsetX = 32;
    public const double FullscreenContentInsetTop = 24;
    public const double FullscreenContentInsetBottom = 24;
    public const double FullscreenContentMaxWidth = 760;
    public const double FullscreenScrimOpacity = 0.94;

    // 审批块区：面板最多长到离屏幕底 70 的位置；审批区最多 380 高（两个完整审批块），超出在块内滚动。
    public const double ApprovalCapInPanel = 380;
    public const double ApprovalCapInFullscreen = 380;
    public const double ApprovalRowMargin = 6; // 审批区上下留白（上 4 + 下 2）
    public const double PanelBottomGap = 70;

    /// <summary>收起的药丸：宽度贴合内容（Q9），水平居中，窗口多出投影留边。</summary>
    public static IslandFrame ForCompact(double screenWidth, double borderWidth)
    {
        var windowWidth = borderWidth + ShadowMarginX * 2;
        var windowHeight = CompactBorderHeight + ShadowMarginTop + ShadowMarginBottom;
        return new IslandFrame(
            WindowLeft: (screenWidth - windowWidth) / 2,
            WindowTop: 0,
            WindowWidth: windowWidth,
            WindowHeight: windowHeight,
            BorderWidth: borderWidth,
            BorderHeight: CompactBorderHeight,
            MarginLeft: ShadowMarginX,
            MarginTop: ShadowMarginTop,
            MarginRight: ShadowMarginX,
            MarginBottom: ShadowMarginBottom,
            ContentWidth: 0,
            ContentMarginTop: 0,
            ContentMarginBottom: 0,
            CornerRadius: CompactCornerRadius,
            ScrimOpacity: 0);
    }

    /// <summary>展开的面板：宽 440，高由对话记录与审批块一起决定。</summary>
    public static IslandFrame ForPanel(double screenWidth, double borderHeight)
    {
        var windowWidth = ExpandedBorderWidth + ShadowMarginX * 2;
        var windowHeight = borderHeight + ShadowMarginTop + ShadowMarginBottom;
        return new IslandFrame(
            WindowLeft: (screenWidth - windowWidth) / 2,
            WindowTop: 0,
            WindowWidth: windowWidth,
            WindowHeight: windowHeight,
            BorderWidth: ExpandedBorderWidth,
            BorderHeight: borderHeight,
            MarginLeft: ShadowMarginX,
            MarginTop: ShadowMarginTop,
            MarginRight: ShadowMarginX,
            MarginBottom: ShadowMarginBottom,
            ContentWidth: Math.Min(FullscreenContentMaxWidth, ExpandedBorderWidth - PanelContentInsetX * 2),
            ContentMarginTop: PanelContentInsetTop,
            ContentMarginBottom: PanelContentInsetBottom,
            CornerRadius: PanelCornerRadius,
            ScrimOpacity: 0);
    }

    /// <summary>全屏：铺满整个主屏，边到边、圆角归零，垫一层高浓度纸墨遮罩保证长文可读。</summary>
    public static IslandFrame ForFullscreen(double screenWidth, double screenHeight)
    {
        return new IslandFrame(
            WindowLeft: 0,
            WindowTop: 0,
            WindowWidth: screenWidth,
            WindowHeight: screenHeight,
            BorderWidth: screenWidth,
            BorderHeight: screenHeight,
            MarginLeft: 0,
            MarginTop: 0,
            MarginRight: 0,
            MarginBottom: 0,
            ContentWidth: Math.Min(FullscreenContentMaxWidth, Math.Max(0, screenWidth - FullscreenContentInsetX * 2)),
            ContentMarginTop: FullscreenContentInsetTop,
            ContentMarginBottom: FullscreenContentInsetBottom,
            CornerRadius: 0,
            ScrimOpacity: FullscreenScrimOpacity);
    }

    /// <summary>拖动时一帧一帧地插值。窗口和边框一起插，边框的屏幕位置因此始终居中且不跳。</summary>
    public static IslandFrame Lerp(IslandFrame from, IslandFrame to, double progress)
    {
        var t = Math.Clamp(progress, 0, 1);
        return new IslandFrame(
            Lerp(from.WindowLeft, to.WindowLeft, t),
            Lerp(from.WindowTop, to.WindowTop, t),
            Lerp(from.WindowWidth, to.WindowWidth, t),
            Lerp(from.WindowHeight, to.WindowHeight, t),
            Lerp(from.BorderWidth, to.BorderWidth, t),
            Lerp(from.BorderHeight, to.BorderHeight, t),
            Lerp(from.MarginLeft, to.MarginLeft, t),
            Lerp(from.MarginTop, to.MarginTop, t),
            Lerp(from.MarginRight, to.MarginRight, t),
            Lerp(from.MarginBottom, to.MarginBottom, t),
            Lerp(from.ContentWidth, to.ContentWidth, t),
            Lerp(from.ContentMarginTop, to.ContentMarginTop, t),
            Lerp(from.ContentMarginBottom, to.ContentMarginBottom, t),
            Lerp(from.CornerRadius, to.CornerRadius, t),
            Lerp(from.ScrimOpacity, to.ScrimOpacity, t));
    }

    /// <summary>面板高 = 基础高（有/无输入行）+ 审批区高度。</summary>
    public static double PanelBorderHeight(bool showInput, double approvalRowHeight) =>
        (showInput ? ExpandedBorderHeightWithInput : ExpandedBorderHeightWithoutInput) + Math.Max(0, approvalRowHeight);

    /// <summary>审批区在面板里最多能长多高：既不挤掉内容，也不让边框越过屏幕底部。</summary>
    public static double PanelApprovalCap(double baseBorderHeight, double screenHeight) =>
        Math.Max(0, Math.Min(
            ApprovalCapInPanel,
            screenHeight - PanelBottomGap - baseBorderHeight - ApprovalRowMargin));

    /// <summary>全屏时审批区上限，给对话记录留出至少能读几行的空间。</summary>
    public static double FullscreenApprovalCap(double screenHeight) =>
        Math.Max(0, Math.Min(ApprovalCapInFullscreen, screenHeight - 278));

    /// <summary>
    /// 审批区实际占的行高：内容高度与上限取小，再加 6 的上下留白。
    /// 上限为 0 时不再占位，避免在极矮的屏幕上把面板顶出屏幕。
    /// </summary>
    public static double ApprovalRowHeight(double hostDesiredHeight, double cap)
    {
        if (hostDesiredHeight <= 0 || cap <= 0) return 0;
        return Math.Min(hostDesiredHeight, cap) + ApprovalRowMargin;
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}

/// <summary>
/// 拖动手势的判定：向下拉多少开始长成全屏，向上拉多少松手隐藏。
/// 阈值写成纯函数，测试和窗口共用同一套数字，不在事件处理里另写一份。
/// </summary>
public static class IslandMotion
{
    public const double DragDeadZone = 6;          // 手抖不算拖动
    public const double FullscreenPullDistance = 200; // 拉满全屏的参考行程
    public const double HidePullDistance = 120;      // 上拉隐藏的参考行程
    public const double FullscreenCommitRatio = 0.5;
    public const double HideCommitRatio = 0.5;
    public const double DismissTranslateFactor = 1.2;
    public const double DismissMaxTranslateRatio = 0.8;
    public const double DismissFade = 0.7;

    // 顶栏贴着屏幕顶，向上能走的像素本来就不多；把整条顶栏拉到屏幕顶边再松手，
    // 也算一次明确的「拉走」意图——否则从顶栏向上拉永远够不到 66 DIP 的阈值。
    public const double TopEdgeCommitDistance = 16;
    public const double TopEdgeSlop = 4;

    /// <summary>向下拖动距离 → 0..1 的全屏进度（106 DIP 过线）。</summary>
    public static double FullscreenProgress(double dragDownPixels) =>
        Clamp01((Math.Max(0, dragDownPixels) - DragDeadZone) / FullscreenPullDistance);

    /// <summary>向上拖动距离 → 0..1 的隐藏进度（66 DIP 过线）。</summary>
    public static double HideProgress(double dragUpPixels) =>
        Clamp01((Math.Max(0, dragUpPixels) - DragDeadZone) / HidePullDistance);

    public static bool Commits(double progress, double commitRatio) => progress >= commitRatio;

    /// <summary>
    /// 顶栏向上拉的补充判定：向上至少拉了 16 DIP，且指针已到窗口顶边（窗口贴屏幕顶，
    /// 也就是屏幕顶边）。底部把手仍走原来的半程阈值。
    /// </summary>
    public static bool CommitsHideFromEdge(double dragUpPixels, double endWindowY) =>
        dragUpPixels >= TopEdgeCommitDistance && endWindowY <= TopEdgeSlop;

    /// <summary>隐藏预览时边框跟着手往上走的距离：有阻尼，且不越过边框的 80%。</summary>
    public static double DismissTranslate(double dragUpPixels, double borderHeight) =>
        -Math.Min(Math.Max(0, dragUpPixels) * DismissTranslateFactor, Math.Max(0, borderHeight) * DismissMaxTranslateRatio);

    /// <summary>隐藏预览的透明度：过线时约 0.65，继续拉最多到 0.3，松手再滑出。</summary>
    public static double DismissOpacity(double dragUpPixels) =>
        1 - DismissFade * HideProgress(dragUpPixels);

    private static double Clamp01(double value) => Math.Clamp(value, 0, 1);
}

/// <summary>药丸和顶栏上的待办文字：没有待办时用调用方给的基础标签，有待办时按类型说人话。</summary>
public static class IslandPendingText
{
    /// <param name="choices">本地派发选择的数量（Q15）。0 表示只有审批/提问。</param>
    public static string PillLabel(int approvals, int questions, int choices = 0)
    {
        var total = approvals + questions + choices;
        if (choices > 0)
        {
            if (approvals == 0 && questions == 0) return choices == 1 ? "待选择" : $"待选择 {choices}";
            return $"待处理 {total}";
        }

        if (approvals > 0 && questions > 0) return $"待处理 {total}";
        if (approvals > 0) return $"待确认 {approvals}";
        if (questions > 0) return $"待回答 {questions}";
        return "仙灵";
    }

    public static string StatusLabel(int approvals, int questions, int choices = 0)
    {
        if (choices > 0)
        {
            if (approvals == 0 && questions == 0) return "等待你选择";
            return "等待你处理";
        }

        if (approvals > 0 && questions > 0) return "等待你处理";
        if (approvals > 0) return "等待你确认";
        if (questions > 0) return "等待你回答";
        return "仙灵";
    }
}

/// <summary>审批块里的一行按 diff 的读法分色：+ 成功、- 警示、@@ 强调、其余正文。</summary>
public enum IslandPromptLineKind
{
    Normal,
    Add,
    Remove,
    Hunk
}

public static class IslandPrompt
{
    public static IslandPromptLineKind Classify(string line)
    {
        if (line.StartsWith("@@", StringComparison.Ordinal)) return IslandPromptLineKind.Hunk;
        if (line.StartsWith('+')) return IslandPromptLineKind.Add;
        if (line.StartsWith('-')) return IslandPromptLineKind.Remove;
        return IslandPromptLineKind.Normal;
    }
}
