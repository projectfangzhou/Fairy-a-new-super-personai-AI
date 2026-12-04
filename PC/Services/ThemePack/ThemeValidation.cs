namespace MyAiAssistant.Services.ThemePack;

public enum ThemeIssueSeverity
{
    /// <summary>Worth telling the user, but the package still loads.</summary>
    Warning,

    /// <summary>The package must not be installed.</summary>
    Error,
}

public sealed record ThemeIssue(ThemeIssueSeverity Severity, string Code, string Message, string? Entry = null)
{
    public static ThemeIssue Error(string code, string message, string? entry = null) =>
        new(ThemeIssueSeverity.Error, code, message, entry);

    public static ThemeIssue Warning(string code, string message, string? entry = null) =>
        new(ThemeIssueSeverity.Warning, code, message, entry);

    public override string ToString() =>
        Entry is null ? $"[{Code}] {Message}" : $"[{Code}] {Entry}: {Message}";
}

public sealed class ThemeValidationResult
{
    public List<ThemeIssue> Issues { get; } = new();

    public bool IsValid => !Issues.Exists(i => i.Severity == ThemeIssueSeverity.Error);

    public ThemeManifest? Manifest { get; set; }

    public long TotalUncompressedBytes { get; set; }

    public int EntryCount { get; set; }

    /// <summary>The cap this machine's free space allowed, always &lt;= 1 GiB.</summary>
    public long EffectiveLimitBytes { get; set; }

    /// <summary>Why that cap is what it is — shown to the user instead of a bare number.</summary>
    public string LimitReason { get; set; } = "";

    /// <summary>Where the UI goes when the package is rejected: the built-in theme.</summary>
    public string? FallbackThemeId => IsValid ? null : ThemePackageValidator.DefaultThemeId;

    /// <summary>Package path -> cleaned SVG. These are the only SVG bytes safe to hand to a renderer.</summary>
    public Dictionary<string, string> SanitizedAssets { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> ErrorMessages =>
        Issues.FindAll(i => i.Severity == ThemeIssueSeverity.Error).ConvertAll(i => i.ToString());

    public override string ToString() => IsValid
        ? $"valid '{Manifest?.Id}' ({EntryCount} entries, {TotalUncompressedBytes} bytes)"
        : string.Join("; ", ErrorMessages);
}

public sealed class ThemeValidationContext
{
    /// <summary>Free space on the device that will store the unpacked theme. 0 or less means "unknown".</summary>
    public long DeviceFreeBytes { get; init; }

    public int MaxSupportedSchemaVersion { get; init; } = 1;

    /// <summary>Test/enterprise override. Still clamped to the absolute 1 GiB ceiling.</summary>
    public long? OverrideLimitBytes { get; init; }
}
