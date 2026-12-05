using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using FairyAI_Android.Services;
using FairyAI_Android.Services.Theme;

namespace FairyAI_Android.Controls;

/// <summary>
/// 底部标签栏（DESIGN.md 第 4 节第 7 条）。
///
/// 为什么不用 Shell 自带的 TabBar：它只能设背景色，做不出「选中项上方一条 2px 指示条」，
/// 而且在安卓上默认不显示图标。所以自己做一条挂在页面最下面。
///
/// 形态：整条和页面同底色（Bg），顶部一条 1px Divider 把它和内容分开 —— 是同一张纸上的
/// 一条分隔线，不是浮在内容之上的玻璃胶囊。选中项 = Accent 图标与文字 + 顶部 2px 指示条；
/// 未选中 = TextMuted，底色透明。没有渐变、没有阴影、没有半透明。
///
/// 触摸目标：每个标签 48dp 高（图标 + 文字上下排，图标 22dp）。
/// </summary>
public sealed class GlassTabBar : Grid
{
    private const double IndicatorHeight = 2;
    private const double TabHeight = 48;

    private readonly List<TabItem> _items = new();
    private readonly Border _bar;
    private readonly BoxView _topDivider;
    private readonly Grid _row;

    /// <summary>标签定义。</summary>
    private sealed record TabItem(string Title, string Icon, string Route);

