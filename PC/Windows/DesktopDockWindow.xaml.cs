using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyAiAssistant.ViewModels;

namespace MyAiAssistant.Windows;

/// <summary>
/// A slim rail pinned to the right edge of the work area.
///
/// It rests as a few pixels of edge so it cannot swallow a window's close button, and slides
/// out when the pointer reaches it. Icons are stroked vector paths loaded from Assets/Dock so
/// artwork can be replaced without a build.
///
/// 底色现在跟随主题（纸=暖白面 / 墨=暖黑面），不再固定纯黑：设计系统里只有「压在桌面之上」
/// 的窗口可以用玻璃，但不必用一条黑条把浅色主题割开。收起时留一枚陶土色把手，展开时是
/// 一块只圆左侧两角的窄面板，发丝线 + 墨色投影负责「浮起来」。
/// </summary>
public partial class DesktopDockWindow : Window
{
    /// <summary>Width while collapsed. Small enough to sit outside a title bar's close button.</summary>
    public const double CollapsedWidth = 8;

    /// <summary>Width while the pointer is over the rail.</summary>
    public const double ExpandedWidth = 44;

    /// <summary>
    /// Height while collapsed: a tall-enough invisible band at the edge that the pointer can find
    /// the handle without aiming at 3px. The visible handle is smaller and centred inside it.
    /// </summary>
    public const double CollapsedHeight = 200;

    /// <summary>Height while expanded: 10 + 5×38 + 13 + 38 + 10 = 261, kept as a constant so the
    /// window does not resize itself by guessing.</summary>
    public const double ExpandedHeight = 261;

    private readonly Action<DockAction> _onActivate;
    private readonly List<(DockEntry Entry, Button Button, FrameworkElement Icon, Action<string> Tint)> _items = [];
    private readonly DispatcherTimer _collapseTimer;
    private bool _expanded;

