using System.IO;
using System.Text;

namespace MyAiAssistant.Services.Wallpaper;

/// <summary>
/// The four quality tiers the checklist names. They are the only values a wallpaper may run at:
/// anything else is refused, so "1080p at 120 FPS because the video was" cannot happen by accident.
/// </summary>
public enum WallpaperQuality
{
    Ultra4K60 = 0,
    FourK30,
    TwoK60,
    FullHd30
}

public static class WallpaperQualityText
{
    public static string Describe(this WallpaperQuality quality) => quality switch
    {
        WallpaperQuality.Ultra4K60 => "4K / 60 FPS",
        WallpaperQuality.FourK30 => "4K / 30 FPS",
        WallpaperQuality.TwoK60 => "2K / 60 FPS",
        WallpaperQuality.FullHd30 => "1080p / 30 FPS",
        _ => quality.ToString()
    };

    public static int MaxHeight(this WallpaperQuality quality) => quality switch
    {
        WallpaperQuality.Ultra4K60 or WallpaperQuality.FourK30 => 2160,
        WallpaperQuality.TwoK60 => 1440,
        _ => 1080
    };

    public static int MaxFps(this WallpaperQuality quality) => quality switch
    {
        WallpaperQuality.Ultra4K60 or WallpaperQuality.TwoK60 => 60,
        _ => 30
    };

    public static int Rank(this WallpaperQuality quality) => (int)quality;

    /// <summary>The next tier down, or null at the bottom.</summary>
    public static WallpaperQuality? Lower(this WallpaperQuality quality) => quality switch
    {
        WallpaperQuality.Ultra4K60 => WallpaperQuality.FourK30,
        WallpaperQuality.FourK30 => WallpaperQuality.TwoK60,
        WallpaperQuality.TwoK60 => WallpaperQuality.FullHd30,
        _ => null
    };
}

/// <summary>
/// Why the wallpaper is not moving right now. The host enforces these; the player is only ever
/// started or stopped, never paused by a timer it does not understand.
/// </summary>
public enum WallpaperPauseReason
{
    None = 0,
    /// <summary>A full-screen app (a game, a video, a presentation) is in front.</summary>
    FullscreenApp,
    /// <summary>The user is on battery and asked for the wallpaper to stop there.</summary>
    OnBattery,
    /// <summary>Windows is in its power-saving mode.</summary>
    PowerSaving,
    /// <summary>The session is locked or the screen is off.</summary>
    SessionLocked,
    /// <summary>The wallpaper is not visible (another virtual desktop, minimised cover).</summary>
    NotVisible,
    /// <summary>The user turned it off.</summary>
    DisabledByUser
}

public static class WallpaperPauseText
{
    public static string Describe(this WallpaperPauseReason reason) => reason switch
    {
        WallpaperPauseReason.None => "正在播放",
        WallpaperPauseReason.FullscreenApp => "前台有全屏程序，壁纸已停",
        WallpaperPauseReason.OnBattery => "使用电池，壁纸已停",
        WallpaperPauseReason.PowerSaving => "系统省电模式，壁纸已停",
        WallpaperPauseReason.SessionLocked => "锁屏或息屏，壁纸已停",
        WallpaperPauseReason.NotVisible => "壁纸不可见，壁纸已停",
        WallpaperPauseReason.DisabledByUser => "你关掉了动态壁纸",
        _ => reason.ToString()
    };
}

/// <summary>What the machine can do, measured or reported — never assumed from the model name.</summary>
public sealed record WallpaperHostFacts(
    int CpuCores,
    long MemoryBytes,
    bool OnBattery,
    bool PowerSaving,
    bool FullscreenAppInFront,
    bool SessionLocked,
    bool GpuAccelerated,
    int ScreenWidth,
    int ScreenHeight)
{
    /// <summary>
    /// A machine that cannot decode 4K in real time should not try: the wallpaper would stutter and
    /// take the desktop with it. Two cores or under 8 GB is the line, and it is stated in the UI.
    /// </summary>
    public bool IsLowPerformance =>
        CpuCores < 4 || MemoryBytes < 8L * 1024 * 1024 * 1024 || !GpuAccelerated;
}

/// <summary>
/// The decision the host makes for the wallpaper: which tier, whether it plays at all, and why.
/// Everything the UI shows is in this record, so the UI never re-derives the policy.
/// </summary>
public sealed record WallpaperPlan(
    WallpaperQuality Quality,
    WallpaperPauseReason Pause,
    IReadOnlyList<string> Notes)
{
    public bool ShouldPlay => Pause == WallpaperPauseReason.None;

    public string Describe() =>
        DescribeQuality() + "；" + Pause.Describe();

    private string DescribeQuality() => Notes.Count == 0
        ? Quality.Describe()
        : Quality.Describe() + "（" + string.Join("；", Notes) + "）";
}

