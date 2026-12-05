using Microsoft.Maui.Controls;

namespace FairyAI_Android.Themes;

/// <summary>
/// 两套主题字典的 C# 入口。
///
/// 为什么每个主题都要一个类：MAUI 的 <see cref="ResourceDictionary.Source"/> 只能在 XAML 里赋值，
/// 运行时写 <c>new ResourceDictionary { Source = ... }</c> 会抛
/// "Source can only be set from XAML"。所以要换主题，只能拿到<b>已经加载好的字典实例</b>——
/// 给每个主题文件加 x:Class，用构造函数实例化即可。ThemeManager 就是靠这两个类换字典的。
///
/// 为什么从四套收敛到两套：原来的「墨黑/素白」是明暗轴，「青/翠」是强调色轴，
/// 两条轴乘起来给用户四个选项，但实际只是同一个界面的四种染色。现在强调色固定为陶土红，
/// 明暗两套各自把对比度和层级做透（见 DESIGN.md），选择成本从四选一变成二选一。
/// </summary>
public interface IThemeDictionary
{
    /// <summary>该字典对应的主题。</summary>
    FairyAI_Android.Services.FairyTheme Theme { get; }
}

public partial class ThemePaper : ResourceDictionary, IThemeDictionary
{
    public ThemePaper() => InitializeComponent();

    public FairyAI_Android.Services.FairyTheme Theme => FairyAI_Android.Services.FairyTheme.Paper;
}

public partial class ThemeInk : ResourceDictionary, IThemeDictionary
{
    public ThemeInk() => InitializeComponent();

    public FairyAI_Android.Services.FairyTheme Theme => FairyAI_Android.Services.FairyTheme.Ink;
}
