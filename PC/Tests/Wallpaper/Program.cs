using System.IO;
using MyAiAssistant.Services.Wallpaper;

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

const long GiB = 1024L * 1024 * 1024;

WallpaperHostFacts Host(bool lowPerformance = false, bool onBattery = false, bool powerSaving = false,
    bool fullscreen = false, bool locked = false, int screenHeight = 2160) =>
    new(CpuCores: lowPerformance ? 2 : 8,
        MemoryBytes: lowPerformance ? 4 * GiB : 32 * GiB,
        OnBattery: onBattery,
        PowerSaving: powerSaving,
        FullscreenAppInFront: fullscreen,
        SessionLocked: locked,
        GpuAccelerated: !lowPerformance,
        ScreenWidth: 3840,
        ScreenHeight: screenHeight);

// ---- 1. The four tiers are the only tiers, and they describe themselves truthfully ----
{
    Assert(WallpaperMedia.Tiers.Count == 4, "there are exactly four quality tiers");
    Assert(WallpaperQuality.Ultra4K60.Describe() == "4K / 60 FPS", "the top tier says 4K / 60");
    Assert(WallpaperQuality.FullHd30.Describe() == "1080p / 30 FPS", "the bottom tier says 1080p / 30");
    Assert(WallpaperQuality.TwoK60.MaxHeight() == 1440, "2K means 1440 lines");
    Assert(WallpaperQuality.FourK30.MaxFps() == 30, "4K/30 is capped at 30 FPS");
    Assert(WallpaperQuality.Ultra4K60.Lower() == WallpaperQuality.FourK30, "4K/60 steps down to 4K/30");
    Assert(WallpaperQuality.Ultra4K60.Lower()!.Value.Lower() == WallpaperQuality.TwoK60, "then to 2K/60");
    Assert(WallpaperQuality.FullHd30.Lower() is null, "1080p/30 is the floor");
}

// ---- 2. Pausing happens for the reasons the checklist names, in a stated order ----
{
    Assert(WallpaperPolicy.PauseReason(Host()) == WallpaperPauseReason.None, "an idle desktop keeps playing");
    Assert(WallpaperPolicy.PauseReason(Host(fullscreen: true)) == WallpaperPauseReason.FullscreenApp,
        "a full-screen app in front pauses the wallpaper");
    Assert(WallpaperPolicy.PauseReason(Host(onBattery: true)) == WallpaperPauseReason.OnBattery,
        "battery pauses it");
    Assert(WallpaperPolicy.PauseReason(Host(powerSaving: true)) == WallpaperPauseReason.PowerSaving,
        "power saving pauses it");
    Assert(WallpaperPolicy.PauseReason(Host(locked: true)) == WallpaperPauseReason.SessionLocked,
        "a locked session pauses it");

    // Priority: a locked session outranks a full-screen app, which outranks power saving.
    Assert(WallpaperPolicy.PauseReason(Host(locked: true, fullscreen: true)) == WallpaperPauseReason.SessionLocked,
        "the lock screen is the most specific reason");
    Assert(WallpaperPolicy.PauseReason(Host(fullscreen: true, powerSaving: true)) == WallpaperPauseReason.FullscreenApp,
        "a full-screen app outranks power saving");
}

// ---- 3. The user's tier is a ceiling, not a promise ----
{
    var top = WallpaperPolicy.Decide(WallpaperQuality.Ultra4K60, Host(), enabledByUser: true);
    Assert(top.Quality == WallpaperQuality.Ultra4K60, "a capable machine keeps 4K/60");
    Assert(top.ShouldPlay, "and it plays");
    Assert(top.Notes.Count == 0, "with nothing to explain");

    var weak = WallpaperPolicy.Decide(WallpaperQuality.Ultra4K60, Host(lowPerformance: true), enabledByUser: true);
    Assert(weak.Quality == WallpaperQuality.FullHd30, "a weak machine drops to 1080p/30");
    Assert(weak.Notes.Count == 1 && weak.Notes[0].Contains("1080p"), "and says why, in the plan");

    var noGpu = WallpaperPolicy.Decide(WallpaperQuality.TwoK60,
        new WallpaperHostFacts(8, 32 * GiB, false, false, false, false, GpuAccelerated: false, 3840, 2160),
        enabledByUser: true);
    Assert(noGpu.Quality == WallpaperQuality.FullHd30, "no hardware decode means the lowest tier");
    Assert(noGpu.Notes[0].Contains("硬件解码"), "and the note names the missing decoder");

    var smallScreen = WallpaperPolicy.Decide(WallpaperQuality.Ultra4K60, Host(screenHeight: 1080), enabledByUser: true);
    Assert(smallScreen.Quality == WallpaperQuality.FullHd30,
        "a 1080p panel does not decode 4K for nothing");
    Assert(smallScreen.Notes[0].Contains("屏幕"), "the note mentions the screen");

    var disabled = WallpaperPolicy.Decide(WallpaperQuality.Ultra4K60, Host(), enabledByUser: false);
    Assert(!disabled.ShouldPlay && disabled.Pause == WallpaperPauseReason.DisabledByUser,
        "a disabled wallpaper does not play, whatever the machine can do");
}

