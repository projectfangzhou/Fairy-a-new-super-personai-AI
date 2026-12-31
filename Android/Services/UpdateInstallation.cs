namespace FairyAI_Android.Services;

public enum UpdateInstallStatus
{
    /// <summary>The system package installer was opened on top of the app; the user still has to confirm.</summary>
    Started,
    /// <summary>Android 8+ requires "install unknown apps" for this app; the relevant settings screen was opened.</summary>
    NeedsUnknownSourcesPermission,
    /// <summary>No package installer activity could handle the APK intent.</summary>
    NoInstaller,
    /// <summary>The verified APK is no longer staged; download it again.</summary>
    FileMissing,
    Failed,
}

public sealed record UpdateInstallResult(UpdateInstallStatus Status, string Message);

/// <summary>
/// Hands a verified APK to the platform's installer. This exists as a seam because Android cannot
/// install silently: there is no code path here that installs without the system installer's own
/// confirmation screen, and the user must have allowed "install unknown apps" first.
/// </summary>
public interface IUpdateInstaller
{
    UpdateInstallResult Install(string apkPath);
}

/// <summary>Non-Android target fallback: the app builds for it, but in-app APK installation does not exist.</summary>
public sealed class UnsupportedUpdateInstaller : IUpdateInstaller
{
    public UpdateInstallResult Install(string apkPath) =>
        new(UpdateInstallStatus.Failed, "当前平台不支持应用内安装更新。");
}
