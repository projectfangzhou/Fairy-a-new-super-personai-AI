using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Markdig.Wpf;
using MyAiAssistant.Services;
using MyAiAssistant.Services.AgentControl;
using MyAiAssistant.Services.FairyCode;
using MyAiAssistant.Services.Permissions;
using MyAiAssistant.Services.Theme;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace MyAiAssistant.Windows;

/// <summary>状态点的语义色。颜色只表达状态，不做装饰（DESIGN.md 第 1 节）。</summary>
public enum IslandTone
{
    Idle,
    Listening,
    Thinking,
    Alert
}

/// <summary>
/// 桌面聊天的唯一入口：一枚贴在屏幕顶部中央的玻璃药丸，点击或收到内容时向下长成对话面板，
/// 从底部把手下拉可以继续铺满屏幕，往上拉则是隐藏。
///
/// 药丸、面板与全屏是同一个窗口的三个形态（决策 Q10）——不是一个控件长在另一个控件上面，
/// 所以形态之间没有两块玻璃同时出现。状态点着色、宽度贴合内容（Q8/Q9）、240ms 的形变
/// 都按 DESIGN.md 第 5 节的动效取值来。
///
/// 这里只负责「显示什么」：输入、关闭、语音、状态、审批回答都由外面通过事件和公开方法驱动，
/// 它不碰模型、不碰语音服务，也不自己决定对话内容；审批的待决列表也来自
/// <see cref="AgentControlCenter"/>，这里不做第二套队列。
/// </summary>
public partial class DynamicIslandWindow : Window
{
    private const double ClickSlop = 6;
    private const double PillDragExpandThreshold = 28;
    private const double ExpandedBorderWidth = IslandLayout.ExpandedBorderWidth;

    private static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan DismissDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan DismissCancelDuration = TimeSpan.FromMilliseconds(220);

    /// <summary>点了一下收起的药丸。</summary>
    public event Action? PillClicked;

    /// <summary>点了展开面板右上角的收起按钮（全屏时是退出全屏，不会触发这个事件）。</summary>
    public event Action? CloseClicked;

    /// <summary>用户按了发送。文本已经去掉首尾空白，且保证非空。</summary>
    public event Action<string>? MessageSubmitted;

    /// <summary>用户按了语音 / 停止。</summary>
    public event Action? MicClicked;

    /// <summary>药丸自己长成了面板（通知、提醒或审批到来）。外面据此把对话状态同步为「已打开」。</summary>
    public event Action? Expanded;

    /// <summary>用户在审批块里按了允许 / 拒绝。</summary>
    public event Action<string, bool>? ApprovalAnswered;

    /// <summary>用户在提问块里提交了回答。</summary>
    public event Action<string, string>? QuestionAnswered;

    /// <summary>用户把面板向上拉隐藏了。窗口已经藏好，外面只需同步状态与语音。</summary>
    public event Action? HideRequested;

    /// <summary>用户在派发选择块里点了「派给 Fairy Code」(true) 或「开始新对话」(false)。</summary>
    public event Action<bool>? DispatchChoiceMade;

    private readonly Rectangle[] _waveBars = new Rectangle[20];

    private IslandState _state = IslandState.Compact;
    private bool _busy;
    private MarkdownViewer? _openAssistant;

    // 基础值由 ViewModel 设置，有待办时对外显示待办文案与警示色；待办清空后自动回到基础值。
    private string _baseStatus = "仙灵";
    private string _basePillLabel = "仙灵";
    private IslandTone _baseTone = IslandTone.Idle;

    private IReadOnlyList<PendingInteractionSnapshot> _pending = Array.Empty<PendingInteractionSnapshot>();
    private double _compactBorderWidth = 70;
    private double _panelBorderHeight = IslandLayout.ExpandedBorderHeightWithInput;

    // 本地的派发选择（Q15）：它不在 AgentControlCenter 里，因为这是当前对话内部的路由决定，
    // 不是别的入口（手机、控制中心）能替你回答的待审批项。它和审批/提问共用同一块区域。
    private string? _dispatchText;
    private string? _dispatchTaskTitle;
    private bool _dispatchSuggestCoding;

    // 动画与拖动共用一个版本号：新动作一开始，旧动画的 Completed 就被忽略，窗口不会停在半截。
    private int _motionVersion;
    private bool _animating;

    private enum DragMode
    {
        None,
        Pill,
        Panel,
        Fullscreen
    }

    private DragMode _dragMode;
    private Point _dragOrigin;
    private bool _dragMoved;
    private double _dragProgress;
    private double _dragPull;
    private IslandFrame _dragStartFrame;

    public DynamicIslandWindow()
    {
        InitializeComponent();
        InitWaveformBars();

        // 首次配置向导里「在灵动岛显示输入框」是真实开关：关掉之后面板只留语音，不再假装有
        // 一个输入框。位置那项（左下/右下/中下）已经随旧方案一起消失——输入框现在就在药丸里。
        if (!ConfigManager.Load().IslandUI.ShowInputBox)
        {
            InputRow.Visibility = Visibility.Collapsed;
            EmptyHint.Text = "点「语音」开始说话。";
        }

        _baseStatus = StatusText.Text;
        _basePillLabel = CompactLabel.Text;
        _baseTone = IslandTone.Idle;
        _compactBorderWidth = MeasureCompact().Width;
        _panelBorderHeight = BasePanelBorderHeight;
        UpdateChromeForState();
    }

    /// <summary>当前是展开的面板或全屏（不是收起的药丸）。</summary>
    public bool IsExpanded => _state != IslandState.Compact;

    /// <summary>当前铺满屏幕。</summary>
    public bool IsFullscreen => _state == IslandState.Fullscreen;

    private static double ScreenWidth => SystemParameters.PrimaryScreenWidth;
    private static double ScreenHeight => SystemParameters.PrimaryScreenHeight;

