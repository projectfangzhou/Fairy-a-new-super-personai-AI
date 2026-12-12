using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace MyAiAssistant.Services.Wallpaper;

/// <summary>
/// Ties the pieces together: the library decides what may be played, the policy decides the tier
/// and whether to play at all, the window does the playing, and the monitor stops it when the
/// desktop needs the GPU back.
///
/// The control never runs on its own. A wallpaper is something the user turned on, for a file they
/// imported themselves.
/// </summary>
public sealed class WallpaperControl : IDisposable
{
    private readonly WallpaperLibrary _library;
    private readonly WallpaperHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly Func<WallpaperHostFacts> _facts;
    private WallpaperWindow? _window;
    private WallpaperHostMonitor? _monitor;
    private WallpaperPlan _plan = new(WallpaperQuality.FullHd30, WallpaperPauseReason.DisabledByUser, Array.Empty<string>());

    public WallpaperControl(WallpaperLibrary? library = null, WallpaperHost? host = null,
        Func<WallpaperHostFacts>? facts = null)
    {
        _library = library ?? new WallpaperLibrary();
        _host = host ?? new WallpaperHost(Dispatcher.CurrentDispatcher);
        _dispatcher = Dispatcher.CurrentDispatcher;
        _facts = facts ?? (() => _host.Snapshot());
    }

    public WallpaperLibrary Library => _library;

    public WallpaperPlan Plan => _plan;

    public bool Running => _window is not null && _window.IsVisible;

    public WallpaperSelection Selection => _library.Load();

    public WallpaperHostFacts Facts => _facts();

    /// <summary>Live host facts, for the settings page to show what the policy saw.</summary>
    public WallpaperPlan Evaluate(WallpaperQuality requested, bool enabled) =>
        WallpaperPolicy.Decide(requested, _facts(), enabled);

    /// <summary>
    /// Imports a file and switches to it. A rejection throws with the sentence to show: this is the
    /// only place a file enters the library, so a bad file can never reach the player.
    /// </summary>
    public WallpaperSelection Import(string path, WallpaperQuality quality)
    {
        var copied = _library.Import(path);
        _library.Select(copied, quality, enabled: true);
        Apply();
        return _library.Load();
    }

    public void SetQuality(WallpaperQuality quality)
    {
        var selection = _library.Load();
        _library.Select(selection.Path, quality, selection.Enabled);
        Apply();
    }

    public void SetEnabled(bool enabled)
    {
        var selection = _library.Load();
        _library.Select(selection.Path, selection.Quality, enabled);
        Apply();
    }

    /// <summary>
    /// Starts, stops or reconfigures from the saved selection. Everything happens on the UI thread
    /// because a window belongs to it.
    /// </summary>
    public void Apply()
    {
        if (_dispatcher.CheckAccess()) ApplyCore();
        else _dispatcher.BeginInvoke(new Action(ApplyCore));
    }

    private void ApplyCore()
    {
        var selection = _library.Load();
        _plan = WallpaperPolicy.Decide(selection.Quality, _facts(), selection.Enabled);

        if (!selection.Enabled || string.IsNullOrWhiteSpace(selection.Path))
        {
            StopCore();
            _plan = new WallpaperPlan(selection.Quality, WallpaperPauseReason.DisabledByUser, _plan.Notes);
            return;
        }

        if (!File.Exists(selection.Path))
        {
            StopCore();
            _plan = new WallpaperPlan(selection.Quality, WallpaperPauseReason.DisabledByUser,
                new[] { "找不到导入的视频文件，可能被删掉了" });
            return;
        }

        if (!_plan.ShouldPlay)
        {
            StopCore();
            return;
        }

        if (_window is null)
        {
            _window = new WallpaperWindow();
            _window.FitToDesktop();
            _window.Play(selection.Path!, _plan.Quality);
            _window.ShowSurface();
        }
        else if (_window.CurrentPath != selection.Path)
        {
            _window.Play(selection.Path!, _plan.Quality);
        }

        _window.FitToDesktop();
        _window.ShowSurface();
        _window.Resume();

        if (_monitor is null)
        {
            _monitor = new WallpaperHostMonitor(_facts);
            _monitor.StateChanged += OnHostStateChanged;
            _monitor.Start();
        }
    }

    private void OnHostStateChanged(object? sender, WallpaperPauseReason reason)
    {
        if (_dispatcher.CheckAccess()) ReactToHost(reason);
        else _dispatcher.BeginInvoke(new Action(() => ReactToHost(reason)));
    }

    private void ReactToHost(WallpaperPauseReason reason)
    {
        var selection = _library.Load();
        _plan = WallpaperPolicy.Decide(selection.Quality, _facts(), selection.Enabled);

        if (reason == WallpaperPauseReason.None && _plan.ShouldPlay)
        {
            if (_window is null) { ApplyCore(); return; }
            _window.Resume();
            return;
        }

        // Paused, not destroyed: the file is still selected, so it resumes by itself when the
        // full-screen app closes or the session unlocks.
        _window?.Pause();
    }

    /// <summary>Stops playback and closes the surface; the selection is kept.</summary>
    public void Stop()
    {
        if (_dispatcher.CheckAccess()) StopCore();
        else _dispatcher.BeginInvoke(new Action(StopCore));
    }

    private void StopCore()
    {
        _monitor?.Dispose();
        _monitor = null;

        if (_window is null) return;
        try
        {
            _window.Stop();
            _window.Close();
        }
        catch (InvalidOperationException) { }
        _window = null;
    }

    /// <summary>Removes the imported files and turns the feature off.</summary>
    public int Clear()
    {
        StopCore();
        _library.Select(null, WallpaperQuality.FullHd30, false);
        return _library.Clear();
    }

    public string Describe()
    {
        var selection = _library.Load();
        if (!selection.Enabled) return "动态壁纸：已关闭";
        if (string.IsNullOrWhiteSpace(selection.Path)) return "动态壁纸：已开启，但还没选文件";
        return $"动态壁纸：{Path.GetFileName(selection.Path)} · {_plan.Describe()}";
    }

    public void Dispose()
    {
        StopCore();
        _host.Dispose();
    }
}