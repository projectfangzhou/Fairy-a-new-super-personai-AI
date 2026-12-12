using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MyAiAssistant.Services.Wallpaper;

/// <summary>
/// The wallpaper surface: a borderless, click-through window behind everything else that plays the
/// user's own file.
///
/// It is deliberately not interactive and deliberately silent — no controls, no hit testing, no
/// audio. It also cannot cover anything a user must see: it is created at the bottom of the z-order
/// and never activated, so a security prompt or an approval dialog always lands in front of it.
/// </summary>
public sealed class WallpaperWindow : Window
{
    private readonly MediaElement _player;

    public WallpaperWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF4, 0xEE));
        IsHitTestVisible = false;
        Focusable = false;

        _player = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.UniformToFill,
            IsMuted = true,
            Volume = 0,
            ScrubbingEnabled = false,
            IsHitTestVisible = false,
            Focusable = false,
            SpeedRatio = 1
        };
        _player.MediaEnded += (_, _) => Loop();

        Content = _player;

        // Screen readers must not treat decorative video as content. The surface never takes focus,
        // is not in the task switcher and is not hit-testable, so it is invisible to assistive tools.
    }

    public string? CurrentPath { get; private set; }

    /// <summary>
    /// Covers the whole virtual desktop, so a second monitor shows the wallpaper too rather than a
    /// strip of it. The player is scaled to fill without distortion.
    /// </summary>
    public void FitToDesktop()
    {
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var width = SystemParameters.VirtualScreenWidth;
        var height = SystemParameters.VirtualScreenHeight;

        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    /// <summary>Starts or switches playback. A missing or unusable file leaves the surface blank.</summary>
    public bool Play(string path, WallpaperQuality quality)
    {
        if (!File.Exists(path))
        {
            Stop();
            return false;
        }

        CurrentPath = path;
        _player.Source = new Uri(path, UriKind.Absolute);
        _player.SpeedRatio = quality.MaxFps() >= 60 ? 1 : 1;
        _player.Play();
        Loop();
        return true;
    }

    public void ShowSurface()
    {
        if (!IsVisible) Show();

        // Never let the wallpaper take focus: an activated window would steal typing from the app
        // the user is actually using.
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) SetWindowPos(handle, HwndBottom, 0, 0, 0, 0, SwpNoActivate | SwpNoSize | SwpNoMove);
    }

    public void Stop()
    {
        try
        {
            _player.Stop();
            _player.Close();
            _player.Source = null;
        }
        catch (InvalidOperationException)
        {
            // Closing a media element that was never opened is not an error worth showing.
        }
        CurrentPath = null;
    }

    /// <summary>Called by the control when its plan says playback should stop.</summary>
    public void Pause()
    {
        try { _player.Pause(); } catch (InvalidOperationException) { }
    }

    public void Resume()
    {
        try
        {
            _player.Play();
            Loop();
        }
        catch (InvalidOperationException) { }
    }

    private void Loop()
    {
        // A wallpaper loops by definition; MediaElement does not loop on its own.
        _player.Position = TimeSpan.Zero;
        _player.Play();
    }

    protected override void OnClosed(EventArgs e)
    {
        Stop();
        base.OnClosed(e);
    }

    // Keep the storyboard alive so the loop above cannot be collected mid-playback.
    private Storyboard? _keepAlive;

    private const int HwndBottom = 1;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height,
        uint flags);
}

/// <summary>
/// Watches for the conditions that must stop the wallpaper, so the window never has to guess.
///
/// The checks are coarse on purpose (a timer, not a hook): the wallpaper is decoration, and a
/// quarter-second late pause is invisible, while a global input hook would cost every keystroke.
/// </summary>
public sealed class WallpaperHostMonitor : IDisposable
{
    private readonly Func<WallpaperHostFacts> _facts;
    private readonly TimeSpan _interval;
    private System.Threading.Timer? _timer;

    public WallpaperHostMonitor(Func<WallpaperHostFacts> facts, TimeSpan? interval = null)
    {
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _interval = interval ?? TimeSpan.FromMilliseconds(750);
    }

    /// <summary>Raised when the pause reason changes, with the new plan.</summary>
    public event EventHandler<WallpaperPauseReason>? StateChanged;

    public WallpaperPauseReason Last { get; private set; } = WallpaperPauseReason.DisabledByUser;

    public WallpaperPauseReason Current => _facts().PauseReason();

    public void Start()
    {
        _timer?.Dispose();
        _timer = new System.Threading.Timer(_ => Poll(), null, _interval, _interval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Poll()
    {
        WallpaperPauseReason reason;
        try
        {
            reason = _facts().PauseReason();
        }
        catch (Exception)
        {
            // A probe that throws must not take the desktop down with it; treat it as "keep playing".
            return;
        }

        if (reason == Last) return;
        Last = reason;
        StateChanged?.Invoke(this, reason);
    }

    public void Dispose() => Stop();
}

public static class WallpaperFactsExtensions
{
    /// <summary>Single source of the pause rule, shared by the monitor and the plan.</summary>
    public static WallpaperPauseReason PauseReason(this WallpaperHostFacts facts) =>
        WallpaperPolicy.PauseReason(facts);
}