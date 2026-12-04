using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyAiAssistant.Services.ThemePack;

/// <summary>
/// A theme package is a ZIP whose root carries this manifest. Unknown JSON members are ignored on
/// purpose: a package written for a newer build must still load here instead of being rejected for
/// carrying a field this build has never heard of.
/// </summary>
public sealed class ThemeManifest
{
    public int SchemaVersion { get; set; }

    /// <summary>Stable package id: lowercase letters, digits and dashes only.</summary>
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Author { get; set; }

    public string? Description { get; set; }

    public ThemeTokens Tokens { get; set; } = new();

    /// <summary>Named local assets; the key is what tokens refer to.</summary>
    public Dictionary<string, ThemeAsset> Assets { get; set; } = new(StringComparer.Ordinal);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}

public sealed class ThemeAsset
{
    /// <summary>image | svg</summary>
    public string Type { get; set; } = "";

    /// <summary>Package-relative path, always with forward slashes.</summary>
    public string Path { get; set; } = "";
}

public sealed class ThemeTokens
{
    /// <summary>Declarative colour tokens, e.g. background / text / textMuted / border / accent.</summary>
    public Dictionary<string, string> Colors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Corner radii in device-independent pixels.</summary>
    public Dictionary<string, double> Radii { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Button symbol tokens: token name -> package-relative SVG path.</summary>
    public Dictionary<string, string> Glyphs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Minimum hit target the theme asks for, in device-independent pixels.</summary>
    public double? HitTargetDips { get; set; }

    /// <summary>Set by the theme author to declare its motion is already reduced.</summary>
    public bool? ReducedMotion { get; set; }
}
