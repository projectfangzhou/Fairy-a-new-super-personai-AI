namespace FairyAI_Android.Services;

/// <summary>
/// 两套外观主题：纸（浅）与墨（深）。
///
/// 为什么收成两套：原来的四套是「墨黑/素白」× 「青/翠」两条轴，乘出来是四个染色版本，
/// 用户每加一个主题就要多维护一份 palette、多一份对比度风险，而实际收益只是换个色相。
/// 现在强调色统一为陶土红，明暗各自单独调（深色不是浅色反相），选择成本只留一个。
///
/// 枚举值 0/1 沿用旧值，所以旧配置文件里存的 "MonoDark"/"PureLight" 就算不认识也能被
/// <see cref="FairyThemeInfo.Parse"/> 映射过去；用户升级后不会突然跳回默认主题。
/// </summary>
public enum FairyTheme
{
    /// <summary>纸：暖白底 + 陶土红强调，白天与办公室。</summary>
    Paper = 0,

    /// <summary>墨：暖炭底 + 亮陶土红强调，夜里与床头。</summary>
    Ink = 1,
}

public static class FairyThemeInfo
{
    /// <summary>设置页里显示的名字。</summary>
    public static string DisplayName(FairyTheme theme) => theme switch
    {
        FairyTheme.Paper => "纸",
        _ => "墨",
    };

    /// <summary>设置页里显示的一句说明：说适用场景，不说颜色参数。</summary>
    public static string Description(FairyTheme theme) => theme switch
    {
        FairyTheme.Paper => "暖白纸面，白天和办公室最清楚",
        _ => "暖炭底色，夜里和床头不刺眼",
    };

    /// <summary>该主题的浅色背景（用于状态栏图标等系统级反色判断）。</summary>
    public static bool IsLight(FairyTheme theme) => theme == FairyTheme.Paper;

    /// <summary>该主题的强调色 hex，用于原生层（状态栏、导航栏）取色。</summary>
    public static string AccentHex(FairyTheme theme) => theme switch
    {
        FairyTheme.Paper => "#A94C34",
        _ => "#D97757",
    };

    /// <summary>该主题的底色 hex，状态栏/导航栏要和页面底色连成一片。</summary>
    public static string BackgroundHex(FairyTheme theme) => theme switch
    {
        FairyTheme.Paper => "#F7F4EE",
        _ => "#191714",
    };

    /// <summary>
    /// 把配置里的字符串解析成主题。
    /// 旧版本存过 MonoDark / PureLight / Cyan / Emerald，逐个映射到新语义：
    /// 三个深色（MonoDark、Cyan、Emerald）落到墨，浅色（PureLight）落到纸。
    /// 空值和认不出来的值都落到墨：改版前的默认是深色，读不到配置的老用户不该在升级后
    /// 突然看到一张白屏，想换成纸由他自己在设置里点。
    /// </summary>
    public static FairyTheme Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return FairyTheme.Ink;

        var value = raw.Trim();
        if (Enum.TryParse<FairyTheme>(value, ignoreCase: true, out var parsed)) return parsed;

        return value.ToLowerInvariant() switch
        {
            "purelight" => FairyTheme.Paper,
            "monodark" or "cyan" or "emerald" => FairyTheme.Ink,
            _ => FairyTheme.Ink,
        };
    }
}
