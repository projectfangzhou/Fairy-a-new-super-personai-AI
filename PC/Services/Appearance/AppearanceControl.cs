using MyAiAssistant.Services.Dashboard;
using MyAiAssistant.Services.Theme;

namespace MyAiAssistant.Services.Appearance;

/// <summary>
/// Bridges the dashboard's appearance endpoint to the WPF theme manager.
///
/// It exists so the dashboard API stays free of any windowing dependency — it is compiled
/// into a plain test project that has no WPF stack at all.
/// </summary>
public sealed class AppearanceControl : IAppearanceControl
{
    public string CurrentTheme => ThemeManager.Current.ToString();

    public bool ApplyTheme(string themeName)
    {
        // 只认名字。打错的名字不能静默变成默认主题 —— 用户会以为自己切了主题。
        if (!ThemeCatalog.TryParse(themeName, out var theme)) return false;
        ThemeManager.SetTheme(theme);
        return true;
    }
}
