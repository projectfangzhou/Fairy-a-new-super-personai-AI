using Android.App;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using FairyAI_Android.Services;
using FairyAI_Android.Services.Theme;

namespace FairyAI_Android;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private const int PermissionRequestCode = 1001;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        RequestRequiredPermissions();

        // 状态栏与导航栏跟着主题走：纸是浅底，图标要变深；墨是深底，图标要保持浅。
        // 不做这一步，浅色主题下会留一条 #191714 的深色状态栏压在暖白页面上。
        ApplySystemBars(ThemeManager.Current);
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    protected override void OnDestroy()
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        base.OnDestroy();
    }

    private void OnThemeChanged(FairyTheme theme) => ApplySystemBars(theme);

    private void ApplySystemBars(FairyTheme theme)
    {
        if (Window is null) return;

        void Work()
        {
            try
            {
                var color = Android.Graphics.Color.ParseColor(FairyThemeInfo.BackgroundHex(theme));

#pragma warning disable CA1422 // API 35 起由系统 edge-to-edge 接管，minSdk 24–34 上仍然生效
                Window!.SetStatusBarColor(color);
                Window.SetNavigationBarColor(color);
#pragma warning restore CA1422

                var controller = WindowCompat.GetInsetsController(Window, Window.DecorView);
                if (controller is null) return;

                // 浅色底 → 深色图标（true）；深色底 → 浅色图标（false）。
                var darkIcons = FairyThemeInfo.IsLight(theme);
                controller.AppearanceLightStatusBars = darkIcons;
                controller.AppearanceLightNavigationBars = darkIcons;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"System bar theming failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void Dispatch()
        {
            if (MainThread.IsMainThread) Work();
            else MainThread.BeginInvokeOnMainThread(Work);
        }

        Dispatch();
    }

    private void RequestRequiredPermissions()
    {
        var permissionsNeeded = new List<string>();

        // Microphone
        if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.RecordAudio) != Permission.Granted)
            permissionsNeeded.Add(Android.Manifest.Permission.RecordAudio);

        // Notifications (Android 13+)
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.PostNotifications) != Permission.Granted)
                permissionsNeeded.Add(Android.Manifest.Permission.PostNotifications);
        }

        // Bluetooth (Android 12+)
        if (Build.VERSION.SdkInt >= BuildVersionCodes.S)
        {
            if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.BluetoothConnect) != Permission.Granted)
                permissionsNeeded.Add(Android.Manifest.Permission.BluetoothConnect);
            if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.BluetoothScan) != Permission.Granted)
                permissionsNeeded.Add(Android.Manifest.Permission.BluetoothScan);
        }

        if (permissionsNeeded.Count > 0)
        {
            ActivityCompat.RequestPermissions(this, permissionsNeeded.ToArray(), PermissionRequestCode);
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (requestCode == PermissionRequestCode)
        {
            for (int i = 0; i < permissions.Length; i++)
            {
                if (grantResults[i] == Permission.Denied)
                {
                    System.Diagnostics.Debug.WriteLine($"Permission denied: {permissions[i]}");
                }
            }
        }
    }
}