/// <summary>
/// The wallpaper policy, as a pure function of what the host can see. No timers, no WPF: so the
/// rules "pause when a full-screen app is in front", "downgrade on a weak machine", "silent and
/// not interactive" can be tested exactly.
/// </summary>
public static class WallpaperPolicy
{
    /// <summary>
    /// Picks the tier. The user's choice is a ceiling, not a floor: a machine that cannot hold it
    /// gets the next tier down, with the reason attached rather than a silent change.
    /// </summary>
    public static WallpaperPlan Decide(WallpaperQuality requested, WallpaperHostFacts facts, bool enabledByUser)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var notes = new List<string>();

        if (!enabledByUser)
            return new WallpaperPlan(requested, WallpaperPauseReason.DisabledByUser, notes);

        var quality = requested;

        if (facts.IsLowPerformance)
        {
            // A weak machine may still show a wallpaper, but never above 1080p/30.
            while (quality != WallpaperQuality.FullHd30)
                quality = quality.Lower() ?? WallpaperQuality.FullHd30;
            notes.Add(facts.GpuAccelerated
                ? "这台机器核心数或内存偏低，自动降到 1080p/30"
                : "没有可用的硬件解码，自动降到 1080p/30");
        }
        else if (facts.ScreenHeight < quality.MaxHeight() && facts.ScreenHeight <= 1080
                 && quality is WallpaperQuality.Ultra4K60 or WallpaperQuality.FourK30 or WallpaperQuality.TwoK60)
        {
            // Decoding 4K to draw it on a 1080p panel is pure waste, and it is the most common
            // reason a "4K wallpaper" stutters.
            quality = WallpaperQuality.FullHd30;
            notes.Add("屏幕只有 " + facts.ScreenHeight + " 像素高，自动降到 1080p/30");
        }

        var pause = PauseReason(facts);
        return new WallpaperPlan(quality, pause, notes);
    }

    /// <summary>Why playback should stop, in priority order: the first true reason is reported.</summary>
    public static WallpaperPauseReason PauseReason(WallpaperHostFacts facts)
    {
        if (facts.SessionLocked) return WallpaperPauseReason.SessionLocked;
        if (facts.FullscreenAppInFront) return WallpaperPauseReason.FullscreenApp;
        if (facts.PowerSaving) return WallpaperPauseReason.PowerSaving;
        if (facts.OnBattery) return WallpaperPauseReason.OnBattery;
        return WallpaperPauseReason.None;
    }
}

/// <summary>What inspecting a file told us. A rejection always carries the sentence to show.</summary>
public sealed record WallpaperProbe(bool Acceptable, string Message, string? Container = null,
    string? VideoCodec = null, double Seconds = 0, int Width = 0, int Height = 0, double Fps = 0)
{
    public static WallpaperProbe Reject(string why) => new(false, why);

    public string Describe() => Acceptable
        ? $"{Container}/{VideoCodec}，{Width}×{Height}，{Fps:0.##} FPS，{Seconds:0.#} 秒"
        : Message;
}

/// <summary>
/// Checks an imported file before it is ever played.
///
/// Only the platform's own decoder is used: no codec pack is installed, nothing is transcoded in
/// the background, and a format the platform cannot open is refused with the reason and a
/// suggestion to convert — instead of a black desktop someone has to debug.
/// </summary>
public static class WallpaperMedia
{
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Containers Windows (Media Foundation) can open without extra codecs.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Containers =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [".mp4"] = new[] { "h264", "avc1", "hevc", "hvc1", "hev1", "av01" },
            [".m4v"] = new[] { "h264", "avc1" },
            [".wmv"] = new[] { "wmv3", "vc1" },
            [".webm"] = new[] { "vp8", "vp9", "av01" },
            [".mkv"] = new[] { "h264", "avc1" },
        };

    public static readonly IReadOnlyList<string> Extensions = Containers.Keys.ToArray();

    /// <summary>
    /// The extension decides the container and nothing else; <see cref="ProbeAsync"/> then asks the
    /// real decoder. This half is pure so the rules can be tested without a media file.
    /// </summary>
    public static WallpaperProbe CheckFile(string? path, long sizeBytes)
    {
        if (string.IsNullOrWhiteSpace(path))
            return WallpaperProbe.Reject("没有选择视频文件。");

        if (!File.Exists(path))
            return WallpaperProbe.Reject("文件不存在：" + path);

        var extension = Path.GetExtension(path);
        if (!Containers.ContainsKey(extension))
        {
            return WallpaperProbe.Reject(
                "这个格式（" + (extension.Length > 0 ? extension : "无扩展名") + "）不在支持列表里" +
                "（" + string.Join("、", Extensions) + "）。换一个，或者自己转成 H.264 的 MP4——" +
                "仙灵不会替你装解码器，也不会在后台转码。");
        }

        if (sizeBytes > MaxBytes)
            return WallpaperProbe.Reject(
                $"文件 {SandboxFormatBytes.Format(sizeBytes)} 超过 {SandboxFormatBytes.Format(MaxBytes)} 上限。" +
                "壁纸要一直循环播，太大的文件会一直占着磁盘和内存。");

        return new WallpaperProbe(true, "格式可以交给系统解码器试播。", extension.TrimStart('.').ToLowerInvariant());
    }

    /// <summary>Folds a real decode result into the verdict, so the UI keeps one shape.</summary>
    public static WallpaperProbe FromDecode(WallpaperProbe format, string? videoCodec, int width, int height,
        double fps, double seconds)
    {
        if (!format.Acceptable) return format;

        if (string.IsNullOrWhiteSpace(videoCodec))
            return WallpaperProbe.Reject("系统解码器打不开这个文件里的视频轨。换成 H.264 的 MP4 再试，或者自己转码。");

        var codec = videoCodec!.ToLowerInvariant();
        var allowed = Containers["." + format.Container!];
        if (!allowed.Any(c => codec.Contains(c, StringComparison.Ordinal)))
            return WallpaperProbe.Reject(
                "这个文件的视频编码是 " + videoCodec + "，当前系统的解码器不保证能播。" +
                "推荐 H.264（MP4）或 VP9（WebM）。");

        if (seconds <= 0 || width <= 0 || height <= 0)
            return WallpaperProbe.Reject("读不出这个视频的时长或画面尺寸，视频可能损坏。");

        return format with
        {
            Message = "可以使用：" + $"{format.Container}/{videoCodec}，{width}×{height}，{fps:0.##} FPS，{seconds:0.#} 秒",
            VideoCodec = videoCodec,
            Width = width,
            Height = height,
            Fps = fps,
            Seconds = seconds
        };
    }

    /// <summary>The up-to-four tiers offered in the UI, highest first.</summary>
    public static IReadOnlyList<WallpaperQuality> Tiers { get; } = new[]
    {
        WallpaperQuality.Ultra4K60, WallpaperQuality.FourK30, WallpaperQuality.TwoK60, WallpaperQuality.FullHd30
    };

}

