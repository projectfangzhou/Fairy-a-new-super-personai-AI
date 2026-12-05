using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MyAiAssistant.Services.Theme;

namespace MyAiAssistant.Controls;

/// <summary>
/// 屏幕四缘的一层微光，用来表示「正在听」。
///
/// 它只用一个颜色：当前主题的强调色（陶土），强弱靠 alpha 的流动做出来。
/// 旧版本是一圈粉橙青紫的彩虹 + 三色发光，那是 DESIGN.md 第 6 节点名禁止的霓虹与彩色发光。
/// </summary>
public class GlowBorder : FrameworkElement
{
    private readonly DispatcherTimer _timer;
    private double _phase;

    // 主题切换时刷新；OnRender 每帧要用，所以缓存成字段而不是每帧查资源。
    private static Color _accent = Color.FromRgb(0xD9, 0x77, 0x57);
    private static Color _soft = Color.FromRgb(0x3A, 0x20, 0x18);

    static GlowBorder()
    {
        ThemeManager.ThemeChanged += _ => RefreshTheme();
    }

    /// <summary>取当前主题里的强调色；主题切了就重新取一次。</summary>
    public static void RefreshTheme()
    {
        _accent = ThemeManager.GetColor("Theme.Accent", Color.FromRgb(0xD9, 0x77, 0x57));
        _soft = ThemeManager.GetColor("Theme.AccentSoft", Color.FromRgb(0x3A, 0x20, 0x18));
    }

    private double _speed = 1.0;
    public double Speed { get => _speed; set { _speed = value; RefreshTimer(); } }

    public bool IsAccelerated
    {
        get => (bool)GetValue(IsAcceleratedProperty);
        set => SetValue(IsAcceleratedProperty, value);
    }
    public static readonly DependencyProperty IsAcceleratedProperty =
        DependencyProperty.Register(nameof(IsAccelerated), typeof(bool), typeof(GlowBorder),
            new PropertyMetadata(false, (d, e) => { if (d is GlowBorder g) g.Speed = (bool)e.NewValue ? 3.0 : 1.0; }));

    public GlowBorder()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => { _phase += 0.8 * _speed; if (_phase > 360) _phase -= 360; InvalidateVisual(); };
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    private void RefreshTimer()
    {
        if (_timer.IsEnabled) { _timer.Stop(); _timer.Interval = TimeSpan.FromMilliseconds(16); _timer.Start(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double thickness = 2;
        double spread = 8;

        // Top edge → flows left to right
        DrawFlowingEdge(dc, 0, 0, w, thickness, spread, _phase, horizontal: true, reverse: false);

        // Right edge → flows top to bottom
        DrawFlowingEdge(dc, w - thickness, 0, thickness, h, spread, _phase + 90, horizontal: false, reverse: false);

        // Bottom edge → flows right to left
        DrawFlowingEdge(dc, 0, h - thickness, w, thickness, spread, _phase + 180, horizontal: true, reverse: true);

        // Left edge → flows bottom to top
        DrawFlowingEdge(dc, 0, 0, thickness, h, spread, _phase + 270, horizontal: false, reverse: true);
    }

    private void DrawFlowingEdge(DrawingContext dc, double x, double y, double len, double thick, double spread,
        double phaseOffset, bool horizontal, bool reverse)
    {
        int segments = 60;
        for (int i = 0; i < segments; i++)
        {
            double t = (double)i / segments;
            double pos = reverse ? 1.0 - t : t;

            double segLen = len / segments;
            double segX = horizontal ? x + pos * len : x;
            double segY = horizontal ? y : y + pos * len;
            double segW = horizontal ? segLen + 1 : thick;
            double segH = horizontal ? thick : segLen + 1;

            var core = new SolidColorBrush(Sample(phaseOffset, pos, 0.55));
            core.Freeze();
            dc.DrawRectangle(core, null, new Rect(segX, segY, segW, segH));

            var glow = new SolidColorBrush(Sample(phaseOffset, pos, 0.16));
            glow.Freeze();
            if (horizontal)
                dc.DrawRectangle(glow, null, new Rect(segX, segY - spread, segW, spread));
            else
                dc.DrawRectangle(glow, null, new Rect(segX - spread, segY, spread, segH));

            var inner = new SolidColorBrush(Sample(phaseOffset, pos, 0.08));
            inner.Freeze();
            if (horizontal)
                dc.DrawRectangle(inner, null, new Rect(segX, segY + thick, segW, spread * 0.6));
            else
                dc.DrawRectangle(inner, null, new Rect(segX + thick, segY, spread * 0.6, segH));
        }
    }

    /// <summary>
    /// 沿边流动的一个亮带：alpha 随位置做余弦，颜色在强调色与强调软色之间插值。
    /// peak 是这个点最多能到多少 alpha —— 核心亮一点，外圈很淡。
    /// </summary>
    private static Color Sample(double phaseOffset, double pos, double peak)
    {
        double angle = (phaseOffset + pos * 360) % 360 * Math.PI / 180.0;
        double wave = (Math.Cos(angle - Math.PI) + 1) / 2;   // 0..1
        double alpha = peak * wave;

        byte r = (byte)(_soft.R + (_accent.R - _soft.R) * wave);
        byte g = (byte)(_soft.G + (_accent.G - _soft.G) * wave);
        byte b = (byte)(_soft.B + (_accent.B - _soft.B) * wave);
        return Color.FromArgb((byte)Math.Clamp(Math.Round(alpha * 255), 0, 255), r, g, b);
    }
}