    public DesktopDockWindow(Action<DockAction> onActivate)
    {
        _onActivate = onActivate ?? throw new ArgumentNullException(nameof(onActivate));
        InitializeComponent();
        // The rail must never take focus away from what the user is doing.
        ShowActivated = false;

        _collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!IsMouseOver) Collapse();
        };

        BuildRail();
        Peek.Visibility = Visibility.Visible;
        Panel.Visibility = Visibility.Collapsed;
        ApplyGeometry();
        Loaded += (_, _) => ApplyGeometry();

        MouseEnter += (_, _) =>
        {
            Expand();
            LabelPop.IsOpen = false;
        };
        MouseLeave += (_, _) =>
        {
            HideLabel();
            _collapseTimer.Start();
        };
    }

    public bool IsExpanded => _expanded;

    private void BuildRail()
    {
        foreach (var entry in DockCatalog.Entries)
        {
            var icon = DockIconLoader.Load(entry.IconKey, entry.IconData);
            FrameworkElement artwork;
            Action<string> tint;

            if (icon.Vector is not null)
            {
                // 单线图标：描边只来自停靠条，SVG 里的颜色/粗细一律不读，这样六枚图标
                // 永远同一套笔触，换画也不会换出第二种语言。
                //
                // 用 24×24 的 Canvas 再套 Viewbox 统一缩放，而不是让 Path 自己 Stretch：
                // Path 的 Uniform 是按各自图形包围盒缩放的，弧线仪表天然只有 16×8，
                // 会被放大到和对话气泡一样宽，六枚图标的光学大小就散了。
                var path = new Path
                {
                    Data = icon.Vector,
                    StrokeThickness = 1.5,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Fill = System.Windows.Media.Brushes.Transparent,
                    Stretch = Stretch.None,
                    SnapsToDevicePixels = true
                };
                path.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");

                var canvas = new Canvas { Width = 24, Height = 24 };
                canvas.Children.Add(path);

                artwork = new Viewbox { Width = 20, Height = 20, Stretch = Stretch.Uniform, Child = canvas };
                tint = key => path.SetResourceReference(Shape.StrokeProperty, key);
            }
            else
            {
                // A bitmap keeps its own pixels; tinting an opacity mask instead of the image
                // lets one monochrome PNG serve the normal, hover and disabled states.
                var mask = new ImageBrush(icon.Bitmap) { Stretch = Stretch.Uniform };
                var shape = new Rectangle
                {
                    Width = 20,
                    Height = 20,
                    OpacityMask = mask,
                    Stretch = Stretch.Uniform
                };
                shape.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
                artwork = shape;
                tint = key => shape.SetResourceReference(Shape.FillProperty, key);
            }

            var button = new Button
            {
                Content = artwork,
                Style = (Style)FindResource("DockButton"),
                IsEnabled = entry.IsEnabled,
                ToolTip = entry.IsEnabled ? entry.Title : $"{entry.Title} · {entry.UnavailableReason}"
            };
            // 原生 ToolTip 与两套主题都对不上；标签由 rail 自己的浮层负责。
            ToolTipService.SetIsEnabled(button, false);
            AutomationProperties.SetName(button,
                entry.IsEnabled ? entry.Title : $"{entry.Title}（不可用）{entry.UnavailableReason}");

            if (!entry.IsEnabled)
            {
                button.Opacity = 0.38;
                button.Cursor = Cursors.Arrow;
            }
            else
            {
                var action = entry.Action;
                button.Click += (_, _) => _onActivate(action);
            }

            // 所有条目（含禁用）都给出标签：禁用项的价值就在于说清为什么不可用。
            button.MouseEnter += (_, _) => OnItemEntered(entry, button, tint);
            button.MouseLeave += (_, _) => OnItemLeft(button, tint);

            _items.Add((entry, button, artwork, tint));

            // Settings belongs at the foot of the rail, everything else stacks from the top.
            var host = entry.Action == DockAction.Settings ? BottomHost : DockHost;
            host.Children.Add(button);
        }
    }

    private void OnItemEntered(DockEntry entry, Button button, Action<string> tint)
    {
        if (!_expanded) return;

        if (entry.IsEnabled)
        {
            button.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
            tint("AccentBrush");
        }

        LabelTitle.Text = entry.Title;
        LabelHint.Text = entry.IsEnabled ? string.Empty : entry.UnavailableReason ?? string.Empty;
        LabelHint.Visibility = entry.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        LabelPop.PlacementTarget = button;
        LabelPop.IsOpen = true;
    }

    private void OnItemLeft(Button button, Action<string> tint)
    {
        if (button.IsEnabled)
        {
            button.ClearValue(Control.BackgroundProperty);
            tint("TextSecondaryBrush");
        }

        HideLabel();
    }

    private void HideLabel() => LabelPop.IsOpen = false;

    public void Expand()
    {
        _collapseTimer.Stop();
        if (_expanded) return;
        _expanded = true;

        Peek.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        ApplyGeometry();

        // 面板从屏幕右缘滑出 8px 并淡入；收起是即时的，展开才需要这一下「出现」。
        Panel.Opacity = 0;
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        PanelSlide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    public void Collapse()
    {
        if (!_expanded && Width.Equals(CollapsedWidth)) return;
        _expanded = false;
        HideLabel();
        Panel.BeginAnimation(OpacityProperty, null);
        PanelSlide.BeginAnimation(TranslateTransform.XProperty, null);
        Panel.Visibility = Visibility.Collapsed;
        Peek.Visibility = Visibility.Visible;
        ApplyGeometry();
    }

    private void ApplyGeometry()
    {
        var area = SystemParameters.WorkArea;
        Width = _expanded ? ExpandedWidth : CollapsedWidth;
        Height = _expanded ? ExpandedHeight : CollapsedHeight;
        Left = area.Right - Width;
        // A compact tab at the middle of the edge, not a full-height bar: the old rail was 90%
        // empty surface, which is what made it read as a black stripe instead of a tool.
        Top = area.Top + (area.Height - Height) / 2;
    }

    internal IReadOnlyList<(DockEntry Entry, Button Button, FrameworkElement Icon)> Items =>
        _items.Select(i => (i.Entry, i.Button, i.Icon)).ToList();
}
