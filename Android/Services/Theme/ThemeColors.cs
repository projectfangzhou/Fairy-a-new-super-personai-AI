using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace FairyAI_Android.Services.Theme;

/// <summary>
/// 在 C# 里画控件时取主题颜色。
///
/// 为什么需要它：用 XAML 写的元素可以挂 DynamicResource，换主题时自己刷新；而
/// <see cref="Microsoft.Maui.Controls.Border"/>、<see cref="Microsoft.Maui.Controls.Label"/>
/// 这类在代码里 new 出来的元素拿到的是构造那一刻的颜色值，没有绑定可刷。所以这些地方
/// 每次需要时现取一次 <c>Theme.*</c>，并由 ThemeManager.ThemeChanged 触发重画。
///
/// 只读 <c>Theme.*</c>：这些键由主题字典（ThemePaper / ThemeInk）提供，是唯一的取值来源。
/// 应用内部没有玻璃层，也就没有半透明底可以取（DESIGN.md 第 1 节末）。
/// </summary>
public static class ThemeColors
{
    /// <summary>从指定资源字典里取一个主题颜色；取不到时返回透明，而不是抛。</summary>
    public static Color ReadColor(ResourceDictionary resources, string key)
    {
        if (resources.TryGetValue(key, out var value) && value is Color color) return color;
        return Colors.Transparent;
    }

    /// <summary>从应用级资源里取一个主题颜色。主题切换后同一次调用拿到的就是新颜色。</summary>
    public static Color ReadColor(string key)
    {
        var resources = Application.Current?.Resources;
        return resources is null ? Colors.Transparent : ReadColor(resources, key);
    }
}
