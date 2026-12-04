namespace MyAiAssistant.Services.Sandbox;

/// <summary>
/// Everything the probe needs to know about the host, behind an interface so the unhappy paths
/// (no VirtualBox, virtualisation off, small machine) can be exercised without the real machine
/// having to be small or broken.
/// </summary>
public interface ISandboxHost
{
    /// <summary>Full path to VBoxManage.exe, or null when VirtualBox is not installed.</summary>
    string? FindVBoxManage();

    /// <summary>Intel VT-x / AMD-V enabled in firmware. False also covers "the CPU has no such feature".</summary>
    bool FirmwareVirtualizationEnabled { get; }

    int LogicalProcessors { get; }

    long TotalPhysicalMemoryBytes { get; }

    long FreeDiskBytes { get; }
}

/// <summary>
/// What "this machine can host a VM" means, in numbers. Deliberately conservative: a Sandbox E VM is
/// useless if it leaves the host without resources, so two cores and a few GB stay with the host.
/// </summary>
public sealed record SandboxLimits(
    int MinLogicalProcessors = 4,
    long MinTotalMemoryBytes = 8L * 1024 * 1024 * 1024,
    long MinFreeDiskBytes = 20L * 1024 * 1024 * 1024)
{
    public static SandboxLimits Default { get; } = new();
}

public enum SandboxStatus
{
    Ready,

    /// <summary>VBoxManage.exe was not found: we tell the user where to get VirtualBox and stop.</summary>
    VirtualBoxMissing,

    /// <summary>Firmware virtualisation is off (or absent).</summary>
    VirtualizationDisabled,

    NotEnoughCpu,
    NotEnoughMemory,
    NotEnoughDisk,
}

public sealed record SandboxRequirement(string Code, bool Satisfied, string Message);

/// <summary>
/// The verdict plus the reasoning and the user's next step. Every field here is meant to be shown
/// verbatim: a blocked Sandbox E must explain itself instead of greying a button out.
/// </summary>
public sealed record SandboxEnvironmentReport(
    SandboxStatus Status,
    bool CanRunVirtualMachines,
    string? VBoxManagePath,
    IReadOnlyList<SandboxRequirement> Requirements,
    IReadOnlyList<string> Remedy)
{
    public IReadOnlyList<SandboxRequirement> Unmet =>
        Requirements.Where(r => !r.Satisfied).ToArray();

    public string Summary => Status switch
    {
        SandboxStatus.Ready => "宿主条件满足，可以创建 Sandbox E 虚拟机。",
        SandboxStatus.VirtualBoxMissing => "没有检测到 VirtualBox，Sandbox E 无法启动。",
        SandboxStatus.VirtualizationDisabled => "硬件虚拟化没有开启，虚拟机无法运行。",
        SandboxStatus.NotEnoughCpu => "CPU 核心数不足，虚拟机起来也会把宿主拖死。",
        SandboxStatus.NotEnoughMemory => "物理内存不足，虚拟机起来也会把宿主拖死。",
        SandboxStatus.NotEnoughDisk => "磁盘剩余空间不足，装不下客体系统。",
        _ => Status.ToString(),
    };
}

public static class SandboxProbe
{
    /// <summary>Oracle's own download page. We point at it and never fetch from it on the user's behalf.</summary>
    public const string VirtualBoxDownloadUrl = "https://www.virtualbox.org/wiki/Downloads";

    /// <summary>Not a capability we have or want: no Extension Pack, no redistribution.</summary>
    public const bool UsesExtensionPack = false;

