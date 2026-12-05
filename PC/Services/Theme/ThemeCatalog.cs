namespace MyAiAssistant.Services.Theme;

/// <summary>
/// 两套外观主题：纸与墨。与安卓端同一套命名与语义 —— 两端的颜色必须是一套，
/// 否则「手机上选纸、电脑上是墨」会显得是两套产品。
///
/// 旧的四套（MonoDark / PureLight / Cyan / Emerald）已经废弃，但枚举值不能直接删掉：
/// 用户配置文件里存的是字符串，升级后必须还能读懂。旧名字的映射在 <see cref="ThemeCatalog.Parse"/> 里。
/// </summary>
public enum FairyTheme
{
    /// <summary>纸：暖白底 + 陶土强调。白天与办公室的主路径。</summary>
    Paper = 0,

    /// <summary>墨：暖黑底 + 陶土强调。夜里与床头的独立设计路径，不是纸的反相。</summary>
    Ink = 1,
}

/// <summary>一个主题的全部颜色。玻璃层的参数也在这里，因为同一条 alpha 在浅底和深底上观感不同。</summary>
public sealed record ThemePalette
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required bool IsLight { get; init; }

    // 背景三层
    public required string Bg { get; init; }
    public required string BgMid { get; init; }
    public required string BgBottom { get; init; }

    // 面
    public required string SurfaceCard { get; init; }
    public required string SurfaceRaised { get; init; }
    public required string SurfaceSunken { get; init; }
    public required string SurfaceTile { get; init; }

    // 字
    public required string TextPrimary { get; init; }
    public required string TextSecondary { get; init; }
    public required string TextMuted { get; init; }
    public required string TextOnAccent { get; init; }

    // 强调与状态
    public required string Accent { get; init; }
    public required string AccentSoft { get; init; }
    public required string Success { get; init; }
    public required string Warning { get; init; }
    public required string Error { get; init; }
    public required string ErrorSurface { get; init; }

    // 线
    public required string Border { get; init; }
    public required string BorderStrong { get; init; }
    public required string Divider { get; init; }

    // 玻璃：只为压在桌面之上的窗口保留（悬浮球 / 灵动岛 / 停靠条）。
    public required string GlassTint { get; init; }
    public required string GlassTintStrong { get; init; }
    public required string GlassHighlight { get; init; }
    public required string GlassBorder { get; init; }
    public required string GlassShadow { get; init; }
    public required string GlassSheen { get; init; }
}

public static class ThemeCatalog
{
    /// <summary>
    /// 颜色值与 DESIGN.md 第 1 节的表一字不差。改任何一格都要重算对比度，不能凭眼看。
    /// </summary>
    public static ThemePalette For(FairyTheme theme) => theme switch
    {
        FairyTheme.Paper => new ThemePalette
        {
            Name = "纸",
            Description = "暖白纸面 + 陶土强调，白天与办公室用",
            IsLight = true,
            Bg = "#F7F4EE", BgMid = "#FFFDF8", BgBottom = "#EFEAE0",
            SurfaceCard = "#FFFFFF", SurfaceRaised = "#FFFDFA", SurfaceSunken = "#F0EBE1", SurfaceTile = "#F5F1E9",
            TextPrimary = "#1C1A17", TextSecondary = "#57524A", TextMuted = "#706A59", TextOnAccent = "#FFFFFF",
            Accent = "#A94C34", AccentSoft = "#F6E9E3", Success = "#2F7A52", Warning = "#8A5B12",
            Error = "#A83A2C", ErrorSurface = "#FBEDE8",
            Border = "#E4DED2", BorderStrong = "#CBC3B4", Divider = "#EDE8DE",
            // 纸面的玻璃：透出真实桌面时偏暖白，边界用淡墨而不是彩线。
            GlassTint = "#D9F7F4EE", GlassTintStrong = "#E6FFFDF8", GlassHighlight = "#66FFFFFF",
            GlassBorder = "#2E1C1A17", GlassShadow = "#331C1A17", GlassSheen = "#14FFFFFF",
        },
        _ => new ThemePalette
        {
            Name = "墨",
            Description = "暖黑墨面 + 陶土强调，夜里与床头用",
            IsLight = false,
            Bg = "#191714", BgMid = "#201D19", BgBottom = "#14120F",
            SurfaceCard = "#221F1B", SurfaceRaised = "#2A2621", SurfaceSunken = "#15130F", SurfaceTile = "#1F1C18",
            TextPrimary = "#EFE9DF", TextSecondary = "#B3ABA0", TextMuted = "#968F83", TextOnAccent = "#1A1714",
            Accent = "#D97757", AccentSoft = "#3A2018", Success = "#7FBF9B", Warning = "#D9A557",
            Error = "#E58F7E", ErrorSurface = "#33211C",
            Border = "#35302A", BorderStrong = "#48423A", Divider = "#2A2621",
            // 墨面的玻璃：极少量的暖白高光，阴影是墨而不是纯黑。
            GlassTint = "#D9191714", GlassTintStrong = "#E6201D19", GlassHighlight = "#2EFFFFFF",
            GlassBorder = "#2E48423A", GlassShadow = "#6612100E", GlassSheen = "#14FFFFFF",
        },
    };

    /// <summary>
    /// 读配置里的主题名。旧版本存的是 MonoDark / PureLight / Cyan / Emerald，
    /// 这里把它们映射到最近的一套，而不是让老用户升级后掉回别的外观：
    /// 三套深色进墨，素白进纸。空值与未知值按墨处理（旧版本里空值就是墨黑）。
    /// </summary>
    public static FairyTheme Parse(string? raw) => TryParse(raw, out var theme) ? theme : FairyTheme.Ink;

    /// <summary>
    /// 严格一点的那一半：认得名字才返回 true，认不得就交回去让调用方报错。
    /// 主题选择 UI 用它，避免用户把一个打错的名字静默变成默认主题。
    /// </summary>
    public static bool TryParse(string? raw, out FairyTheme theme)
    {
        theme = FairyTheme.Ink;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "paper":
            case "purelight":
                theme = FairyTheme.Paper;
                return true;
            case "ink":
            case "monodark":
            case "cyan":
            case "emerald":
                theme = FairyTheme.Ink;
                return true;
            default:
                return false;
        }
    }
}
