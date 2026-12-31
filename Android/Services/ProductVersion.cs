using System.Text.RegularExpressions;

namespace FairyAI_Android.Services;

/// <summary>
/// The public release name and the technical release number.
///
/// The product owner named this release <c>仙灵  alpha 3</c> (two spaces, lowercase alpha) and
/// retired <c>V3.0.0</c> as a test codename. Android's <c>ApplicationDisplayVersion</c> (the
/// system versionName) carries that label. Update comparison still uses the technical SemVer
/// (<c>3.0.0-alpha.3</c>) because alpha.2 clients can order it and the signed manifest schema
/// accepts that shape. Never pass the display label to <c>SignedUpdateService</c>.
/// </summary>
public static class ProductVersion
{
    /// <summary>Exact public label: "仙灵", two spaces, "alpha", one space, "3".</summary>
    public const string Display = "仙灵  alpha 3";

    /// <summary>Technical SemVer used for update ordering and staged APK names.</summary>
    public const string Technical = "3.0.0-alpha.3";

    private static readonly Regex AlphaPattern = new(@"\A3\.0\.0-alpha\.(\d+)\z", RegexOptions.CultureInvariant);

    /// <summary>Maps any 3.0.0 alpha to the public "仙灵  alpha N" label; other values stay as-is.</summary>
    public static string DisplayFor(string? technicalVersion)
    {
        if (string.IsNullOrWhiteSpace(technicalVersion)) return "";
        var value = technicalVersion.Trim();
        var match = AlphaPattern.Match(value);
        return match.Success ? $"仙灵  alpha {match.Groups[1].Value}" : value;
    }
}