    public GlassTabBar()
    {
        RowDefinitions = new RowDefinitionCollection { new(GridLength.Auto) };
        ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star) };
        Padding = new Thickness(0);
        VerticalOptions = LayoutOptions.End;
        HorizontalOptions = LayoutOptions.Fill;
        Margin = new Thickness(0);

        _topDivider = new BoxView
        {
            HeightRequest = 1,
            Color = ThemeColors.ReadColor("Theme.Divider"),
            HorizontalOptions = LayoutOptions.Fill,
        };

        _row = new Grid
        {
            ColumnSpacing = 0,
            HeightRequest = TabHeight,
            Padding = new Thickness(0),
        };

        _bar = new Border
        {
            StrokeThickness = 0,
            Stroke = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(0) },
            Padding = new Thickness(0),
            BackgroundColor = ThemeColors.ReadColor("Theme.Bg"),
        };

        _bar.Content = new VerticalStackLayout
        {
            Spacing = 0,
            Children = { _topDivider, _row },
        };

        Add(_bar);

        SetItems(DefaultItems);
    }

    /// <summary>
    /// 把标签栏挂到页面底部。
    ///
    /// 页面原本的内容整体挪到上面一行，标签栏占下面一行 —— 占真实布局空间而不是浮在上面，
    /// 否则会盖住对话页的输入栏和列表最后一项。四个主标签页各调一次。
    /// </summary>
    public static GlassTabBar AttachTo(ContentPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var bar = new GlassTabBar();
        var original = page.Content;

        // Shell 的这条附加属性只有设在页面本身上才生效；设在 Shell 根节点或 Tab 上都不管用，
        // 安卓上内置那条标签栏照样会画出来，跟自绘的重复。
        Shell.SetTabBarIsVisible(page, false);

        var host = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
        };

        if (original is not null)
        {
            host.Add(original);
            Grid.SetRow(original, 0);
        }

        host.Add(bar);
        Grid.SetRow(bar, 1);
        page.Content = host;
        return bar;
    }

    /// <summary>四个主标签。写死在这里，因为页面里的实例不该各自维护一份路由表。</summary>
    private static readonly (string Title, string Icon, string Route)[] DefaultItems =
    {
        ("对话", "chat", "chat"),
        ("看板", "dashboard", "dashboard"),
        ("任务", "tasks", "tasks"),
        ("设置", "settings", "settings"),
    };

    /// <summary>
    /// 每页各挂一个实例，选中态要跟着 Shell 的导航走，所以在这里订阅。
    /// 订阅前先退订，避免同一个实例被恢复视图时重复挂事件。
    /// </summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (HostShell is { } shell)
        {
            shell.Navigated -= OnShellNavigated;
            if (Handler is not null) shell.Navigated += OnShellNavigated;
        }

        // 这个控件是 C# 画的，颜色在构造时就取成了具体值，没有 DynamicResource 帮忙刷新，
        // 所以换主题必须自己重画一遍。挂在 handler 上是为了页面销毁时能干净退订。
        ThemeManager.ThemeChanged -= OnThemeChanged;
        if (Handler is not null) ThemeManager.ThemeChanged += OnThemeChanged;

        RefreshSelection();
    }

    /// <summary>
    /// 所属的 Shell。优先从父链往上找，找不到才退到 <see cref="Shell.Current"/>。
    ///
    /// 换主题时整个 Shell 会被重建（window.Page = new AppShell()），而 Shell.Current 未必
    /// 立刻指向新的那个——直接用它会出现「标签点了没反应」。沿父链找拿到的永远是真正承载
    /// 本控件的那一个。
    /// </summary>
    private Shell? HostShell
    {
        get
        {
            Element? element = this;
            while (element is not null)
            {
                if (element is Shell shell) return shell;
                element = element.Parent;
            }

            return Shell.Current;
        }
    }

    private void OnShellNavigated(object? sender, ShellNavigatedEventArgs e) => RefreshSelection();

    private void OnThemeChanged(FairyTheme theme) => RefreshTheme();

    /// <summary>按当前主题重画底色、顶部分隔线与各标签的选中态。</summary>
    private void RefreshTheme()
    {
        _bar.BackgroundColor = ThemeColors.ReadColor("Theme.Bg");
        _topDivider.Color = ThemeColors.ReadColor("Theme.Divider");
        RefreshSelection();
    }

    /// <summary>标签定义。调用一次即可，路由用 Shell 的绝对路由。</summary>
    public void SetItems(IEnumerable<(string Title, string Icon, string Route)> items)
    {
        _items.Clear();
        _row.Children.Clear();
        _row.ColumnDefinitions.Clear();

        foreach (var (title, icon, route) in items)
        {
            var index = _items.Count;
            _items.Add(new TabItem(title, icon, route));
            _row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

            var tab = BuildTab(title, icon, route);
            _row.Add(tab);
            Grid.SetColumn(tab, index);
        }

        RefreshSelection();
    }

    /// <summary>更新当前选中项。Shell 切页时调用。</summary>
    public void RefreshSelection()
    {
        var current = CurrentRoute();

        for (var i = 0; i < _row.Children.Count; i++)
        {
            if (_row.Children[i] is not Grid tab) continue;

            var selected = _items.Count > i && _items[i].Route == current;
            ApplyTabState(tab, selected);
        }
    }

    private string CurrentRoute()
    {
        var location = HostShell?.CurrentState?.Location?.OriginalString ?? string.Empty;
        // Shell 的 CurrentState 给的是 "//chat" / "chat" / "//dashboard" 这种形式。
        var trimmed = location.TrimStart('/');
        var slash = trimmed.IndexOf('/');
        if (slash >= 0) trimmed = trimmed[..slash];
        return trimmed.ToLowerInvariant();
    }

    /// <summary>
    /// 一个标签 = 顶部 2px 指示条 + 图标 + 文字。整块 48dp 高，整块可点。
    /// </summary>
    private Grid BuildTab(string title, string icon, string route)
    {
        var indicator = new BoxView
        {
            HeightRequest = IndicatorHeight,
            VerticalOptions = LayoutOptions.Start,
            HorizontalOptions = LayoutOptions.Fill,
            Color = Colors.Transparent,
        };

        var iconView = new FairyIcon
        {
            Kind = icon switch
            {
                "dashboard" => FairyIcon.IconKind.Dashboard,
                "tasks" => FairyIcon.IconKind.Tasks,
                "settings" => FairyIcon.IconKind.Settings,
                _ => FairyIcon.IconKind.Chat,
            },
            WidthRequest = 22,
            HeightRequest = 22,
            HorizontalOptions = LayoutOptions.Center,
        };

        var label = new Label
        {
            Text = title,
            FontSize = 12,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center,
            LineHeight = 1.2,
        };

        var content = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Children = { iconView, label },
        };

        var tab = new Grid
        {
            HeightRequest = TabHeight,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
            },
        };
        tab.Add(indicator);
        Grid.SetRow(indicator, 0);
        tab.Add(content);
        Grid.SetRow(content, 1);

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await GoToAsync(route);
        tab.GestureRecognizers.Add(tap);

        ApplyTabState(tab, false);
        return tab;
    }

    /// <summary>
    /// 选中态：图标与文字换 Accent，顶部指示条亮起。
    /// 未选中态：全部 TextMuted，指示条透明。两种状态都不加底色 —— 标签栏的底色就是页面底色。
    /// </summary>
    private static void ApplyTabState(Grid tab, bool selected)
    {
        var accent = ThemeColors.ReadColor("Theme.Accent");
        var muted = ThemeColors.ReadColor("Theme.TextMuted");

        foreach (var child in tab.Children)
        {
            switch (child)
            {
                case BoxView indicator:
                    indicator.Color = selected ? accent : Colors.Transparent;
                    break;
                case VerticalStackLayout content:
                    foreach (var item in content.Children)
                    {
                        switch (item)
                        {
                            case FairyIcon icon:
                                icon.Tint = selected ? accent : muted;
                                break;
                            case Label label:
                                label.TextColor = selected ? accent : muted;
                                break;
                        }
                    }

                    break;
            }
        }
    }

    private async Task GoToAsync(string route)
    {
        if (HostShell is not { } shell) return;
        await shell.GoToAsync("//" + route);
    }
}
