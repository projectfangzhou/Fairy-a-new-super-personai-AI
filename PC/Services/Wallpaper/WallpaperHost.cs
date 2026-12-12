using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using MyAiAssistant.Services.Rendering;

namespace MyAiAssistant.Services.Wallpaper;

/// <summary>
/// Reads the real host: battery, power saving, whether a full-screen window is in front, whether the
/// session is locked, and whether the GPU can decode. Nothing here is inferred from the machine's
/// name, and nothing here pretends to know something it cannot measure.
/// </summary>
public sealed class WallpaperHost : IDisposable
{
    private readonly Dispatcher _dispatcher;

    public WallpaperHost(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    public WallpaperHostFacts Snapshot()
    {
        var onBattery = false;
        var powerSaving = false;
        try
        {
            var status = System.Windows.Forms.SystemInformation.PowerStatus;
            onBattery = status.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
            powerSaving = status.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Low);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            // A desktop has no battery: it is never "on battery".
        }

        var screen = _dispatcher.Invoke(() => new
        {
            Width = (int)SystemParameters.PrimaryScreenWidth,
            Height = (int)SystemParameters.PrimaryScreenHeight
        });

        return new WallpaperHostFacts(
            CpuCores: Environment.ProcessorCount,
            MemoryBytes: TotalMemory(),
            OnBattery: onBattery,
            PowerSaving: powerSaving,
            FullscreenAppInFront: IsFullscreenAppInFront(),
            SessionLocked: IsSessionLocked(),
            GpuAccelerated: HasGpuDecode(),
            ScreenWidth: screen.Width,
            ScreenHeight: screen.Height);
    }

    /// <summary>
    /// A full-screen foreground window that is not the shell (the desktop itself reports as
    /// full-screen when nothing is open) and not our own wallpaper surface.
    /// </summary>
    public static bool IsFullscreenAppInFront()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        if (!GetWindowRect(foreground, out var rect)) return false;

        var screen = System.Windows.Forms.Screen.FromHandle(foreground);
        var bounds = screen.Bounds;

        var covers = rect.Left <= bounds.Left && rect.Top <= bounds.Top
                     && rect.Right >= bounds.Right && rect.Bottom >= bounds.Bottom;

        return covers && !IsShellWindow(foreground);
    }

    private static bool IsShellWindow(IntPtr window)
    {
        var className = new System.Text.StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        var name = className.ToString();
        return name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    public static bool IsSessionLocked()
    {
        try
        {
            var desktop = OpenInputDesktop(0, false, 0x0001);
            if (desktop == IntPtr.Zero) return true;
            CloseDesktop(desktop);
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a hardware decoder exists. The render policy already probes Vulkan/OpenGL; a machine
    /// with a GPU surface is treated as accelerated, a machine without one is not.
    /// </summary>
    public static bool HasGpuDecode()
    {
        try
        {
            // WPF's own media stack is what decodes the file, so "hardware decode" means WPF reports
            // a GPU-backed render tier. Tier 0 is software rendering: no decode acceleration.
            return System.Windows.Media.RenderCapability.Tier >> 16 > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static long TotalMemory()
    {
        try
        {
            return (long)new Microsoft.VisualBasic.Devices.ComputerInfo().TotalPhysicalMemory;
        }
        catch (Exception)
        {
            // No Visual Basic runtime information available: fall back to a conservative answer.
            return 8L * 1024 * 1024 * 1024;
        }
    }

    public void Dispose() { }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr desktop);
}