// ---- 4. A paused plan says so in the user's words ----
{
    var plan = WallpaperPolicy.Decide(WallpaperQuality.TwoK60, Host(fullscreen: true), enabledByUser: true);
    Assert(!plan.ShouldPlay, "a full-screen app means no playback");
    Assert(plan.Describe().Contains("全屏"), "the description names the full-screen app");
    Assert(plan.Describe().Contains("2K"), "and still reports the tier it would use");

    Assert(WallpaperPauseReason.SessionLocked.Describe().Contains("锁屏"), "a locked session is described as locked");
    Assert(WallpaperPauseReason.OnBattery.Describe().Contains("电池"), "battery is described as battery");
}

// ---- 5. Files are judged by container before they are ever played ----
{
    var root = Path.Combine(Path.GetTempPath(), "wp-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        Assert(!WallpaperMedia.CheckFile(null, 0).Acceptable, "no file is a refusal");
        Assert(WallpaperMedia.CheckFile(Path.Combine(root, "missing.mp4"), 0).Message.Contains("不存在"),
            "a missing file says it is missing");

        var avi = Path.Combine(root, "clip.avi");
        File.WriteAllBytes(avi, new byte[16]);
        var aviVerdict = WallpaperMedia.CheckFile(avi, 16);
        Assert(!aviVerdict.Acceptable, "an unsupported container is refused");
        Assert(aviVerdict.Message.Contains("不会替你装解码器"), "the refusal says we will not install codecs");
        Assert(aviVerdict.Message.Contains("mp4"), "and suggests a container that works");

        var huge = Path.Combine(root, "huge.mp4");
        File.WriteAllBytes(huge, new byte[16]);
        var tooBig = WallpaperMedia.CheckFile(huge, WallpaperMedia.MaxBytes + 1);
        Assert(!tooBig.Acceptable && tooBig.Message.Contains("上限"), "an oversized file is refused with the limit");

        var good = Path.Combine(root, "good.MP4");
        File.WriteAllBytes(good, new byte[16]);
        var goodVerdict = WallpaperMedia.CheckFile(good, 16);
        Assert(goodVerdict.Acceptable, "an mp4 is allowed to reach the decoder");
        Assert(goodVerdict.Container == "mp4", "the container is lowercased");

        // The decoder's answer is what actually decides.
        Assert(!WallpaperMedia.FromDecode(goodVerdict, null, 0, 0, 0, 0).Acceptable,
            "a file the decoder cannot open is refused");
        var hevcOnly = WallpaperMedia.FromDecode(goodVerdict, "mpeg4", 1920, 1080, 30, 10);
        Assert(!hevcOnly.Acceptable && hevcOnly.Message.Contains("mpeg4"),
            "a codec outside the container's list is refused by name");

        var playable = WallpaperMedia.FromDecode(goodVerdict, "h264", 1920, 1080, 30, 20);
        Assert(playable.Acceptable, "an H.264 MP4 with real dimensions is accepted");
        Assert(playable.Describe().Contains("1920×1080"), "the verdict reports the real resolution");
        Assert(playable.Describe().Contains("20 秒"), "and the real duration");
    }
    finally
    {
        try { Directory.Delete(root, recursive: true); } catch { }
    }
}

// ---- 6. The library only ever contains what the user imported, and remembers the selection ----
{
    var root = Path.Combine(Path.GetTempPath(), "wpl-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        var library = new WallpaperLibrary(root);
        var source = Path.Combine(root, "mine.mp4");
        File.WriteAllBytes(source, new byte[32]);

        var imported = library.Import(source);
        Assert(File.Exists(imported), "an imported file is copied into the library");
        Assert(Path.GetFileName(imported).StartsWith("wallpaper-"), "under a name the library owns");
        Assert(File.Exists(source), "the original file is left where the user put it");

        Assert(library.Files().Count == 1, "the library lists the imported file");
        Assert(library.Files()[0] == imported, "and lists nothing it did not import");

        library.Select(imported, WallpaperQuality.TwoK60, enabled: true);
        var selection = library.Load();
        Assert(selection.Path == imported, "the selection round-trips");
        Assert(selection.Quality == WallpaperQuality.TwoK60, "the tier round-trips");
        Assert(selection.Enabled, "the enabled flag round-trips");

        File.WriteAllText(library.SelectionPath, "{ this is not json");
        Assert(!library.Load().Enabled, "a broken selection file means no wallpaper, not a crash");

        var bad = Path.Combine(root, "bad.avi");
        File.WriteAllBytes(bad, new byte[8]);
        var refused = false;
        try { library.Import(bad); } catch (InvalidOperationException) { refused = true; }
        Assert(refused, "importing an unsupported file throws with the reason");

        var removed = library.Clear();
        Assert(removed == 1, "clearing removes the imported file");
        Assert(library.Files().Count == 0, "and the library is empty");
        Assert(!File.Exists(library.SelectionPath), "the selection file goes too");
        Assert(File.Exists(source), "clearing never touches a file the user put there");
    }
    finally
    {
        try { Directory.Delete(root, recursive: true); } catch { }
    }
}

Console.WriteLine($"All {checks} wallpaper checks passed.");
return 0;