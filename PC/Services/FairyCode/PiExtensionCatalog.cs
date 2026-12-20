using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services.FairyCode;

/// <summary>
/// One extension entry that will be passed to the engine with <c>-e</c>.
/// <see cref="Group"/> is the unit dropped when two extensions register the same tool: every
/// entry that belongs to one package shares a group, so a conflict skips the package cleanly.
/// </summary>
public sealed record PiExtensionEntry(string Path, string Group, string Label);

public sealed record PiExtensionCatalogResult(
    IReadOnlyList<PiExtensionEntry> Entries,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Reads the user's <em>global</em> Pi extension configuration so Fairy Code can load the same
/// extensions their Pi CLI does. The engine is still started with <c>--no-extensions</c>:
/// discovery is deliberately not left to Pi, because one broken or conflicting extension in the
/// global profile would otherwise stop the engine before the approval gate is even reached.
/// The catalog is the allow-list; <see cref="FairyCodeSessionManager"/> narrows it further on a
/// conflict.
///
/// Which sources are read (project-local <c>.pi/extensions</c> is deliberately excluded: the
/// workspace is model-writable, so loading code from it would bypass the trust boundary):
///   * <c>~/.pi/agent/extensions/</c> (auto-discovered entries)
///   * global <c>settings.json</c> → <c>extensions</c> paths
///   * global <c>settings.json</c> → <c>packages</c> (npm, local, git), including the
///     package-level extension filters written by <c>pi config</c>
///
/// Entries are returned in an intentional priority order: auto-discovered first, then top-level
/// paths, then packages in settings order. A conflict drops the earlier owner, so a package
/// (the user's explicit choice) wins over an auto-discovered file, and the package configured
/// last wins over one configured earlier. The manager logs exactly which one was skipped.
/// </summary>
public static class PiExtensionCatalog
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string ResolveAgentDir()
    {
        var configured = Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(ExpandHome(configured.Trim()));

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".pi", "agent");
    }

    public static PiExtensionCatalogResult Discover(string? agentDir = null)
    {
        var root = string.IsNullOrWhiteSpace(agentDir) ? ResolveAgentDir() : Path.GetFullPath(agentDir);
        var warnings = new List<string>();
        var entries = new List<PiExtensionEntry>();
        var byPath = new Dictionary<string, PiExtensionEntry>(PathComparer);

        void Add(PiExtensionEntry entry)
        {
            var full = Normalize(entry.Path);
            if (!File.Exists(full) && !Directory.Exists(full)) return;

            // The same file can be reachable from two sources. Keep its position but let the
            // higher-priority source own it, so a conflict drops the right group.
            if (byPath.TryGetValue(full, out _))
            {
                var index = entries.FindIndex(existing => PathComparer.Equals(Normalize(existing.Path), full));
                if (index >= 0) entries[index] = entry with { Path = full };
                byPath[full] = entry with { Path = full };
                return;
            }

            var normalized = entry with { Path = full };
            byPath[full] = normalized;
            entries.Add(normalized);
        }

        var settings = ReadSettings(root, warnings);
        var overrides = settings.Extensions;

        // 1. Auto-discovered extensions directory.
        var autoDir = Path.Combine(root, "extensions");
        foreach (var file in AutoEntries(autoDir))
        {
            var relative = Relative(autoDir, file);
            if (!IsEnabledByOverrides(file, overrides, root)) continue;
            Add(new PiExtensionEntry(file, "auto:" + file, "extensions/" + relative));
        }

        // 2. Top-level `extensions` entries in settings.json (plain paths; patterns filter the
        //    auto-discovered entries above and the plain entries here, mirroring Pi).
        var (plainPaths, patterns) = SplitPatterns(overrides);
        foreach (var plain in plainPaths)
        {
            var resolved = ResolveFromBase(plain, root);
            if (resolved is null)
            {
                warnings.Add($"Pi 扩展路径不存在：{plain}");
                continue;
            }

            var expanded = ExpandLocal(resolved);
            if (expanded.Count == 0) continue;

            var enabled = ApplyPatterns(expanded, patterns, root);
            foreach (var file in expanded)
            {
                if (!enabled.Contains(Normalize(file))) continue;
                Add(new PiExtensionEntry(file, "local:" + resolved, Relative(root, file)));
            }
        }

        // 3. Packages, in settings order.
        foreach (var package in settings.Packages)
        {
            var installed = ResolvePackageRoot(root, package.Source);
            if (installed is null)
            {
                warnings.Add($"找不到 Pi 扩展包：{package.Source}");
                continue;
            }

            var entriesForPackage = PackageEntries(installed, package, warnings);
            var label = PackageLabel(package.Source, root);
            foreach (var file in entriesForPackage)
                Add(new PiExtensionEntry(file, "package:" + package.Source, label));
        }

        return new PiExtensionCatalogResult(entries, warnings);
    }

    // ---- settings.json ----------------------------------------------------------------

    private sealed record PackageSpec(string Source, IReadOnlyList<string>? Extensions, bool Autoload);

    private sealed record SettingsInfo(List<PackageSpec> Packages, List<string> Extensions);

    private static SettingsInfo ReadSettings(string agentDir, List<string> warnings)
    {
        var packages = new List<PackageSpec>();
        var extensions = new List<string>();
        var path = Path.Combine(agentDir, "settings.json");
        if (!File.Exists(path)) return new SettingsInfo(packages, extensions);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warnings.Add($"Pi 设置无法读取（{Path.GetFileName(path)}）：{ex.GetType().Name}");
            return new SettingsInfo(packages, extensions);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new SettingsInfo(packages, extensions);

            if (root.TryGetProperty("extensions", out var ext) && ext.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ext.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        extensions.Add(item.GetString()!.Trim());
            }

            if (root.TryGetProperty("packages", out var pkgs) && pkgs.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pkgs.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        packages.Add(new PackageSpec(item.GetString()!.Trim(), null, true));
                        continue;
                    }

                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var source = item.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String
                        ? s.GetString()?.Trim()
                        : null;
                    if (string.IsNullOrWhiteSpace(source)) continue;

                    List<string>? filters = null;
                    if (item.TryGetProperty("extensions", out var filter) && filter.ValueKind == JsonValueKind.Array)
                    {
                        filters = new List<string>();
                        foreach (var pattern in filter.EnumerateArray())
                            if (pattern.ValueKind == JsonValueKind.String && pattern.GetString() is { Length: > 0 } text)
                                filters.Add(text.Trim());
                    }

                    var autoload = !(item.TryGetProperty("autoload", out var autoloadValue) &&
                                     autoloadValue.ValueKind == JsonValueKind.False);
                    packages.Add(new PackageSpec(source!, filters, autoload));
                }
            }
        }

        return new SettingsInfo(packages, extensions);
    }

    // ---- package resolution -----------------------------------------------------------

    private static string? ResolvePackageRoot(string agentDir, string source)
    {
        if (source.StartsWith("npm:", StringComparison.OrdinalIgnoreCase))
        {
            var name = NpmPackageName(source[4..].Trim());
            if (name.Length == 0) return null;

            var candidates = new List<string>
            {
                Path.Combine(agentDir, "npm", "node_modules", name.Replace('/', Path.DirectorySeparatorChar)),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "npm", "node_modules", name.Replace('/', Path.DirectorySeparatorChar))
            };
            var globalRoots = new[] { @"D:\npm-global\node_modules", @"C:\npm-global\node_modules" };
            foreach (var global in globalRoots)
                candidates.Add(Path.Combine(global, name.Replace('/', Path.DirectorySeparatorChar)));

            return candidates.FirstOrDefault(Directory.Exists);
        }

        if (source.StartsWith("git:", StringComparison.OrdinalIgnoreCase))
        {
            var spec = source[4..].Trim();
            var at = spec.LastIndexOf('@');
            if (at > 0) spec = spec[..at];
            var parts = spec.Split('/', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return null;
            var candidate = Path.Combine(agentDir, "git", parts[0], parts[1], parts[2]);
            return Directory.Exists(candidate) ? candidate : null;
        }

        // Local source: a path relative to the agent directory (or absolute).
        var resolved = ResolveFromBase(source, agentDir);
        return resolved is not null && Directory.Exists(resolved) ? resolved : null;
    }

    private static string NpmPackageName(string spec)
    {
        // "name@1.2.3" → "name"; "@scope/name@1.2.3" → "@scope/name"; "@scope/name" stays.
        if (spec.Length == 0) return string.Empty;
        if (spec[0] == '@')
        {
            var slash = spec.IndexOf('/');
            if (slash < 0) return string.Empty;
            var versionAt = spec.IndexOf('@', slash + 1);
            return (versionAt > 0 ? spec[..versionAt] : spec).Trim();
        }

        var at = spec.IndexOf('@');
        return (at > 0 ? spec[..at] : spec).Trim();
    }

    private static string PackageLabel(string source, string agentDir)
    {
        if (source.StartsWith("npm:", StringComparison.OrdinalIgnoreCase))
            return NpmPackageName(source[4..].Trim());
        if (source.StartsWith("git:", StringComparison.OrdinalIgnoreCase))
            return source;
        return Relative(agentDir, ResolveFromBase(source, agentDir) ?? source);
    }

    // ---- entries -----------------------------------------------------------------------

    private static List<string> PackageEntries(string packageRoot, PackageSpec package, List<string> warnings)
    {
        var files = new List<string>();
        var manifest = ReadManifestExtensions(packageRoot);

        if (manifest is not null)
        {
            var (plain, patterns) = SplitPatterns(manifest);
            foreach (var entry in plain)
            {
                var resolved = ResolveFromBase(entry, packageRoot);
                if (resolved is null)
                {
                    warnings.Add($"Pi 扩展入口不存在：{package.Source} → {entry}");
                    continue;
                }
                files.AddRange(ExpandLocal(resolved));
            }
            files = ApplyPatterns(files, patterns, packageRoot).ToList();
        }
        else
        {
            var convention = Path.Combine(packageRoot, "extensions");
            if (Directory.Exists(convention))
                files.AddRange(AutoEntries(convention));
            else
            {
                var indexTs = Path.Combine(packageRoot, "index.ts");
                var indexJs = Path.Combine(packageRoot, "index.js");
                if (File.Exists(indexTs)) files.Add(indexTs);
                else if (File.Exists(indexJs)) files.Add(indexJs);
                else warnings.Add($"Pi 扩展包没有可识别的扩展入口：{package.Source}");
            }
        }

        if (package.Extensions is not null)
            files = ApplyPatterns(files, package.Extensions, packageRoot).ToList();

        return files;
    }

    private static List<string> ExpandLocal(string resolved)
    {
        if (File.Exists(resolved)) return [Normalize(resolved)];
        if (!Directory.Exists(resolved)) return [];
        return AutoEntries(resolved);
    }

    /// <summary>Mirrors Pi's <c>collectAutoExtensionEntries</c>: a manifest, an index file, or a
    /// directory of .ts/.js files and extension subdirectories.</summary>
    private static List<string> AutoEntries(string dir)
    {
        var result = new List<string>();
        if (!Directory.Exists(dir)) return result;

        var manifest = ReadManifestExtensions(dir);
        if (manifest is not null)
        {
            foreach (var entry in manifest)
            {
                if (IsPattern(entry)) continue;
                var resolved = ResolveFromBase(entry, dir);
                if (resolved is null) continue;
                result.AddRange(ExpandLocal(resolved));
            }
            return result;
        }

        var indexTs = Path.Combine(dir, "index.ts");
        var indexJs = Path.Combine(dir, "index.js");
        if (File.Exists(indexTs)) return [Normalize(indexTs)];
        if (File.Exists(indexJs)) return [Normalize(indexJs)];

        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(dir)
                .Where(path => !Path.GetFileName(path).StartsWith('.'))
                .Where(path => !string.Equals(Path.GetFileName(path), "node_modules", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, PathComparer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var child in children)
        {
            if (File.Exists(child))
            {
                if (child.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                    child.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                    result.Add(Normalize(child));
                continue;
            }

            if (!Directory.Exists(child)) continue;
            result.AddRange(AutoEntries(child));
        }

        return result;
    }

    private static List<string>? ReadManifestExtensions(string root)
    {
        var packageJson = Path.Combine(root, "package.json");
        if (!File.Exists(packageJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(packageJson));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty("pi", out var pi) || pi.ValueKind != JsonValueKind.Object)
                return null;
            if (!pi.TryGetProperty("extensions", out var extensions) || extensions.ValueKind != JsonValueKind.Array)
                return null;

            var list = new List<string>();
            foreach (var item in extensions.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
            return list.Count == 0 ? null : list;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // ---- path / pattern helpers --------------------------------------------------------

    private static (List<string> Plain, List<string> Patterns) SplitPatterns(IReadOnlyList<string> entries)
    {
        var plain = new List<string>();
        var patterns = new List<string>();
        foreach (var entry in entries)
        {
            if (IsPattern(entry)) patterns.Add(entry);
            else plain.Add(entry);
        }
        return (plain, patterns);
    }

    private static bool IsPattern(string value) =>
        value.StartsWith("!") || value.StartsWith("+") || value.StartsWith("-");

    private static HashSet<string> ApplyPatterns(
        IReadOnlyList<string> allFiles, IReadOnlyList<string> patterns, string baseDir)
    {
        var includes = new List<string>();
        var excludes = new List<string>();
        var forceIncludes = new List<string>();
        var forceExcludes = new List<string>();
        foreach (var pattern in patterns)
        {
            if (pattern.StartsWith("+")) forceIncludes.Add(pattern[1..]);
            else if (pattern.StartsWith("-")) forceExcludes.Add(pattern[1..]);
            else if (pattern.StartsWith("!")) excludes.Add(pattern[1..]);
            else includes.Add(pattern);
        }

        var result = new List<string>();
        foreach (var file in allFiles)
        {
            if (includes.Count > 0 && !MatchesAnyPattern(file, includes, baseDir)) continue;
            if (excludes.Count > 0 && MatchesAnyPattern(file, excludes, baseDir)) continue;
            result.Add(file);
        }

        foreach (var file in allFiles)
        {
            if (result.Contains(file, PathComparer)) continue;
            if (forceIncludes.Count > 0 && MatchesAnyExactPattern(file, forceIncludes, baseDir))
                result.Add(file);
        }

        result.RemoveAll(file => forceExcludes.Count > 0 && MatchesAnyExactPattern(file, forceExcludes, baseDir));
        return new HashSet<string>(result, PathComparer);
    }

    private static bool IsEnabledByOverrides(string file, IReadOnlyList<string> patterns, string baseDir)
    {
        var enabled = true;
        foreach (var pattern in patterns)
        {
            if (pattern.StartsWith("!"))
            {
                if (MatchesAnyPattern(file, [pattern[1..]], baseDir)) enabled = false;
            }
            else if (pattern.StartsWith("+"))
            {
                if (MatchesAnyExactPattern(file, [pattern[1..]], baseDir)) enabled = true;
            }
            else if (pattern.StartsWith("-"))
            {
                if (MatchesAnyExactPattern(file, [pattern[1..]], baseDir)) enabled = false;
            }
        }
        return enabled;
    }

    private static bool MatchesAnyPattern(string file, IReadOnlyList<string> patterns, string baseDir)
    {
        var relative = Relative(baseDir, file);
        var name = Path.GetFileName(file);
        var absolute = ToPosix(file);
        foreach (var pattern in patterns)
        {
            var normalized = ToPosix(pattern);
            if (GlobMatch(relative, normalized) || GlobMatch(name, normalized) || GlobMatch(absolute, normalized))
                return true;
        }
        return false;
    }

    private static bool MatchesAnyExactPattern(string file, IReadOnlyList<string> patterns, string baseDir)
    {
        var relative = Relative(baseDir, file);
        var absolute = ToPosix(file);
        foreach (var pattern in patterns)
        {
            var normalized = ToPosix(pattern);
            if (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
            if (string.Equals(normalized, relative, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, absolute, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool GlobMatch(string value, string pattern)
    {
        var regex = "^" + Regex.Escape(pattern)
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*")
            .Replace(@"\?", "[^/]") + "$";
        var options = RegexOptions.CultureInvariant |
                      (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
        try { return Regex.IsMatch(value, regex, options); }
        catch (ArgumentException) { return false; }
    }

    private static string? ResolveFromBase(string value, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var expanded = ExpandHome(value.Trim());
            var full = Path.GetFullPath(Path.IsPathFullyQualified(expanded) ? expanded : Path.Combine(baseDir, expanded));
            return File.Exists(full) || Directory.Exists(full) ? Normalize(full) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string ExpandHome(string value)
    {
        if (value == "~" || value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return value.Length == 1 ? home : Path.Combine(home, value[2..]);
        }
        return value;
    }

    private static string Relative(string baseDir, string path)
    {
        var relative = Path.GetRelativePath(baseDir, path);
        return ToPosix(relative);
    }

    internal static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static string ToPosix(string value) => value.Replace('\\', '/');
}
