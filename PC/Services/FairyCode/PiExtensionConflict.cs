using System.IO;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services.FairyCode;

public enum PiExtensionFailureKind
{
    /// <summary>Two extensions registered the same tool or flag; Pi refuses to start.</summary>
    Conflict = 0,

    /// <summary>An extension threw while loading or does not export a valid factory.</summary>
    Load
}

/// <summary>
/// One global Pi extension that stopped the engine before it could reach the approval gate.
/// Parsed from Pi's stderr so the session manager can retry without it instead of failing the
/// user's coding task on an unrelated extension.
/// </summary>
public sealed record PiExtensionFailure(
    PiExtensionFailureKind Kind,
    string Path,
    string? ToolName,
    string? OwnerPath,
    string Reason);

public static class PiExtensionFailureParser
{
    private static readonly Regex ConflictPattern = new(
        "Failed to load extension \"(?<path>[^\"]+)\":\\s*(?<kind>Tool|Flag) \"(?<name>[^\"]+)\" conflicts with (?<owner>[^\\r\\n]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LoadPattern = new(
        "Failed to load extension \"(?<path>[^\"]+)\":\\s*(?<reason>[^\\r\\n]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool TryParse(string? stderr, out PiExtensionFailure? failure)
    {
        failure = null;
        if (string.IsNullOrWhiteSpace(stderr)) return false;
        var text = StripAnsi(stderr);

        var conflict = ConflictPattern.Match(text);
        if (conflict.Success)
        {
            var owner = conflict.Groups["owner"].Value.Trim();
            failure = new PiExtensionFailure(
                PiExtensionFailureKind.Conflict,
                conflict.Groups["path"].Value.Trim(),
                conflict.Groups["name"].Value.Trim(),
                owner.Length > 0 ? owner : null,
                conflict.Value.Trim());
            return true;
        }

        var load = LoadPattern.Match(text);
        if (load.Success)
        {
            failure = new PiExtensionFailure(
                PiExtensionFailureKind.Load,
                load.Groups["path"].Value.Trim(),
                null,
                null,
                load.Groups["reason"].Value.Trim());
            return true;
        }

        return false;
    }

    public static string StripAnsi(string value) =>
        Regex.Replace(value, "\\x1B\\[[0-9;?]*[ -/]*[@-~]", string.Empty);

    public static string? FirstMeaningfulErrorLine(string? stderr, int max = 240)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        var lines = StripAnsi(stderr)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Where(line => !line.StartsWith("Hint: Start without extensions", StringComparison.Ordinal))
            .ToList();
        if (lines.Count == 0) return null;
        var line = lines.FirstOrDefault(l => l.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)) ?? lines[0];
        return line.Length <= max ? line : line[..max] + "…";
    }
}

/// <summary>
/// Decides which extension group to drop after a startup failure. For a conflict the earlier
/// owner is dropped, so the later/higher-priority extension survives (a package picked in
/// settings beats an auto-discovered file, and the last configured package beats an earlier
/// one). The approval extension is never dropped.
/// </summary>
public static class PiExtensionConflictResolver
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool TryResolveDrop(
        IReadOnlyList<PiExtensionEntry> entries,
        PiExtensionFailure failure,
        string approvalExtension,
        out PiExtensionEntry? dropped,
        out PiExtensionEntry? kept)
    {
        dropped = null;
        kept = null;

        var conflicting = Find(entries, failure.Path);
        if (failure.Kind == PiExtensionFailureKind.Load)
        {
            if (conflicting is null) return false;
            dropped = conflicting;
            return true;
        }

        var owner = failure.OwnerPath is null ? null : Find(entries, failure.OwnerPath);
        var ownerIsApproval = failure.OwnerPath is not null && IsSameOrInside(failure.OwnerPath, approvalExtension);

        if (owner is not null && !ownerIsApproval)
        {
            dropped = owner;
            kept = conflicting;
            return true;
        }

        if (conflicting is not null)
        {
            dropped = conflicting;
            return true;
        }

        return false;
    }

    private static PiExtensionEntry? Find(IReadOnlyList<PiExtensionEntry> entries, string rawPath)
    {
        var target = PiExtensionCatalog.Normalize(PiExtensionFailureParser.StripAnsi(rawPath).Trim().Trim('"'));
        if (target.Length == 0) return null;

        foreach (var entry in entries)
            if (PathComparer.Equals(PiExtensionCatalog.Normalize(entry.Path), target)) return entry;

        foreach (var entry in entries)
        {
            var entryPath = PiExtensionCatalog.Normalize(entry.Path);
            if (target.StartsWith(entryPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(entryPath + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        foreach (var entry in entries)
        {
            var entryPath = PiExtensionCatalog.Normalize(entry.Path);
            if (entryPath.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                entryPath.StartsWith(target + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        return null;
    }

    private static bool IsSameOrInside(string rawPath, string root)
    {
        var target = PiExtensionCatalog.Normalize(PiExtensionFailureParser.StripAnsi(rawPath).Trim().Trim('"'));
        var normalizedRoot = PiExtensionCatalog.Normalize(root);
        if (PathComparer.Equals(target, normalizedRoot)) return true;
        return target.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               target.StartsWith(normalizedRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