    public static SandboxEnvironmentReport Inspect(ISandboxHost host, SandboxLimits? limits = null)
    {
        var caps = limits ?? SandboxLimits.Default;
        var requirements = new List<SandboxRequirement>();
        var remedy = new List<string>();

        var vbox = host.FindVBoxManage();
        requirements.Add(new SandboxRequirement("virtualbox.present", vbox is not null,
            vbox is not null
                ? $"已找到 VBoxManage：{vbox}"
                : "没有找到 VBoxManage.exe（VirtualBox 官方命令行）。"));
        if (vbox is null)
        {
            remedy.Add($"请从 Oracle 官方渠道下载并安装 VirtualBox：{VirtualBoxDownloadUrl} 。" +
                       "仙灵不会自动安装，也不会静默下载安装包。");
            remedy.Add("装完后重新打开仙灵即可，无需其他配置；仙灵只使用 VirtualBox 基础包与 Guest Additions，不使用也不分发 Extension Pack。");
        }

        var virtualization = host.FirmwareVirtualizationEnabled;
        requirements.Add(new SandboxRequirement("cpu.virtualization", virtualization,
            virtualization
                ? "处理器报告固件已开启硬件虚拟化（Intel VT-x / AMD-V）。"
                : "处理器没有报告固件开启硬件虚拟化（Intel VT-x / AMD-V）。"));

        if (!virtualization)
        {
            remedy.Add("请重启进入 BIOS/UEFI，找到 Intel Virtualization Technology / Intel VT-x（AMD 平台是 SVM Mode / AMD-V）并启用；" +
                       "不同主板菜单位置不一样，通常在 Advanced 或 CPU Configuration 下。");
            remedy.Add("注意：这条结论来自处理器特性位。如果系统启用了 Hyper-V、WSL2 或「内存完整性/VBS」，这个位也可能读作未开启——" +
                       "那就先在 Windows 的「启用或关闭 Windows 功能」里确认 Hyper-V 状态，再决定要不要改 BIOS。");
            remedy.Add("如果 BIOS 里找不到该选项，说明这台机器或这个 CPU 不支持硬件虚拟化，Sandbox E 无法在此设备上使用。");
            remedy.Add("仙灵不会代替用户修改 BIOS/UEFI 设置。");
        }

        var cores = host.LogicalProcessors;
        var enoughCores = cores >= caps.MinLogicalProcessors;
        requirements.Add(new SandboxRequirement("host.cpu", enoughCores,
            enoughCores
                ? $"逻辑处理器 {cores} 个，满足至少 {caps.MinLogicalProcessors} 个的要求。"
                : $"逻辑处理器只有 {cores} 个，低于最低要求 {caps.MinLogicalProcessors} 个（要给宿主留出余量）。"));

        var memory = host.TotalPhysicalMemoryBytes;
        var enoughMemory = memory >= caps.MinTotalMemoryBytes;
        requirements.Add(new SandboxRequirement("host.memory", enoughMemory,
            enoughMemory
                ? $"物理内存 {Gigabytes(memory)}，满足至少 {Gigabytes(caps.MinTotalMemoryBytes)} 的要求。"
                : $"物理内存只有 {Gigabytes(memory)}，低于最低要求 {Gigabytes(caps.MinTotalMemoryBytes)}。"));

        var disk = host.FreeDiskBytes;
        var enoughDisk = disk >= caps.MinFreeDiskBytes;
        requirements.Add(new SandboxRequirement("host.disk", enoughDisk,
            enoughDisk
                ? $"磁盘可用空间 {Gigabytes(disk)}，满足至少 {Gigabytes(caps.MinFreeDiskBytes)} 的要求。"
                : $"磁盘可用空间只有 {Gigabytes(disk)}，低于最低要求 {Gigabytes(caps.MinFreeDiskBytes)}。"));

        if (!enoughCores)
            remedy.Add($"这台机器只有 {cores} 个逻辑处理器。需要一个至少有 {caps.MinLogicalProcessors} 个逻辑处理器的宿主，" +
                       "否则虚拟机会把宿主一起拖慢。");
        if (!enoughMemory)
            remedy.Add($"这台机器只有 {Gigabytes(memory)} 物理内存。请先腾出内存（关闭常驻程序）或换一台内存更大的机器，" +
                       $"Sandbox E 需要至少 {Gigabytes(caps.MinTotalMemoryBytes)}。");
        if (!enoughDisk)
            remedy.Add($"磁盘只剩 {Gigabytes(disk)}。请清理出至少 {Gigabytes(caps.MinFreeDiskBytes)} 空间——" +
                       "Ubuntu 与 Windows 11 客体系统本身就要占掉十几个 GB。");

        var status = vbox is null ? SandboxStatus.VirtualBoxMissing
            : !virtualization ? SandboxStatus.VirtualizationDisabled
            : !enoughCores ? SandboxStatus.NotEnoughCpu
            : !enoughMemory ? SandboxStatus.NotEnoughMemory
            : !enoughDisk ? SandboxStatus.NotEnoughDisk
            : SandboxStatus.Ready;

        return new SandboxEnvironmentReport(status, status == SandboxStatus.Ready, vbox, requirements, remedy);
    }

    private static string Gigabytes(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";
}
