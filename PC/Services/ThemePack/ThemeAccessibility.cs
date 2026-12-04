using System.Globalization;

namespace MyAiAssistant.Services.ThemePack;

/// <summary>
/// The parts of "this theme is usable" that can be decided by arithmetic instead of opinion:
/// contrast ratios and hit-target sizes. WCAG 2.1 relative luminance, WCAG 2.2 target size.
/// </summary>
public static class ThemeAccessibility
{
    /// <summary>WCAG 2.2 SC 2.5.8 "Target Size (Minimum)".</summary>
    public const double MinHitTargetDips = 24.0;

    /// <summary>Comfortable target; below this we warn but still load the theme.</summary>
    public const double ComfortableHitTargetDips = 44.0;

    public const double MinBodyContrast = 4.5;
    public const double MinLargeTextContrast = 3.0;
    public const double MinUiContrast = 3.0;

    public static bool TryParseHex(string? hex, out (double R, double G, double B) rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3)
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        else if (s.Length == 4)
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length == 8) s = s[..6];
        if (s.Length != 6) return false;
        if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        rgb = (((v >> 16) & 0xFF) / 255.0, ((v >> 8) & 0xFF) / 255.0, (v & 0xFF) / 255.0);
        return true;
    }

    public static double RelativeLuminance((double R, double G, double B) c) =>
        0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

    private static double Channel(double v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    /// <summary>Contrast ratio between two colours, 1.0 (identical) to 21.0 (black on white).</summary>
    public static double Contrast(string backgroundHex, string foregroundHex)
    {
        if (!TryParseHex(backgroundHex, out var bg) || !TryParseHex(foregroundHex, out var fg))
            throw new FormatException($"not a hex colour: '{backgroundHex}' / '{foregroundHex}'");
        var a = RelativeLuminance(bg);
        var b = RelativeLuminance(fg);
        var hi = Math.Max(a, b);
        var lo = Math.Min(a, b);
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>Colour-token contrast rules. Missing background/text is an error: nothing can be checked without them.</summary>
    public static void CheckTokens(ThemeTokens tokens, List<ThemeIssue> issues)
    {
        if (!tokens.Colors.TryGetValue("background", out var background) || !TryParseHex(background, out _))
        {
            issues.Add(ThemeIssue.Error("theme.contrast.no-background",
                "主题缺少可解析的 background 颜色令牌，无法校验对比度，已拒绝导入。"));
            return;
        }

        if (!tokens.Colors.TryGetValue("text", out var text) || !TryParseHex(text, out _))
        {
            issues.Add(ThemeIssue.Error("theme.contrast.no-text",
                "主题缺少可解析的 text 颜色令牌，无法校验对比度，已拒绝导入。"));
            return;
        }

        Require(issues, "text", background, text, MinBodyContrast, "正文");

        if (tokens.Colors.TryGetValue("textMuted", out var muted) && TryParseHex(muted, out _))
            Require(issues, "textMuted", background, muted, MinBodyContrast, "次要文本");
        else if (tokens.Colors.ContainsKey("textMuted"))
            issues.Add(ThemeIssue.Error("theme.contrast.bad-value", "textMuted 不是可解析的颜色值。"));

        if (tokens.Colors.TryGetValue("border", out var border) && TryParseHex(border, out _))
            Require(issues, "border", background, border, MinUiContrast, "边框");

        if (tokens.Colors.TryGetValue("accent", out var accent) && TryParseHex(accent, out _))
            Require(issues, "accent", background, accent, MinUiContrast, "强调色");

        if (tokens.HitTargetDips is double dips && dips < MinHitTargetDips)
            issues.Add(ThemeIssue.Error("theme.hit-target.too-small",
                $"主题要求的点击目标 {dips}dp 小于无障碍下限 {MinHitTargetDips}dp，会让按钮难以点中。"));
    }

    private static void Require(List<ThemeIssue> issues, string token, string bg, string fg, double min, string label)
    {
        var ratio = Contrast(bg, fg);
        if (ratio + 1e-9 < min)
            issues.Add(ThemeIssue.Error("theme.contrast.too-low",
                $"{label}（{token}）与背景的对比度只有 {ratio:0.00}:1，低于要求的 {min:0.0}:1。"));
    }
}