    private double BasePanelBorderHeight => InputRow.Visibility == Visibility.Visible
        ? IslandLayout.ExpandedBorderHeightWithInput
        : IslandLayout.ExpandedBorderHeightWithoutInput;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Top = 0;
        if (_state == IslandState.Compact)
        {
            _compactBorderWidth = MeasureCompact().Width;
            ApplyFrame(IslandLayout.ForCompact(ScreenWidth, _compactBorderWidth));
            UpdateChromeForState();
        }
    }

    private void InitWaveformBars()
    {
        // 波形和 WaveformVisualizer 是同一个视觉元素，但各画各的窗口，颜色取同一套主题色。
        var accent = ThemeManager.GetColor("Theme.Accent", Color.FromRgb(0xD9, 0x77, 0x57));
        var success = ThemeManager.GetColor("Theme.Success", Color.FromRgb(0x7F, 0xBF, 0x9B));
        var accentSoft = ThemeManager.GetColor("Theme.AccentSoft", Color.FromRgb(0x3A, 0x20, 0x18));

        var colors = new Brush[]
        {
            new LinearGradientBrush(accent, accentSoft, 90),
            new LinearGradientBrush(success, accent, 90),
            new LinearGradientBrush(accentSoft, accent, 90),
        };

        for (var i = 0; i < _waveBars.Length; i++)
        {
            var bar = new Rectangle
            {
                Width = 2,
                Height = 4,
                Margin = new Thickness(1, 0, 1, 0),
                RadiusX = 1,
                RadiusY = 1,
                Fill = colors[i % colors.Length]
            };
            _waveBars[i] = bar;
            WaveformPanel.Children.Add(bar);
        }
    }

    // ---- 形态：药丸 ↔ 面板 ↔ 全屏 ----

    /// <summary>显示收起的药丸（应用启动、从托盘恢复）。</summary>
    public void ShowPill()
    {
        if (_state != IslandState.Compact) Collapse(animate: false);
        if (!IsVisible) Show();
    }

    /// <summary>
    /// 展开成对话面板；已经展开或全屏时只把窗口提到前面。
    /// 窗口先一步变成面板大小，玻璃边框在窗口里从药丸尺寸长到面板尺寸——窗口本身只改一次
    /// 尺寸，动画作用于边框（普通元素的宽高动画，不依赖 Window 逐帧改大小）。
    /// </summary>
    public void Expand()
    {
        if (!IsVisible) Show();
        Activate();

        if (_state != IslandState.Compact)
        {
            FocusInput();
            return;
        }

        CancelMotion();
        var from = FrameForState(IslandState.Compact);
        _state = IslandState.Panel;
        _panelBorderHeight = ComputePanelBorderHeight();
        var target = FrameForState(IslandState.Panel);

        Log($"展开：边框 {from.BorderWidth:0}x{from.BorderHeight:0} → {target.BorderWidth:0}x{target.BorderHeight:0}");

        UpdateChromeForState();
        ApplyFrame(from, moveWindow: false);
        // 内容列先按面板宽度排好，边框长出来时是被裁开露出一整列，不让文字在 240ms 里反复重排。
        ExpandedContent.Width = target.ContentWidth;
        ExpandedContent.Margin = new Thickness(0, target.ContentMarginTop, 0, target.ContentMarginBottom);
        SetWindowFrame(target);
        ApplyBorderFrame(from);
        SetCornerRadius(target.CornerRadius);
        ExpandedContent.Opacity = 1;
        Fade(ExpandedContent, 0, 1, 180);
        AnimateBorderOnly(from, target, setWindowAtFinish: false);
        Expanded?.Invoke();
        FocusInput();
    }

    /// <summary>通知类调用（App 的提醒、审批通知）用它把面板展开出来。</summary>
    public void ShowIsland() => Expand();

    /// <summary>
    /// 回到收起的药丸。窗口已隐藏时只改状态，不把窗口重新显示出来。
    /// 面板、全屏都能直接收起；全屏时边框在整屏窗口里缩回药丸，动画结束再改窗口尺寸。
    /// </summary>
    public void Collapse(bool animate = true)
    {
        if (_state == IslandState.Compact) return;

        CancelMotion();
        var from = FrameForState(_state);
        _state = IslandState.Compact;
        _busy = false;
        UpdateInputState();

        _compactBorderWidth = MeasureCompact().Width;
        var target = FrameForState(IslandState.Compact);
        UpdateChromeForState();
        FullscreenScrim.Visibility = Visibility.Collapsed;
        FullscreenScrim.Opacity = 0;

        if (animate && IsVisible)
        {
            SetCornerRadius(IslandLayout.CompactCornerRadius);
            AnimateBorderOnly(from, target, setWindowAtFinish: true);
        }
        else
        {
            ApplyFrame(target);
        }
    }

    // ---- 待办：审批 / 提问 ----

    /// <summary>
    /// 用控制中心的待决列表刷新审批区。待办是唯一来源，窗口不缓存第二份状态；
    /// 新待办到来时药丸自己展开（自动延长），已有待办时面板按审批块高度长高。
    /// </summary>
    public void SetPendingInteractions(IReadOnlyList<PendingInteractionSnapshot> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var next = items.ToArray();
        var known = _pending.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var added = next.Any(item => !known.Contains(item.Id));
        var wasCompact = _state == IslandState.Compact;

        _pending = next;
        RefreshInteractionArea(addedFromContent: added);

        if (added && wasCompact)
        {
            Log($"新待办：{next.Length} 项，自动展开面板");
        }
    }

    /// <summary>
    /// 本地派发选择（Q15）：显示「这条要派给谁？」+ 两条按钮，药丸/面板像收到待办一样自动延长。
    /// 它不是 AgentControlCenter 的待决项，所以不会出现在手机、控制中心或审批队列里。
    /// </summary>
    public void ShowDispatchPrompt(string text, string taskTitle, bool suggestCoding)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        _dispatchText = text.Trim();
        _dispatchTaskTitle = string.IsNullOrWhiteSpace(taskTitle) ? "Fairy Code" : taskTitle.Trim();
        _dispatchSuggestCoding = suggestCoding;
        RefreshInteractionArea(addedFromContent: true);
        Log($"派发选择：{ShortenText(_dispatchText, 40)}（建议派给 coding: {suggestCoding}）");
    }

    /// <summary>撤掉派发选择块；待办清空后高度按真实内容缩回。</summary>
    public void ClearDispatchPrompt()
    {
        if (_dispatchText is null) return;
        _dispatchText = null;
        _dispatchTaskTitle = null;
        _dispatchSuggestCoding = false;
        RefreshInteractionArea(addedFromContent: false);
    }

    /// <summary>
    /// 审批、提问与派发选择共用的刷新路径：重建块、按内容重算高度、必要时自动展开，
    /// 并同步药丸标签 / 顶栏状态 / 状态点。新增内容才自动展开，列表刷新不会把用户收起的面板顶开。
    /// </summary>
    private void RefreshInteractionArea(bool addedFromContent)
    {
        if (_dragMode != DragMode.None || _animating)
        {
            CancelMotion();
        }

        var wasCompact = _state == IslandState.Compact;
        RebuildInteractionBlocks();

        if (wasCompact)
        {
            _panelBorderHeight = ComputePanelBorderHeight();
            if (addedFromContent)
            {
                if (!IsVisible) Show();
                Expand();
                ApplyPendingChrome();
                return;
            }

            ApplyPendingChrome();
            return;
        }

        ApplyPendingChrome();
        if (addedFromContent && !IsVisible)
        {
            Show();
            Activate();
        }

        if (_state == IslandState.Panel)
        {
            var oldFrame = FrameForState(IslandState.Panel);
            var oldHeight = _panelBorderHeight;
            var newHeight = ComputePanelBorderHeight();
            _panelBorderHeight = newHeight;
            if (Math.Abs(newHeight - oldHeight) < 0.5) return;

            var target = FrameForState(IslandState.Panel);
            Log($"面板高度 {oldHeight:0} → {newHeight:0}（待答 {InteractionCount()} 项）");
            if (target.WindowHeight >= oldFrame.WindowHeight)
            {
                SetWindowFrame(target);
            }

            AnimateBorderOnly(oldFrame, target, setWindowAtFinish: target.WindowHeight < oldFrame.WindowHeight);
            return;
        }

        if (_state == IslandState.Fullscreen)
        {
            ConfigureFullscreenInteractionArea();
        }
    }

    private int InteractionCount() => _pending.Count + (_dispatchText is null ? 0 : 1);

    private bool HasOpenQuestion => _pending.Count > 0 || _dispatchText is not null;

    private (int Approvals, int Questions) PendingCounts()
    {
        var approvals = 0;
        var questions = 0;
        foreach (var item in _pending)
        {
            if (item.Kind == PendingKind.Approval) approvals++;
            else questions++;
        }
        return (approvals, questions);
    }

    private void ApplyPendingChrome()
    {
        var (approvals, questions) = PendingCounts();
        var choices = _dispatchText is null ? 0 : 1;
        var hasPending = _pending.Count > 0 || choices > 0;
        ApplyPillLabel(hasPending ? IslandPendingText.PillLabel(approvals, questions, choices) : _basePillLabel, animate: true);
        ApplyStatusText();
        ApplyToneBrush();
    }

    private void RebuildInteractionBlocks()
    {
        InteractionHost.Children.Clear();
        var dispatchShown = _dispatchText is not null;
        if (dispatchShown)
        {
            InteractionHost.Children.Add(BuildDispatchBlock(isLast: _pending.Count == 0));
        }

        for (var i = 0; i < _pending.Count; i++)
        {
            InteractionHost.Children.Add(BuildInteractionBlock(_pending[i], isLast: i == _pending.Count - 1));
        }

        InteractionScroll.Visibility = InteractionHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        InteractionScroll.ScrollToTop();
    }

    /// <summary>
    /// 面板里的待答区高度：按面板内容宽度（412）量一次真实内容，再按屏幕余量封顶。
    /// 这里也顺手把待答区滚动的上限设成面板态的值；进入全屏时会换成全屏上限。
    /// </summary>
    private double ComputePanelBorderHeight()
    {
        var baseHeight = BasePanelBorderHeight;
        var cap = IslandLayout.PanelApprovalCap(baseHeight, ScreenHeight);
        InteractionScroll.MaxHeight = cap;
        if (InteractionHost.Children.Count == 0 || cap <= 0)
        {
            InteractionScroll.Visibility = Visibility.Collapsed;
            return baseHeight;
        }

        InteractionScroll.Visibility = Visibility.Visible;
        var contentWidth = ExpandedBorderWidth - IslandLayout.PanelContentInsetX * 2;
        InteractionHost.Measure(new Size(contentWidth, double.PositiveInfinity));
        var rowHeight = IslandLayout.ApprovalRowHeight(InteractionHost.DesiredSize.Height, cap);
        return IslandLayout.PanelBorderHeight(InputRow.Visibility == Visibility.Visible, rowHeight);
    }

    private void ConfigureFullscreenInteractionArea()
    {
        var cap = IslandLayout.FullscreenApprovalCap(ScreenHeight);
        InteractionScroll.MaxHeight = cap;
        InteractionScroll.Visibility = InteractionCount() > 0 && cap > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 派发选择块：展示待定消息与正在运行的 Fairy Code 任务，两个按钮固定顺序、预测的那项是主按钮。
    /// 预测来自本地关键词，不调模型；猜错也只是点另一个按钮，消息不会丢。
    /// </summary>
    private Border BuildDispatchBlock(bool isLast)
    {
        var stack = new StackPanel();

        var header = new TextBlock
        {
            Text = "这条要派给谁？",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 3)
        };
        header.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        stack.Children.Add(header);

        var context = new TextBlock
        {
            Text = $"Fairy Code 正在运行 · {_dispatchTaskTitle}",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 5)
        };
        context.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(context);

        var message = new TextBlock
        {
            Text = ShortenText(_dispatchText ?? string.Empty, 300),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20
        };
        message.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
        stack.Children.Add(message);

        var coding = MakeChoiceButton("派给 Fairy Code", primary: _dispatchSuggestCoding);
        var chat = MakeChoiceButton("开始新对话", primary: !_dispatchSuggestCoding);
        chat.Margin = new Thickness(8, 0, 0, 0);

        coding.Click += (_, _) =>
        {
            coding.IsEnabled = false;
            chat.IsEnabled = false;
            Log("派发选择：派给 Fairy Code");
            DispatchChoiceMade?.Invoke(true);
        };
        chat.Click += (_, _) =>
        {
            coding.IsEnabled = false;
            chat.IsEnabled = false;
            Log("派发选择：开始新对话");
            DispatchChoiceMade?.Invoke(false);
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(coding);
        buttons.Children.Add(chat);
        stack.Children.Add(buttons);

        var hint = new TextBlock
        {
            Text = "派给 Fairy Code 会接着当前任务；开始新对话会照常问仙灵，任务继续在后台跑。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        hint.SetResourceReference(TextElement.ForegroundProperty, "TextMutedBrush");
        stack.Children.Add(hint);

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 6),
            Child = stack
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceCardBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        return border;
    }

    private Button MakeChoiceButton(string label, bool primary)
    {
        return new Button
        {
            Content = label,
            Style = (Style)FindResource(primary ? "FairyPrimaryButton" : "FairyButton"),
            Height = 34,
            Padding = new Thickness(14, 0, 14, 0),
            FontSize = 12,
            Focusable = false
        };
    }

    private static string ShortenText(string value, int max)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length <= max) return trimmed;
        return trimmed[..max].TrimEnd() + "…";
    }

    private Border BuildInteractionBlock(PendingInteractionSnapshot item, bool isLast)
    {
        var isApproval = item.Kind == PendingKind.Approval;
        var stack = new StackPanel();

        var header = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        };
        var title = new Run(isApproval ? "需要确认" : "需要你的回答") { FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextElement.ForegroundProperty, isApproval ? "ErrorBrush" : "WarningBrush");
        header.Inlines.Add(title);
        if (isApproval && item.Risk is not null)
        {
            var risk = new Run($"  ·  {item.Risk.Value.Describe()}");
            risk.SetResourceReference(TextElement.ForegroundProperty, "ErrorBrush");
            header.Inlines.Add(risk);
        }
        stack.Children.Add(header);

        // 审批的 prompt 可能带一段改动预览；把它当 diff 读，+ 成功色、- 警示色、@@ 强调色。
        // 提问的 prompt 是自然语言，不按 diff 分色，免得一句以「+」开头的话被误会成新增。
        var prompt = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
            LineHeight = 18
        };
        var lines = item.Prompt.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var kind = isApproval ? IslandPrompt.Classify(line) : IslandPromptLineKind.Normal;
            var run = new Run(line + (i < lines.Length - 1 ? Environment.NewLine : string.Empty));
            run.SetResourceReference(TextElement.ForegroundProperty, kind switch
            {
                IslandPromptLineKind.Add => "SuccessBrush",
                IslandPromptLineKind.Remove => "ErrorBrush",
                IslandPromptLineKind.Hunk => "AccentBrush",
                _ => "TextPrimaryBrush"
            });
            prompt.Inlines.Add(run);
        }
        stack.Children.Add(prompt);

        FrameworkElement actions;
        if (isApproval)
        {
            var allow = new Button
            {
                Content = "允许",
                Style = (Style)FindResource("FairyPrimaryButton"),
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontSize = 12,
                Focusable = false
            };
            var deny = new Button
            {
                Content = "拒绝",
                Style = (Style)FindResource("FairyButton"),
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0),
                Focusable = false
            };
            allow.Click += (_, _) =>
            {
                allow.IsEnabled = false;
                deny.IsEnabled = false;
                Log($"审批 {item.Id}：允许");
                ApprovalAnswered?.Invoke(item.Id, true);
            };
            deny.Click += (_, _) =>
            {
                allow.IsEnabled = false;
                deny.IsEnabled = false;
                Log($"审批 {item.Id}：拒绝");
                ApprovalAnswered?.Invoke(item.Id, false);
            };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(allow);
            buttons.Children.Add(deny);
            actions = buttons;
        }
        else
        {
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var answer = new TextBox
            {
                Style = (Style)FindResource("FairyTextBox"),
                Height = 34,
                MinHeight = 34,
                MaxHeight = 34,
                FontSize = 12,
                AcceptsReturn = false,
                Padding = new Thickness(10, 0, 10, 0)
            };
            var submit = new Button
            {
                Content = "回答",
                Style = (Style)FindResource("FairyPrimaryButton"),
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0),
                Focusable = false
            };
            submit.Click += (_, _) =>
            {
                var text = answer.Text.Trim();
                if (text.Length == 0) return;
                submit.IsEnabled = false;
                answer.IsEnabled = false;
                Log($"提问 {item.Id}：已回答");
                QuestionAnswered?.Invoke(item.Id, text);
            };

            row.Children.Add(answer);
            Grid.SetColumn(submit, 1);
            row.Children.Add(submit);
            actions = row;
        }

        stack.Children.Add(actions);

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 6),
            Child = stack
        };
        border.SetResourceReference(Border.BackgroundProperty, isApproval ? "ErrorSurfaceBrush" : "SurfaceSunkenBrush");
        border.SetResourceReference(Border.BorderBrushProperty, isApproval ? "ErrorBrush" : "BorderStrongBrush");
        return border;
    }

    // ---- 形变：窗口尺寸、边框尺寸、圆角、透明度 ----

    private IslandFrame FrameForState(IslandState state) => state switch
    {
        IslandState.Compact => IslandLayout.ForCompact(ScreenWidth, _compactBorderWidth),
        IslandState.Panel => IslandLayout.ForPanel(ScreenWidth, _panelBorderHeight),
        _ => IslandLayout.ForFullscreen(ScreenWidth, ScreenHeight)
    };

    /// <summary>窗口 = 玻璃边框 + 阴影留边；边框在窗口里水平居中、贴顶。</summary>
    private void SetWindowFrame(IslandFrame frame)
    {
        Left = frame.WindowLeft;
        Top = frame.WindowTop;
        Width = frame.WindowWidth;
        Height = frame.WindowHeight;
    }

    private void ApplyFrame(IslandFrame frame, bool moveWindow = true)
    {
        ApplyBorderFrame(frame);
        ExpandedContent.Width = frame.ContentWidth;
        ExpandedContent.Margin = new Thickness(0, frame.ContentMarginTop, 0, frame.ContentMarginBottom);
        FullscreenScrim.CornerRadius = new CornerRadius(Math.Max(0, frame.CornerRadius - 1));
        FullscreenScrim.Opacity = frame.ScrimOpacity;
        FullscreenScrim.Visibility = frame.ScrimOpacity > 0.001 ? Visibility.Visible : Visibility.Collapsed;
        if (moveWindow) SetWindowFrame(frame);
    }

    private void ApplyBorderFrame(IslandFrame frame, bool includeRadius = true)
    {
        IslandBorder.Margin = new Thickness(frame.MarginLeft, frame.MarginTop, frame.MarginRight, frame.MarginBottom);
        IslandBorder.Width = frame.BorderWidth;
        IslandBorder.Height = frame.BorderHeight;
        if (includeRadius) SetCornerRadius(frame.CornerRadius);
    }

    private void SetCornerRadius(double radius)
    {
        IslandBorder.CornerRadius = new CornerRadius(radius);
        FullscreenScrim.CornerRadius = new CornerRadius(Math.Max(0, radius - 1));
    }

    private void ClearAnimations()
    {
        IslandBorder.BeginAnimation(FrameworkElement.WidthProperty, null);
        IslandBorder.BeginAnimation(FrameworkElement.HeightProperty, null);
        IslandBorder.BeginAnimation(FrameworkElement.MarginProperty, null);
        IslandBorder.BeginAnimation(UIElement.OpacityProperty, null);
        ExpandedContent.BeginAnimation(FrameworkElement.WidthProperty, null);
        ExpandedContent.BeginAnimation(FrameworkElement.MarginProperty, null);
        ExpandedContent.BeginAnimation(UIElement.OpacityProperty, null);
        FullscreenScrim.BeginAnimation(UIElement.OpacityProperty, null);
        IslandTranslate.BeginAnimation(TranslateTransform.YProperty, null);

        IslandBorder.Opacity = 1;
        IslandTranslate.Y = 0;
        ExpandedContent.Opacity = 1;
    }

    private void ResetDismissVisual()
    {
        IslandTranslate.Y = 0;
        IslandBorder.Opacity = 1;
    }

    /// <summary>取消当前动画/拖动，并把窗口落到当前状态的目标位置。</summary>
    private void CancelMotion()
    {
        _motionVersion++;
        _animating = false;
        _dragMode = DragMode.None;
        _dragMoved = false;
        _dragProgress = 0;
        _dragPull = 0;
        if (IsMouseCaptured) ReleaseMouseCapture();
        HideDragHint();
        ClearAnimations();
        ResetDismissVisual();
        ApplyFrame(FrameForState(_state));
        UpdateChromeForState();
    }

    private void AnimateBorderOnly(IslandFrame from, IslandFrame to, bool setWindowAtFinish, double? milliseconds = null, Action? finished = null)
    {
        var version = ++_motionVersion;
        _animating = true;
        var duration = TimeSpan.FromMilliseconds(milliseconds ?? TransitionDuration.TotalMilliseconds);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var width = new DoubleAnimation(from.BorderWidth, to.BorderWidth, duration) { EasingFunction = ease };
        var height = new DoubleAnimation(from.BorderHeight, to.BorderHeight, duration) { EasingFunction = ease };
        var margin = new ThicknessAnimation(
            new Thickness(from.MarginLeft, from.MarginTop, from.MarginRight, from.MarginBottom),
            new Thickness(to.MarginLeft, to.MarginTop, to.MarginRight, to.MarginBottom),
            duration) { EasingFunction = ease };

        width.Completed += (_, _) =>
        {
            if (version != _motionVersion) return;
            IslandBorder.BeginAnimation(FrameworkElement.WidthProperty, null);
            IslandBorder.BeginAnimation(FrameworkElement.HeightProperty, null);
            IslandBorder.BeginAnimation(FrameworkElement.MarginProperty, null);
            ApplyBorderFrame(to);
            if (setWindowAtFinish) SetWindowFrame(to);
            _animating = false;
            finished?.Invoke();
        };

        IslandBorder.BeginAnimation(FrameworkElement.WidthProperty, width);
        IslandBorder.BeginAnimation(FrameworkElement.HeightProperty, height);
        IslandBorder.BeginAnimation(FrameworkElement.MarginProperty, margin);
    }

    /// <summary>
    /// 面板 ↔ 全屏、或把拉到一半的拖动收回去：边框、内容列宽、散底浓度一起插值。
    /// 窗口变大时调用方先把窗口放到目标大小（边框仍居中，位置不会跳）；变小时动画结束再改窗口。
    /// </summary>
    private void AnimateFrameMorph(IslandFrame from, IslandFrame to, bool setWindowAtFinish, Action? finished = null)
    {
        var version = ++_motionVersion;
        _animating = true;
        var duration = TransitionDuration;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        _dragMode = DragMode.None;
        ClearAnimations();
        ApplyBorderFrame(from, includeRadius: false);
        ExpandedContent.Width = from.ContentWidth;
        ExpandedContent.Margin = new Thickness(0, from.ContentMarginTop, 0, from.ContentMarginBottom);
        ExpandedContent.Opacity = 1;
        FullscreenScrim.Opacity = from.ScrimOpacity;
        FullscreenScrim.Visibility = from.ScrimOpacity > 0.001 || to.ScrimOpacity > 0.001
            ? Visibility.Visible
            : Visibility.Collapsed;
        SetCornerRadius(to.CornerRadius);

        var width = new DoubleAnimation(from.BorderWidth, to.BorderWidth, duration) { EasingFunction = ease };
        var height = new DoubleAnimation(from.BorderHeight, to.BorderHeight, duration) { EasingFunction = ease };
        var margin = new ThicknessAnimation(
            new Thickness(from.MarginLeft, from.MarginTop, from.MarginRight, from.MarginBottom),
            new Thickness(to.MarginLeft, to.MarginTop, to.MarginRight, to.MarginBottom),
            duration) { EasingFunction = ease };
        var contentWidth = new DoubleAnimation(from.ContentWidth, to.ContentWidth, duration) { EasingFunction = ease };
        var contentMargin = new ThicknessAnimation(
            new Thickness(0, from.ContentMarginTop, 0, from.ContentMarginBottom),
            new Thickness(0, to.ContentMarginTop, 0, to.ContentMarginBottom),
            duration) { EasingFunction = ease };
        var scrim = new DoubleAnimation(from.ScrimOpacity, to.ScrimOpacity, duration) { EasingFunction = ease };

        width.Completed += (_, _) =>
        {
            if (version != _motionVersion) return;

            IslandBorder.BeginAnimation(FrameworkElement.WidthProperty, null);
            IslandBorder.BeginAnimation(FrameworkElement.HeightProperty, null);
            IslandBorder.BeginAnimation(FrameworkElement.MarginProperty, null);
            ExpandedContent.BeginAnimation(FrameworkElement.WidthProperty, null);
            ExpandedContent.BeginAnimation(FrameworkElement.MarginProperty, null);
            FullscreenScrim.BeginAnimation(UIElement.OpacityProperty, null);

            ApplyBorderFrame(to);
            ExpandedContent.Width = to.ContentWidth;
            ExpandedContent.Margin = new Thickness(0, to.ContentMarginTop, 0, to.ContentMarginBottom);
            FullscreenScrim.Opacity = to.ScrimOpacity;
            FullscreenScrim.CornerRadius = new CornerRadius(Math.Max(0, to.CornerRadius - 1));
            FullscreenScrim.Visibility = to.ScrimOpacity > 0.001 ? Visibility.Visible : Visibility.Collapsed;
            if (setWindowAtFinish) SetWindowFrame(to);
            _animating = false;
            finished?.Invoke();
        };

        IslandBorder.BeginAnimation(FrameworkElement.WidthProperty, width);
        IslandBorder.BeginAnimation(FrameworkElement.HeightProperty, height);
        IslandBorder.BeginAnimation(FrameworkElement.MarginProperty, margin);
        ExpandedContent.BeginAnimation(FrameworkElement.WidthProperty, contentWidth);
        ExpandedContent.BeginAnimation(FrameworkElement.MarginProperty, contentMargin);
        FullscreenScrim.BeginAnimation(UIElement.OpacityProperty, scrim);
    }

    private static void Fade(UIElement element, double from, double to, double milliseconds)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        element.BeginAnimation(OpacityProperty, animation);
    }

    private void UpdateChromeForState()
    {
        var expanded = _state != IslandState.Compact;
        CompactContent.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedContent.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        BottomGrabber.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.ToolTip = _state == IslandState.Fullscreen ? "退出全屏" : "收起";
        System.Windows.Automation.AutomationProperties.SetName(
            CloseButton, _state == IslandState.Fullscreen ? "退出全屏" : "收起");
        BottomGrabber.ToolTip = _state == IslandState.Fullscreen
            ? "向上拉动隐藏"
            : "向下拉动进入全屏 · 向上拉动隐藏";
        HeaderRow.Cursor = _state == IslandState.Fullscreen ? Cursors.Arrow : Cursors.SizeNS;
        if (expanded)
        {
            ExpandedContent.Opacity = 1;
        }
        else
        {
            FullscreenScrim.Visibility = Visibility.Collapsed;
            FullscreenScrim.Opacity = 0;
        }
    }

    // ---- 拖动：向下全屏、向上隐藏 ----

    private void OnPillMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _state != IslandState.Compact) return;
        if (_animating || _dragMode != DragMode.None) CancelMotion();

        _dragMode = DragMode.Pill;
        _dragOrigin = e.GetPosition(this);
        _dragMoved = false;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnExpandedDragStart(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (_state == IslandState.Compact) return;

        if (_animating || _dragMode != DragMode.None) CancelMotion();
        _dragMode = _state == IslandState.Fullscreen ? DragMode.Fullscreen : DragMode.Panel;
        _dragOrigin = e.GetPosition(this);
        _dragMoved = false;
        _dragProgress = 0;
        _dragPull = 0;
        _dragStartFrame = FrameForState(_state);
        CaptureMouse();
        e.Handled = true;
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragMode == DragMode.None) return;

        var pos = e.GetPosition(this);
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag(pos);
            return;
        }

        var dx = pos.X - _dragOrigin.X;
        var dy = pos.Y - _dragOrigin.Y;

        if (_dragMode == DragMode.Pill)
        {
            if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) > ClickSlop) _dragMoved = true;
            return;
        }

        if (!_dragMoved)
        {
            if (Math.Abs(dx) + Math.Abs(dy) <= ClickSlop) return;
            _dragMoved = true;
        }

        switch (_dragMode)
        {
            case DragMode.Panel when dy >= 0:
            {
                if (_dragPull > 0)
                {
                    ResetDismissVisual();
                    _dragPull = 0;
                }

                var progress = IslandMotion.FullscreenProgress(dy);
                _dragProgress = progress;
                ApplyFrame(IslandLayout.Lerp(_dragStartFrame, FrameForState(IslandState.Fullscreen), progress));
                ShowDragHint(progress > 0, IslandMotion.Commits(progress, IslandMotion.FullscreenCommitRatio)
                    ? "松开进入全屏"
                    : "继续下拉进入全屏");
                break;
            }

            case DragMode.Panel:
            {
                if (_dragProgress > 0)
                {
                    ApplyFrame(_dragStartFrame);
                    _dragProgress = 0;
                }

                var pull = -dy;
                _dragPull = pull;
                ApplyDismissPreview(pull);
                ShowDragHint(pull > IslandMotion.DragDeadZone, ShouldCommitHide(pull, pos.Y)
                    ? "松开隐藏"
                    : "继续上拉隐藏");
                break;
            }

            case DragMode.Fullscreen when dy < 0:
            {
                var pull = -dy;
                _dragPull = pull;
                ApplyDismissPreview(pull);
                ShowDragHint(pull > IslandMotion.DragDeadZone, ShouldCommitHide(pull, pos.Y)
                    ? "松开隐藏"
                    : "继续上拉隐藏");
                break;
            }

            case DragMode.Fullscreen when _dragPull > 0:
                ResetDismissVisual();
                _dragPull = 0;
                HideDragHint();
                break;
        }
    }

    private void OnWindowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode == DragMode.None) return;
        EndDrag(e.GetPosition(this));
    }

    private void OnWindowLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragMode == DragMode.None) return;
        // 系统抢走捕获（比如切到别的窗口）时别让玻璃卡在半拉状态。
        AbortDrag();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_state == IslandState.Fullscreen)
        {
            e.Handled = true;
            ReturnToPanel();
        }
    }

    private void EndDrag(Point position)
    {
        var mode = _dragMode;
        var moved = _dragMoved;
        var dy = position.Y - _dragOrigin.Y;
        var progress = _dragProgress;
        _dragMode = DragMode.None;
        _dragMoved = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        HideDragHint();

        switch (mode)
        {
            case DragMode.Pill:
                if (!moved || dy > PillDragExpandThreshold)
                {
                    PillClicked?.Invoke();
                }
                break;

            case DragMode.Panel:
                if (dy >= 0)
                {
                    var pullDown = IslandMotion.FullscreenProgress(dy);
                    if (IslandMotion.Commits(pullDown, IslandMotion.FullscreenCommitRatio))
                    {
                        BeginEnterFullscreen(pullDown);
                    }
                    else
                    {
                        AbortDownDrag(pullDown);
                    }
                }
                else
                {
                    if (ShouldCommitHide(-dy, position.Y))
                    {
                        BeginDismiss();
                    }
                    else
                    {
                        CancelDismiss();
                    }
                }
                break;

            case DragMode.Fullscreen:
                if (dy < 0)
                {
                    if (ShouldCommitHide(-dy, position.Y))
                    {
                        BeginDismiss();
                    }
                    else
                    {
                        CancelDismiss();
                    }
                }
                else
                {
                    ResetDismissVisual();
                }
                break;
        }
    }

    /// <summary>
    /// 向上拉是否算数：底部把手拉过半程，或从顶栏一路拉到屏幕顶边。后者让贴着顶边的
    /// 顶栏也有可用的上拉手势——否则指针最多只能走二三十 DIP，永远够不到半程阈值。
    /// </summary>
    private static bool ShouldCommitHide(double dragUpPixels, double windowRelativeY) =>
        IslandMotion.Commits(IslandMotion.HideProgress(dragUpPixels), IslandMotion.HideCommitRatio) ||
        IslandMotion.CommitsHideFromEdge(dragUpPixels, windowRelativeY);

    /// <summary>拖动被系统打断：落回当前状态的目标位置，不触发任何动作。</summary>
    private void AbortDrag()
    {
        if (_dragMode == DragMode.None) return;
        _dragMode = DragMode.None;
        _dragMoved = false;
        _dragProgress = 0;
        _dragPull = 0;
        if (IsMouseCaptured) ReleaseMouseCapture();
        HideDragHint();
        _motionVersion++;
        _animating = false;
        ClearAnimations();
        ResetDismissVisual();
        ApplyFrame(FrameForState(_state));
        UpdateChromeForState();
    }

    private void ShowDragHint(bool show, string text)
    {
        if (!show)
        {
            HideDragHint();
            return;
        }

        if (DragHintText.Text != text) DragHintText.Text = text;
        DragHint.Visibility = Visibility.Visible;
    }

    private void HideDragHint()
    {
        DragHint.Visibility = Visibility.Collapsed;
        DragHintText.Text = string.Empty;
    }

    private void ApplyDismissPreview(double pullPixels)
    {
        var height = _state == IslandState.Fullscreen ? ScreenHeight : _dragStartFrame.BorderHeight;
        IslandTranslate.Y = IslandMotion.DismissTranslate(pullPixels, height);
        IslandBorder.Opacity = IslandMotion.DismissOpacity(pullPixels);
    }

    private void BeginEnterFullscreen(double progress)
    {
        var full = FrameForState(IslandState.Fullscreen);
        var from = IslandLayout.Lerp(_dragStartFrame, full, progress);
        ApplyFrame(from);
        _state = IslandState.Fullscreen;
        _dragProgress = 0;
        _dragPull = 0;
        UpdateChromeForState();
        ConfigureFullscreenInteractionArea();
        SetWindowFrame(full);
        Log($"进入全屏：进度 {progress:0.00}");
        AnimateFrameMorph(from, full, setWindowAtFinish: false);
    }

    private void AbortDownDrag(double progress)
    {
        var full = FrameForState(IslandState.Fullscreen);
        var from = IslandLayout.Lerp(_dragStartFrame, full, progress);
        var target = FrameForState(IslandState.Panel);
        _dragProgress = 0;
        if (progress <= 0.0001)
        {
            ApplyFrame(target);
            return;
        }

        Log($"拖动未过线：{progress:0.00}，收回面板");
        AnimateFrameMorph(from, target, setWindowAtFinish: true);
    }

    private void CancelDismiss()
    {
        var fromY = IslandTranslate.Y;
        var fromOpacity = IslandBorder.Opacity;
        _dragPull = 0;
        if (Math.Abs(fromY) < 0.5 && fromOpacity > 0.999)
        {
            ResetDismissVisual();
            return;
        }

        var version = ++_motionVersion;
        _animating = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var translate = new DoubleAnimation(fromY, 0, DismissCancelDuration) { EasingFunction = ease };
        var opacity = new DoubleAnimation(fromOpacity, 1, DismissCancelDuration) { EasingFunction = ease };
        translate.Completed += (_, _) =>
        {
            if (version != _motionVersion) return;
            IslandTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            IslandBorder.BeginAnimation(UIElement.OpacityProperty, null);
            IslandTranslate.Y = 0;
            IslandBorder.Opacity = 1;
            _animating = false;
        };
        IslandTranslate.BeginAnimation(TranslateTransform.YProperty, translate);
        IslandBorder.BeginAnimation(UIElement.OpacityProperty, opacity);
    }

    private void BeginDismiss()
    {
        var version = ++_motionVersion;
        _animating = true;
        _dragPull = 0;
        var borderHeight = _state == IslandState.Fullscreen ? ScreenHeight : _panelBorderHeight;
        var fromY = IslandTranslate.Y;
        var fromOpacity = IslandBorder.Opacity;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var translate = new DoubleAnimation(fromY, -(borderHeight + 80), DismissDuration) { EasingFunction = ease };
        var opacity = new DoubleAnimation(fromOpacity, 0, DismissDuration) { EasingFunction = ease };

        translate.Completed += (_, _) =>
        {
            if (version != _motionVersion) return;
            IslandTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            IslandBorder.BeginAnimation(UIElement.OpacityProperty, null);
            IslandTranslate.Y = 0;
            IslandBorder.Opacity = 1;
            _animating = false;
            Log("向上拉动：隐藏");
            Hide();
            Collapse(animate: false);
            HideRequested?.Invoke();
        };

        IslandTranslate.BeginAnimation(TranslateTransform.YProperty, translate);
        IslandBorder.BeginAnimation(UIElement.OpacityProperty, opacity);
    }

    /// <summary>全屏时点 X / 按 Esc：退回面板，而不是直接消失（再点一次 X 才收成药丸）。</summary>
    private void ReturnToPanel()
    {
        if (_state != IslandState.Fullscreen) return;
        CancelMotion();
        var from = FrameForState(IslandState.Fullscreen);
        _state = IslandState.Panel;
        _panelBorderHeight = ComputePanelBorderHeight();
        var target = FrameForState(IslandState.Panel);
        UpdateChromeForState();
        Log($"退出全屏：面板高 {_panelBorderHeight:0}");
        AnimateFrameMorph(from, target, setWindowAtFinish: true);
        FocusInput();
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    // ---- 状态显示 ----

    /// <summary>面板顶栏的状态文字（「思考中…」「正在聆听…」等）。有待办时由待办文案接管。</summary>
    public void SetStatus(string text)
    {
        _baseStatus = text ?? string.Empty;
        ApplyStatusText();
    }

    private void ApplyStatusText()
    {
        if (HasOpenQuestion)
        {
            var (approvals, questions) = PendingCounts();
            StatusText.Text = IslandPendingText.StatusLabel(approvals, questions, _dispatchText is null ? 0 : 1);
            return;
        }

        StatusText.Text = _baseStatus;
    }

    /// <summary>收起的药丸上的短标签。改了会重新量宽并平滑过去；有待办或派发选择时显示待办数量。</summary>
    public void SetPillLabel(string text)
    {
        _basePillLabel = string.IsNullOrEmpty(text) ? "仙灵" : text;
        if (!HasOpenQuestion) ApplyPillLabel(_basePillLabel, animate: true);
    }

    private void ApplyPillLabel(string label, bool animate)
    {
        if (CompactLabel.Text == label) return;

        var wasCompact = _state == IslandState.Compact;
        var oldWidth = _compactBorderWidth;
        if (wasCompact && _animating) CancelMotion();

        CompactLabel.Text = label;
        _compactBorderWidth = MeasureCompact().Width;
        if (!wasCompact || _state != IslandState.Compact) return;

        var target = IslandLayout.ForCompact(ScreenWidth, _compactBorderWidth);
        if (!IsVisible || Math.Abs(oldWidth - _compactBorderWidth) < 0.1)
        {
            ApplyFrame(target);
            return;
        }

        var from = IslandLayout.ForCompact(ScreenWidth, oldWidth);
        SetWindowFrame(target);
        ApplyBorderFrame(from);
        AnimateBorderOnly(from, target, setWindowAtFinish: false);
    }

    /// <summary>状态点着色：空闲陶土、聆听成功色、思考陶土、异常且有待办时警告色。</summary>
    public void SetTone(IslandTone tone)
    {
        _baseTone = tone;
        ApplyToneBrush();
    }

    private void ApplyToneBrush()
    {
        var effective = HasOpenQuestion ? IslandTone.Alert : _baseTone;
        var brushKey = effective switch
        {
            IslandTone.Listening => "SuccessBrush",
            IslandTone.Alert => "WarningBrush",
            _ => "AccentBrush"
        };
        CompactDot.SetResourceReference(Shape.FillProperty, brushKey);
        StatusDot.SetResourceReference(Shape.FillProperty, brushKey);
    }

    public void ShowWaveform() => WaveformPanel.Visibility = Visibility.Visible;

    public void HideWaveform() => WaveformPanel.Visibility = Visibility.Collapsed;

    public void UpdateWaveform(float amplitude)
    {
        var maxH = 24.0;
        for (var i = 0; i < _waveBars.Length; i++)
        {
            double wave = Math.Sin((Environment.TickCount * 0.005) + i * 0.4);
            double h = 4 + (wave * 0.5 + 0.5) * maxH * Math.Max(amplitude, 0.1);
            _waveBars[i].Height = Math.Max(4, h);
        }
    }

    /// <summary>正在说话时，语音按钮变成「停止」；否则是「语音」。</summary>
    public void SetListening(bool listening) => MicButton.Content = listening ? "停止" : "语音";

    /// <summary>一轮回答进行中：允许继续输入，但不允许再发一条。</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateInputState();
    }

    // ---- 对话记录 ----

    /// <summary>用户的一轮：右侧气泡。同时结束上一条助手消息，下一条回答会另起一块。</summary>
    public void ShowUserMessage(string text)
    {
        _openAssistant = null;

        var body = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            LineHeight = 20
        };
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var bubble = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(48, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 330,
            Child = body
        };
        bubble.SetResourceReference(Border.BackgroundProperty, "SurfaceSunkenBrush");
        bubble.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        TranscriptHost.Children.Add(bubble);
        EmptyHint.Visibility = Visibility.Collapsed;
        ScrollToEnd();
    }

    /// <summary>
    /// 助手的一段回答（可流式反复调用：同一个气泡里更新 Markdown）。没有进行中的气泡时
    /// 新起一块，所以上一轮回答结束、用户再发一句之后会自然分开。
    /// </summary>
    public void ShowResponse(string text)
    {
        if (_openAssistant is null)
        {
            var label = new TextBlock
            {
                Text = "仙灵",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 2)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

            var viewer = new MarkdownViewer
            {
                Pipeline = Services.MarkdownService.Pipeline,
                FontSize = 13
            };
            viewer.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");

            var block = new StackPanel { Margin = new Thickness(0, 4, 24, 4) };
            block.Children.Add(label);
            block.Children.Add(viewer);
            TranscriptHost.Children.Add(block);
            _openAssistant = viewer;
        }

        _openAssistant.Markdown = text;
        _openAssistant.Pipeline = Services.MarkdownService.Pipeline;
        EmptyHint.Visibility = Visibility.Collapsed;
        ScrollToEnd();
    }

    /// <summary>
    /// 一条不属于当前回答的独立消息（通知、提醒、导出结果）。强制新起一块，避免把正在
    /// 显示的上一段回答覆盖掉。通知类内容到来时药丸/面板自动展开（自动延长）——提醒和
    /// 后台任务完成都不该躺在收起的药丸里等人发现。
    /// </summary>
    public void ShowNotice(string text)
    {
        _openAssistant = null;
        ShowResponse(text);
        EnsureExpandedForContent();
    }

    private void EnsureExpandedForContent()
    {
        if (_state == IslandState.Compact)
        {
            Expand();
            return;
        }

        if (!IsVisible) Show();
        Activate();
    }

    // ---- 编码任务移交块 ----

    /// <summary>
    /// 把一次 chat-dispatched 的 Fairy Code 任务结果作为独立卡片插进对话（Q16/Q28）：改了
    /// 哪些文件、结论摘要、失败/停止原因。它和普通回答不同——不是模型说的，是任务产物；
    /// 所以有自己的标题行和状态色。任务结束时即使用户收起了药丸，也会重新展开给他看。
    /// </summary>
    public void ShowTaskResult(CodingTaskOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        _openAssistant = null;

        var stack = new StackPanel();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var brand = new TextBlock
        {
            Text = "Fairy Code",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        brand.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var state = new TextBlock
        {
            Text = $"· {outcome.StateLabel}",
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        state.SetResourceReference(TextBlock.ForegroundProperty, outcome.State switch
        {
            AgentTaskState.Completed => "SuccessBrush",
            AgentTaskState.Failed => "ErrorBrush",
            _ => "WarningBrush"
        });
        left.Children.Add(brand);
        left.Children.Add(state);
        header.Children.Add(left);

        var id = new TextBlock
        {
            Text = $"任务 {outcome.TaskId}",
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        id.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(id, 1);
        header.Children.Add(id);
        stack.Children.Add(header);

        var title = new TextBlock
        {
            Text = outcome.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        stack.Children.Add(title);

        var filesLabel = outcome.ChangedFiles.Count == 0 ? "未改动文件" : $"改动 {outcome.ChangedFiles.Count} 个文件";
        var filesHeader = new TextBlock
        {
            Text = filesLabel,
            FontSize = 11,
            Margin = new Thickness(0, 6, 0, 0)
        };
        filesHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        stack.Children.Add(filesHeader);

        if (outcome.ChangedFiles.Count > 0)
        {
            const int maxShown = 8;
            var files = new TextBlock
            {
                FontSize = 11.5,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            for (var i = 0; i < Math.Min(maxShown, outcome.ChangedFiles.Count); i++)
            {
                var run = new Run((i == 0 ? string.Empty : Environment.NewLine) + "· " + outcome.ChangedFiles[i]);
                run.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
                files.Inlines.Add(run);
            }

            if (outcome.ChangedFiles.Count > maxShown)
            {
                var more = new Run(Environment.NewLine + $"… 还有 {outcome.ChangedFiles.Count - maxShown} 个");
                more.SetResourceReference(TextElement.ForegroundProperty, "TextMutedBrush");
                files.Inlines.Add(more);
            }

            stack.Children.Add(files);
        }

        if (!string.IsNullOrWhiteSpace(outcome.Error))
        {
            var error = new TextBlock
            {
                Text = $"错误：{outcome.Error}",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(0, 6, 0, 0)
            };
            error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            stack.Children.Add(error);
        }

        if (!string.IsNullOrWhiteSpace(outcome.Summary))
        {
            var viewer = new MarkdownViewer
            {
                Pipeline = Services.MarkdownService.Pipeline,
                FontSize = 13,
                Margin = new Thickness(0, 6, 0, 0)
            };
            viewer.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            viewer.Markdown = outcome.Summary;
            stack.Children.Add(viewer);
        }
        else if (string.IsNullOrWhiteSpace(outcome.Error))
        {
            var empty = new TextBlock
            {
                Text = "任务已结束，没有更多输出。",
                FontSize = 12,
                Margin = new Thickness(0, 6, 0, 0)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            stack.Children.Add(empty);
        }

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 6, 24, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        TranscriptHost.Children.Add(card);
        EmptyHint.Visibility = Visibility.Collapsed;
        ScrollToEnd();
        EnsureExpandedForContent();
    }

    /// <summary>
    /// 一条对话里的系统小条（已派给 Fairy Code、消息已放回输入框等）。它不属于任何一方的
    /// 发言，所以不挂「仙灵」标签，也不进 Messages；只是让用户看得见刚才发生了什么。
    /// </summary>
    public void ShowSystemLine(string text, bool warning = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _openAssistant = null;

        var body = new TextBlock
        {
            Text = text.Trim(),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        };
        body.SetResourceReference(TextBlock.ForegroundProperty, warning ? "WarningBrush" : "TextSecondaryBrush");

        var line = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 4, 24, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = body
        };
        line.SetResourceReference(Border.BackgroundProperty, "SurfaceSunkenBrush");
        line.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        TranscriptHost.Children.Add(line);
        EmptyHint.Visibility = Visibility.Collapsed;
        ScrollToEnd();
    }

    /// <summary>把没发出去的消息放回输入框，让用户可以改一改再发，而不是对着空输入框重打。</summary>
    public void SetInputText(string text)
    {
        InputBox.Text = text ?? string.Empty;
        InputBox.CaretIndex = InputBox.Text.Length;
        UpdateInputState();
    }

    public void ClearTranscript()
    {
        TranscriptHost.Children.Clear();
        _openAssistant = null;
        EmptyHint.Visibility = Visibility.Visible;
    }

    private void ScrollToEnd()
    {
        Dispatcher.BeginInvoke(
            new Action(() => TranscriptScroll.ScrollToEnd()),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    // ---- 输入 ----

    /// <summary>把焦点放到输入框：展开后直接就能打字，不用再点一下。</summary>
    public void FocusInput()
    {
        if (!IsExpanded) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            InputBox.Focus();
            Keyboard.Focus(InputBox);
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void UpdateInputState()
    {
        var raw = InputBox.Text;
        InputPlaceholder.Visibility = raw.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = raw.Trim().Length > 0 && !_busy;
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e) => UpdateInputState();

    /// <summary>
    /// 发送只由按钮触发（决策 Q4：只给发送按钮）。Enter 在输入框里是换行——提交永远是
    /// 一次明确的点击，不靠键盘误触。
    /// </summary>
    private void OnSendClicked(object sender, RoutedEventArgs e)
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0 || _busy) return;

        InputBox.Clear();
        UpdateInputState();
        MessageSubmitted?.Invoke(text);
        InputBox.Focus();
    }

    private void OnMicClicked(object sender, RoutedEventArgs e) => MicClicked?.Invoke();

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        if (_state == IslandState.Fullscreen)
        {
            ReturnToPanel();
            return;
        }

        CloseClicked?.Invoke();
    }

    private (double Width, double Height) MeasureCompact()
    {
        var probe = new TextBlock
        {
            Text = CompactLabel.Text,
            FontFamily = CompactLabel.FontFamily,
            FontSize = CompactLabel.FontSize,
            FontWeight = CompactLabel.FontWeight
        };
        probe.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        // 玻璃边框的尺寸：左右内边距 14 + 圆点 8 + 间距 8 + 文字 + 左右内边距 14 + 两侧边框。
        var width = Math.Ceiling(14 + 8 + 8 + probe.DesiredSize.Width + 14 + 2);
        var height = IslandLayout.CompactBorderHeight;
        return (width, height);
    }

    private static void Log(string message)
    {
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log"),
                $"[{DateTime.Now:HH:mm:ss}] [Island] {message}\n");
        }
        catch { }
    }
}
