using System.Text.RegularExpressions;

namespace MyAiAssistant.Services;

/// <summary>
/// The public release name and the technical release number.
///
/// The product owner named this release <c>仙灵  alpha 3</c> (two spaces, lowercase alpha) and
/// retired <c>V3.0.0</c> as a test codename. The public label is what people see in the window,
/// installer, file properties, Android version name and release page. The technical number
/// (<c>3.0.0-alpha.3</c>) stays in the signed manifest and asset names only because alpha.2
/// clients already in the wild can order SemVer values, and because the manifest schema accepts
/// that shape. Never pass the display label to <see cref="SignedUpdateService"/>: it cannot be
/// compared and would fail closed.
/// </summary>
public static class ProductVersion
{
    /// <summary>Exact public label: "仙灵", two spaces, "alpha", one space, "3".</summary>
    public const string Display = "仙灵  alpha 3";

    /// <summary>Technical SemVer used for update ordering and package file names.</summary>
    public const string Technical = "3.0.0-alpha.3";

    private static readonly Regex AlphaPattern = new(@"\A3\.0\.0-alpha\.(\d+)\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Maps a technical version to its public label. Any 3.0.0 alpha becomes "仙灵  alpha N" so a
    /// future alpha does not fall back to the retired V3.0.0 wording; a stable 3.0.0 and unknown
    /// values stay as they are, which is honest when the manifest carries something unexpected.
    /// </summary>
    public static string DisplayFor(string? technicalVersion)
    {
        if (string.IsNullOrWhiteSpace(technicalVersion)) return "";
        var value = technicalVersion.Trim();
        var match = AlphaPattern.Match(value);
        return match.Success ? $"仙灵  alpha {match.Groups[1].Value}" : value;
    }
}
