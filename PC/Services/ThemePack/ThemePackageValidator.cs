using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyAiAssistant.Services.ThemePack;

/// <summary>
/// Decides whether a downloaded theme ZIP may be installed. It never extracts, never writes and
/// never deletes: the caller's file is read-only input, so a rejected package is still there for the
/// user to look at (and for us to explain).
/// </summary>
public static class ThemePackageValidator
{
    public const string DefaultThemeId = "default";
    public const string ManifestEntryName = "theme.json";

    /// <summary>No package is ever allowed past this, whatever the device says.</summary>
    public const long AbsoluteLimitBytes = 1L << 30;

    /// <summary>Below this, a theme is not worth installing anyway.</summary>
    public const long FloorLimitBytes = 64L << 20;

    private const long StepBytes = 64L << 20;
    private const long PerEntryLimitBytes = 256L << 20;
    private const int MaxEntries = 512;
    private const int MaxManifestBytes = 256 * 1024;

    private static readonly string[] AllowedExtensions = { ".json", ".svg", ".png", ".jpg", ".jpeg", ".webp" };

    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,38}[a-z0-9]$", RegexOptions.CultureInvariant);

    /// <summary>Token namespaces a theme may not touch: text meaning, warnings and approval controls stay ours.</summary>
    private static readonly string[] ReservedTokenPrefixes =
    {
        "strings.", "text.", "safety.", "warning.", "approval.", "audit.", "policy.", "capability.", "consent.",
    };

    private static readonly string[] ReservedDeviceNames =
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    /// <summary>
    /// The effective cap for this device. Halving the free space and rounding down keeps the theme
    /// from filling the disk it is installed on; the reason string is shown verbatim to the user so
    /// the number is never a mystery.
    /// </summary>
    public static (long LimitBytes, string Reason) ResolveLimit(ThemeValidationContext context)
    {
        if (context.OverrideLimitBytes is long requested)
        {
            var clamped = Math.Clamp(requested, FloorLimitBytes, AbsoluteLimitBytes);
            return (clamped,
                $"显式上限 {requested / (1024 * 1024)} MB，按 64 MB ~ 1 GB 夹取后为 {clamped / (1024 * 1024)} MB。");
        }

        if (context.DeviceFreeBytes <= 0)
            return (AbsoluteLimitBytes, "设备剩余空间未知，按硬上限 1 GB 处理。");

        var half = context.DeviceFreeBytes / 2;
        var rounded = half / StepBytes * StepBytes;
        var limit = Math.Clamp(rounded, FloorLimitBytes, AbsoluteLimitBytes);
        return (limit,
            $"设备剩余 {context.DeviceFreeBytes / (1024 * 1024)} MB，取其一半并向下取整到 64 MB，" +
            $"再限制在 64 MB ~ 1 GB 之间，本次上限 {limit / (1024 * 1024)} MB。");
    }

    public static ThemeValidationResult ValidateFile(string path, ThemeValidationContext context)
    {
        var result = new ThemeValidationResult();
        var (limit, reason) = ResolveLimit(context);
        result.EffectiveLimitBytes = limit;
        result.LimitReason = reason;

        if (!File.Exists(path))
        {
            result.Issues.Add(ThemeIssue.Error("theme.package.missing", "主题包文件不存在。"));
            return result;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Validate(stream, context, result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Issues.Add(ThemeIssue.Error("theme.package.unreadable", $"主题包读不出来：{ex.Message}"));
            return result;
        }
    }

    public static ThemeValidationResult Validate(Stream stream, ThemeValidationContext context)
    {
        var result = new ThemeValidationResult();
        var (limit, reason) = ResolveLimit(context);
        result.EffectiveLimitBytes = limit;
        result.LimitReason = reason;
        return Validate(stream, context, result);
    }

    private static ThemeValidationResult Validate(Stream stream, ThemeValidationContext context, ThemeValidationResult result)
    {
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            result.Issues.Add(ThemeIssue.Error("theme.zip.invalid", $"不是有效的 ZIP：{ex.Message}"));
            return result;
        }

        using (archive)
        {
            var entries = InspectEntries(archive, result);
            if (!result.IsValid) return result;

            var manifestEntry = entries.FirstOrDefault(e =>
                !string.IsNullOrEmpty(e.Name) && e.FullName.Equals(ManifestEntryName, StringComparison.OrdinalIgnoreCase));

            if (manifestEntry is null)
            {
                result.Issues.Add(ThemeIssue.Error("theme.manifest.missing",
                    $"包里没有根级 {ManifestEntryName}，无法知道这是给哪个版本的主题。",
                    ManifestEntryName));
                return result;
            }

            var manifest = ReadManifest(manifestEntry, result);
            if (manifest is null) return result;

            ValidateManifest(manifest, context, result);
            ValidateAssets(manifest, entries, result);
            ThemeAccessibility.CheckTokens(manifest.Tokens, result.Issues);
            return result;
        }
    }

    private static List<ZipArchiveEntry> InspectEntries(ZipArchive archive, ThemeValidationResult result)
    {
        var entries = new List<ZipArchiveEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;

        foreach (var entry in archive.Entries)
        {
            if (!IsSafeEntryPath(entry.FullName, out var reason))
            {
                result.Issues.Add(ThemeIssue.Error("theme.zip.unsafe-path", reason, entry.FullName));
                continue;
            }

            if (!seen.Add(entry.FullName))
            {
                result.Issues.Add(ThemeIssue.Error("theme.zip.duplicate-entry",
                    "同一个路径在压缩包里出现了两次，解包结果会因工具而异。", entry.FullName));
                continue;
            }

            if (IsDirectory(entry))
            {
                entries.Add(entry);
                continue;
            }

            var extension = Path.GetExtension(entry.Name).ToLowerInvariant();
            if (!AllowedExtensions.Contains(extension))
            {
                result.Issues.Add(ThemeIssue.Error("theme.zip.forbidden-type",
                    $"主题只能包含静态图片、净化后的 SVG 和 JSON；'{extension}' 属于可执行/可加载内容，会被拒绝。",
                    entry.FullName));
                continue;
            }

            if (entry.Length > PerEntryLimitBytes)
            {
                result.Issues.Add(ThemeIssue.Error("theme.zip.entry-too-large",
                    $"单个文件 {entry.Length / (1024 * 1024)} MB 超过 {PerEntryLimitBytes / (1024 * 1024)} MB 上限。",
                    entry.FullName));
                continue;
            }

            total += entry.Length;
            entries.Add(entry);
        }

        result.EntryCount = entries.Count;
        result.TotalUncompressedBytes = total;

        if (entries.Count > MaxEntries)
            result.Issues.Add(ThemeIssue.Error("theme.zip.too-many-entries",
                $"压缩包里有 {entries.Count} 个条目，超过 {MaxEntries} 个上限。"));

        if (total > result.EffectiveLimitBytes)
            result.Issues.Add(ThemeIssue.Error("theme.zip.too-large",
                $"解包后共 {total / (1024 * 1024)} MB，超过本机允许的 {result.EffectiveLimitBytes / (1024 * 1024)} MB。" +
                result.LimitReason));

        return entries;
    }

    private static bool IsDirectory(ZipArchiveEntry entry) =>
        entry.FullName.EndsWith('/') || entry.Name.Length == 0;

    private static bool IsSafeEntryPath(string name, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(name)) { reason = "压缩包里有空路径条目。"; return false; }
        if (name.Length > 200) { reason = "路径长度超过 200 个字符。"; return false; }
        if (name.Contains('\\')) { reason = "路径用了反斜杠；主题包路径必须是正斜杠。"; return false; }
        if (name.Contains(':')) { reason = "路径里带冒号，可能是盘符或备用数据流。"; return false; }
        if (name.StartsWith('/')) { reason = "路径是绝对路径。"; return false; }
        if (name.Any(c => c < 0x20 || c == 0x7F)) { reason = "路径里含控制字符。"; return false; }
        if (name.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*' }) >= 0)
        {
            reason = "路径里含文件名非法字符。";
            return false;
        }

        var segments = name.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            var isTrailingEmpty = i == segments.Length - 1 && segment.Length == 0;
            if (isTrailingEmpty) continue;

            if (segment.Length == 0) { reason = "路径里有空目录名。"; return false; }
            if (segment == "." || segment == "..") { reason = $"路径里含 '{segment}'，会跑到包外去。"; return false; }
            if (segment.Length > 96) { reason = "单层目录名超过 96 个字符。"; return false; }
            if (segment.EndsWith(' ') || segment.EndsWith('.')) { reason = "目录名以空格或点结尾。"; return false; }

            var stem = segment.Split('.')[0];
            if (ReservedDeviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
            {
                reason = $"'{segment}' 是 Windows 保留设备名。";
                return false;
            }
        }

        return true;
    }

    private static ThemeManifest? ReadManifest(ZipArchiveEntry entry, ThemeValidationResult result)
    {
        if (entry.Length > MaxManifestBytes)
        {
            result.Issues.Add(ThemeIssue.Error("theme.manifest.too-large",
                $"theme.json 有 {entry.Length} 字节，超过 {MaxManifestBytes} 字节上限。"));
            return null;
        }

        string json;
        try
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            json = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            result.Issues.Add(ThemeIssue.Error("theme.manifest.unreadable", $"theme.json 读不出来：{ex.Message}"));
            return null;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<ThemeManifest>(json, ThemeManifest.JsonOptions);
            if (manifest is null)
            {
                result.Issues.Add(ThemeIssue.Error("theme.manifest.unreadable", "theme.json 是空的 JSON。"));
                return null;
            }
            result.Manifest = manifest;
            return manifest;
        }
        catch (JsonException ex)
        {
            result.Issues.Add(ThemeIssue.Error("theme.manifest.invalid-json", $"theme.json 不是合法 JSON：{ex.Message}"));
            return null;
        }
    }

    private static void ValidateManifest(ThemeManifest manifest, ThemeValidationContext context, ThemeValidationResult result)
    {
        if (manifest.SchemaVersion <= 0)
            result.Issues.Add(ThemeIssue.Error("theme.manifest.no-schema-version",
                "theme.json 缺少 schemaVersion，无法判断兼容性。"));
        else if (manifest.SchemaVersion > context.MaxSupportedSchemaVersion)
            result.Issues.Add(ThemeIssue.Error("theme.manifest.too-new",
                $"这个主题用的 schemaVersion 是 {manifest.SchemaVersion}，本程序只支持到 " +
                $"{context.MaxSupportedSchemaVersion}。请升级后再导入，或换一个旧版主题。"));

        if (string.IsNullOrWhiteSpace(manifest.Id) || !IdPattern.IsMatch(manifest.Id))
            result.Issues.Add(ThemeIssue.Error("theme.manifest.bad-id",
                "主题 id 必须是 2~40 位的小写字母、数字或短横线，且以字母或数字开头结尾。"));

        if (string.IsNullOrWhiteSpace(manifest.Name))
            result.Issues.Add(ThemeIssue.Error("theme.manifest.no-name", "主题缺少 name，用户无法分辨装了什么。"));
        else if (manifest.Name.Length > 64)
            result.Issues.Add(ThemeIssue.Error("theme.manifest.name-too-long", "主题 name 超过 64 个字符。"));

        var reserved = ReservedTokenPrefixes.FirstOrDefault(prefix =>
            manifest.Tokens.Colors.Keys.Concat(manifest.Tokens.Radii.Keys).Concat(manifest.Tokens.Glyphs.Keys)
                .Any(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

        if (reserved is not null)
            result.Issues.Add(ThemeIssue.Error("theme.tokens.reserved",
                $"主题试图覆盖保留的令牌命名空间 '{reserved}'。功能文字、安全警告、审批控件和审计内容的含义不归主题管。"));

        foreach (var (key, value) in manifest.Tokens.Colors)
            if (!ThemeAccessibility.TryParseHex(value, out _))
                result.Issues.Add(ThemeIssue.Error("theme.tokens.bad-color",
                    $"颜色令牌 '{key}' 的值 '{value}' 不是 #RGB / #RRGGBB / #AARRGGBB 形式。"));

        if (manifest.Tokens.HitTargetDips is double dips && (dips <= 0 || dips > 512))
            result.Issues.Add(ThemeIssue.Error("theme.tokens.bad-hit-target",
                $"hitTargetDips 是 {dips}，超出 1~512 的合理范围。"));

        if (manifest.Tokens.ReducedMotion is not true)
            result.Issues.Add(ThemeIssue.Warning("theme.motion.undeclared",
                "主题没有声明静态降级（reducedMotion 为 false 或未声明）；系统开启「减少动态效果」时会强制使用静态版本。"));

        foreach (var (name, asset) in manifest.Assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Type) ||
                (!asset.Type.Equals("image", StringComparison.OrdinalIgnoreCase) &&
                 !asset.Type.Equals("svg", StringComparison.OrdinalIgnoreCase)))
            {
                result.Issues.Add(ThemeIssue.Error("theme.assets.bad-type",
                    $"资源 '{name}' 的 type 是 '{asset.Type}'，只接受 image 或 svg。"));
            }

            if (string.IsNullOrWhiteSpace(asset.Path))
            {
                result.Issues.Add(ThemeIssue.Error("theme.assets.bad-path", $"资源 '{name}' 的 path 是空的。"));
            }
            else if (!IsSafeEntryPath(asset.Path, out var pathReason))
            {
                result.Issues.Add(ThemeIssue.Error("theme.assets.bad-path",
                    $"资源 '{name}' 的 path 不可用：{pathReason}"));
            }
        }
    }

    private static void ValidateAssets(ThemeManifest manifest, List<ZipArchiveEntry> entries, ThemeValidationResult result)
    {
        var byPath = entries.ToDictionary(e => e.FullName, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, asset) in manifest.Assets)
            CheckAsset(name, asset.Path, asset.Type, byPath, result);

        foreach (var (name, path) in manifest.Tokens.Glyphs)
            CheckAsset($"glyph:{name}", path, "svg", byPath, result);
    }

    private static void CheckAsset(string name, string? path, string type,
        Dictionary<string, ZipArchiveEntry> byPath, ThemeValidationResult result)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!IsSafeEntryPath(path, out _)) return; // already reported by ValidateManifest

        if (!byPath.TryGetValue(path, out var entry))
        {
            result.Issues.Add(ThemeIssue.Error("theme.assets.missing",
                $"主题声明了 '{path}'，但包里没有这个文件。", path));
            return;
        }

        var extension = Path.GetExtension(entry.Name).ToLowerInvariant();
        var isSvg = extension == ".svg";
        if (type.Equals("svg", StringComparison.OrdinalIgnoreCase) && !isSvg)
            result.Issues.Add(ThemeIssue.Error("theme.assets.type-mismatch",
                $"'{name}' 声明为 svg，但文件是 '{extension}'。", path));
        if (type.Equals("image", StringComparison.OrdinalIgnoreCase) && (isSvg || extension == ".json"))
            result.Issues.Add(ThemeIssue.Error("theme.assets.type-mismatch",
                $"'{name}' 声明为 image，但文件是 '{extension}'。", path));

        if (!isSvg) return;

        string svg;
        try
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            svg = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            result.Issues.Add(ThemeIssue.Error("theme.assets.unreadable", $"SVG 读不出来：{ex.Message}", path));
            return;
        }

        var sanitized = SvgSanitizer.Sanitize(svg);
        if (!sanitized.Accepted)
        {
            result.Issues.Add(ThemeIssue.Error("theme.svg.rejected", sanitized.RejectReason ?? "SVG 无法净化。", path));
            return;
        }

        foreach (var removal in sanitized.Removed)
            result.Issues.Add(ThemeIssue.Warning("theme.svg.stripped", $"已移除 {removal}", path));

        if (sanitized.SanitizedSvg is not null)
            result.SanitizedAssets[path] = sanitized.SanitizedSvg;
    }
}