public static class SandboxFormatBytes
{
    public static string Format(long bytes) =>
        bytes < 1024 ? $"{bytes} B"
        : bytes < 1024L * 1024 ? $"{bytes / 1024.0:0.#} KB"
        : bytes < 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB"
        : $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
}

/// <summary>
/// Where the user's wallpaper files live and which one is current. Kept apart from the player so a
/// headless test can check the file handling without a video surface.
/// </summary>
public sealed class WallpaperLibrary
{
    private readonly string _root;

    public WallpaperLibrary(string? root = null)
    {
        _root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FairyAI", "wallpapers");
    }

    public string Root => _root;

    public string SelectionPath => Path.Combine(_root, "wallpaper.json");

    /// <summary>
    /// Copies an accepted file into the library, under a name that cannot collide and cannot climb
    /// out. The original is left where it is: the user may have put it there for another purpose.
    /// </summary>
    public string Import(string sourcePath)
    {
        var probe = WallpaperMedia.CheckFile(sourcePath, new FileInfo(sourcePath).Length);
        if (!probe.Acceptable) throw new InvalidOperationException(probe.Message);

        Directory.CreateDirectory(_root);
        var extension = Path.GetExtension(sourcePath);
        var target = Path.Combine(_root, "wallpaper-" + Guid.NewGuid().ToString("N")[..12] + extension);
        File.Copy(sourcePath, target, overwrite: false);
        return target;
    }

    /// <summary>
    /// The wallpapers this library imported. Only names it created are listed: a video the user
    /// happened to save in the same folder was never imported and must not be played or deleted.
    /// </summary>
    public IReadOnlyList<string> Files() =>
        Directory.Exists(_root)
            ? Directory.GetFiles(_root)
                .Where(path => WallpaperMedia.Containers.ContainsKey(Path.GetExtension(path)))
                .Where(path => Path.GetFileName(path).StartsWith("wallpaper-", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray()
            : Array.Empty<string>();

    public void Select(string? path, WallpaperQuality quality, bool enabled)
    {
        Directory.CreateDirectory(_root);
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            path,
            quality = quality.ToString(),
            enabled
        });
        File.WriteAllText(SelectionPath, json, new UTF8Encoding(false));
    }

    public WallpaperSelection Load()
    {
        if (!File.Exists(SelectionPath)) return WallpaperSelection.Default;

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SelectionPath, Encoding.UTF8));
            var root = document.RootElement;
            var path = root.TryGetProperty("path", out var p) ? p.GetString() : null;
            var quality = root.TryGetProperty("quality", out var q)
                          && Enum.TryParse<WallpaperQuality>(q.GetString(), out var parsed)
                ? parsed : WallpaperQuality.FullHd30;
            var enabled = root.TryGetProperty("enabled", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.True;
            return new WallpaperSelection(path, quality, enabled);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            // A broken selection file means "no wallpaper", not "crash the desktop".
            return WallpaperSelection.Default;
        }
    }

    /// <summary>Deletes every imported file. Only touch files this library owns, by extension and prefix.</summary>
    public int Clear()
    {
        var removed = 0;
        foreach (var file in Files())
        {
            if (!Path.GetFileName(file).StartsWith("wallpaper-", StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(file); removed++; } catch (IOException) { }
        }
        if (File.Exists(SelectionPath)) File.Delete(SelectionPath);
        return removed;
    }
}

public sealed record WallpaperSelection(string? Path, WallpaperQuality Quality, bool Enabled)
{
    public static WallpaperSelection Default { get; } = new(null, WallpaperQuality.FullHd30, false);
}