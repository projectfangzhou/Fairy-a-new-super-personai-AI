#if ANDROID
using Android.Content;
using Android.Provider;
using AndroidFileProvider = AndroidX.Core.Content.FileProvider;
using Application = Android.App.Application;

namespace FairyAI_Android.Services;

/// <summary>
/// Opens Android's system package installer for a verified APK.
///
/// There is deliberately no silent-install path: Android does not grant ordinary apps that power.
/// The APK is exposed through androidx FileProvider (authority ${applicationId}.fileprovider, paths
/// in Platforms/Android/Resources/xml/file_paths.xml == AppData/updates/), and the system installer
/// still verifies the APK's release signature and asks the user to confirm.
/// </summary>
public sealed class AndroidUpdateInstaller : IUpdateInstaller
{
    public const string ApkMimeType = "application/vnd.android.package-archive";
    public const string FileProviderAuthoritySuffix = ".fileprovider";

    public UpdateInstallResult Install(string apkPath)
    {
        try
        {
            var context = Application.Context;
            var packageManager = context.PackageManager;
            if (packageManager is null)
                return new(UpdateInstallStatus.Failed, "系统包管理器不可用，无法安装更新。");
            if (string.IsNullOrWhiteSpace(apkPath) || !File.Exists(apkPath))
                return new(UpdateInstallStatus.FileMissing, "更新安装包不存在，请重新下载后再安装。");

            // Android 8 (API 26) introduced the per-app "install unknown apps" permission.
            if (OperatingSystem.IsAndroidVersionAtLeast(26) && !packageManager.CanRequestPackageInstalls())
                return OpenUnknownSourcesSettings(context);

            var authority = context.PackageName + FileProviderAuthoritySuffix;
            Android.Net.Uri? uri;
            try
            {
                uri = AndroidFileProvider.GetUriForFile(context, authority, new Java.IO.File(apkPath));
            }
            catch (Exception ex)
            {
                return new(UpdateInstallStatus.Failed,
                    "无法生成安装包的安全访问地址，请重新下载后再试（" + ex.GetType().Name + "）。");
            }
            if (uri is null)
                return new(UpdateInstallStatus.Failed, "无法生成安装包的安全访问地址，请重新下载后再试。");

            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, ApkMimeType);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
            // Some Android versions only propagate the read grant through ClipData, not the data URI.
            intent.ClipData = ClipData.NewRawUri("update", uri);

            try
            {
                context.StartActivity(intent);
                return new(UpdateInstallStatus.Started, "已打开系统安装器，请按系统提示确认安装。");
            }
            catch (ActivityNotFoundException)
            {
                return new(UpdateInstallStatus.NoInstaller,
                    "没有找到可用的系统安装器，无法安装更新。请确认系统未禁用安装器组件后重试。");
            }
            catch (Java.Lang.SecurityException)
            {
                return new(UpdateInstallStatus.Failed,
                    "系统拒绝了安装请求，请检查「安装未知应用」权限后重试。");
            }
        }
        catch (ActivityNotFoundException)
        {
            return new(UpdateInstallStatus.NoInstaller, "没有找到可用的系统安装器，无法安装更新。");
        }
        catch (Exception ex)
        {
            return new(UpdateInstallStatus.Failed, "打开系统安装器失败：" + ex.GetType().Name + "。");
        }
    }

    /// <summary>
    /// Sends the user to "install unknown apps" for this app. Falls back to the app's details page
    /// when a vendor ROM does not expose the direct screen. Never claims the permission was granted.
    /// </summary>
    private static UpdateInstallResult OpenUnknownSourcesSettings(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return new(UpdateInstallStatus.NeedsUnknownSourcesPermission,
                "请在系统设置中允许安装未知来源应用后，再点「安装更新」。Android 不允许应用静默安装。");

        var packageUri = Android.Net.Uri.Parse("package:" + context.PackageName);
        try
        {
            var manage = new Intent(Settings.ActionManageUnknownAppSources, packageUri);
            manage.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(manage);
            return new(UpdateInstallStatus.NeedsUnknownSourcesPermission,
                "Android 需要你允许「仙灵」安装未知应用。已打开系统设置，请打开该开关后返回，再点「安装更新」继续。Android 不允许应用静默安装。");
        }
        catch (Exception)
        {
            // Fall through to the app details page on ROMs without the direct screen.
        }

        try
        {
            var details = new Intent(Settings.ActionApplicationDetailsSettings, packageUri);
            details.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(details);
            return new(UpdateInstallStatus.NeedsUnknownSourcesPermission,
                "Android 需要你允许「仙灵」安装未知应用。已打开应用设置，请允许后返回，再点「安装更新」继续。Android 不允许应用静默安装。");
        }
        catch (Exception)
        {
            return new(UpdateInstallStatus.NeedsUnknownSourcesPermission,
                "Android 需要你允许「仙灵」安装未知应用：请到 系统设置 → 应用 → 特殊应用权限 → 安装未知应用 中打开，再回来点「安装更新」。Android 不允许应用静默安装。");
        }
    }
}
#endif
