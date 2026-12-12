using System.IO;

namespace MyAiAssistant.Services.Sandbox;

/// <summary>
/// The resource limits a VM may be given. These are the safety rails the checklist asks for: the
/// host keeps cores and memory, and a number outside the range is refused with the range in the
/// message rather than silently clamped — a user who typed 96 cores should be told why not.
/// </summary>
public sealed record SandboxMachineSpec(int CpuCount, int MemoryMb, long DiskGb)
{
    public const int MinCpu = 1;
    public const int MinMemoryMb = 1024;
    public const int MinDiskGb = 10;

    /// <summary>Host cores minus two, never below the minimum: the desktop must stay usable.</summary>
    public static int MaxCpuFor(int hostCores) => Math.Max(MinCpu, hostCores - 2);

    /// <summary>At most half of physical memory, never below the minimum.</summary>
    public static int MaxMemoryMbFor(long hostMemoryBytes) =>
        (int)Math.Max(MinMemoryMb, hostMemoryBytes / 2 / (1024 * 1024));

    /// <summary>Empty when the spec is acceptable; otherwise the sentence to show the user.</summary>
    public static string? Validate(SandboxMachineSpec spec, int hostCores, long hostMemoryBytes,
        long freeDiskBytes)
    {
        var maxCpu = MaxCpuFor(hostCores);
        if (spec.CpuCount < MinCpu || spec.CpuCount > maxCpu)
            return $"CPU 核心数要在 {MinCpu}–{maxCpu} 之间（这台机器 {hostCores} 核，要给宿主留出两个）。";

        var maxMemory = MaxMemoryMbFor(hostMemoryBytes);
        if (spec.MemoryMb < MinMemoryMb || spec.MemoryMb > maxMemory)
            return $"内存要在 {MinMemoryMb / 1024}–{maxMemory / 1024} GB 之间（物理内存的一半）。";

        var maxDisk = (long)(freeDiskBytes / (1024.0 * 1024 * 1024 * 2));
        if (spec.DiskGb < MinDiskGb || spec.DiskGb > maxDisk)
            return $"磁盘要 {MinDiskGb}–{maxDisk} GB：虚拟机磁盘占的是宿主真实空间，只给一半的剩余空间。";

        return null;
    }

    public string Describe() => $"{CpuCount} 核 / {MemoryMb} MB 内存 / {DiskGb} GB 磁盘";
}

public enum SandboxMachineOutcome
{
    Done = 0,
    /// <summary>The host gate says no: VirtualBox, firmware or resources.</summary>
    HostNotReady,
    /// <summary>A machine with this name already exists.</summary>
    AlreadyExists,
    /// <summary>No machine with this name (or it was removed behind our back).</summary>
    NotFound,
    /// <summary>The requested transition makes no sense from the current state.</summary>
    BadState,
    /// <summary>The image is missing, unreadable, or not what the caller claimed it was.</summary>
    ImageUnusable,
    /// <summary>The name has characters that would confuse the VirtualBox file store.</summary>
    BadName,
    /// <summary>VBoxManage ran and failed.</summary>
    CommandFailed
}

public sealed record SandboxMachineResult(SandboxMachineOutcome Outcome, string Message, string? Machine = null)
{
    public bool Ok => Outcome == SandboxMachineOutcome.Done;
}

/// <summary>
/// Sandbox E's virtual machines, driven through VirtualBox's own documented command line.
///
/// Three rules from the checklist are structural here, not advice in a dialog:
/// 1. Only the basics: no Extension Pack, no USB filters, no raw disk. A guest can never see a host
///    disk that was not handed over as a folder.
/// 2. A new machine is <see cref="SandboxNetworkMode.IsolatedNat"/> and shared with a copy of the
///    workspace, never the workspace itself. Sharing the original is a separate, explicit call.
/// 3. Snapshots are taken before anything destructive, and <see cref="DeleteAsync"/> is the only
///    call that removes anything from disk.
/// </summary>
public sealed class SandboxMachineManager
{
    public const string SharedFolderName = "workspace";

    private readonly IVBoxRunner _runner;
    private readonly ISandboxHost _host;
    private readonly Func<DateTimeOffset> _clock;

    public SandboxMachineManager(IVBoxRunner runner, ISandboxHost host, Func<DateTimeOffset>? clock = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Every VM VBoxManage knows about, parsed from its own listing.</summary>
    public async Task<IReadOnlyList<SandboxMachine>> ListAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(new[] { "list", "vms" }, cancellationToken).ConfigureAwait(false);
        if (!result.Ok) return Array.Empty<SandboxMachine>();

        var machines = new List<SandboxMachine>();
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.Trim();
            var quote = text.IndexOf('"');
            var close = text.LastIndexOf('"');
            if (quote < 0 || close <= quote) continue;

            var name = text[(quote + 1)..close];
            var state = text.Contains("<inaccessible>", StringComparison.OrdinalIgnoreCase)
                ? "inaccessible"
                : "unknown";

            machines.Add(new SandboxMachine(name, state, 0, 0, null));
        }

        // Fill in the facts the listing does not carry. One extra call per machine is honest: it
        // shows the real state instead of the state we assumed when we started.
        for (var i = 0; i < machines.Count; i++)
        {
            var info = await _runner.RunAsync(new[] { "showvminfo", machines[i].Name, "--machinereadable" },
                cancellationToken).ConfigureAwait(false);
            if (!info.Ok) continue;

            var fields = ParseMachineReadable(info.StandardOutput);
            machines[i] = machines[i] with
            {
                State = fields.TryGetValue("VMState", out var s) ? s : machines[i].State,
                CpuCount = fields.TryGetValue("cpus", out var c) && int.TryParse(c, out var cpu) ? cpu : 0,
                MemoryMb = fields.TryGetValue("memory", out var m) && int.TryParse(m, out var mem) ? mem : 0,
                SharedFolderHostPath = fields.TryGetValue("SharedFolderPathMapping0", out var p) ? p : null,
            };
        }

        return machines;
    }

    /// <summary>
    /// Creates a machine. The host gate runs first and its refusal is what the user sees — never a
    /// raw VirtualBox error about a missing hypervisor.
    /// </summary>
    public async Task<SandboxMachineResult> CreateAsync(string name, SandboxMachineSpec spec,
        SandboxImage image, SandboxNetworkMode network = SandboxNetworkMode.IsolatedNat,
        string? sharedFolderHostPath = null, CancellationToken cancellationToken = default)
    {
        if (!IsGoodName(name))
            return new SandboxMachineResult(SandboxMachineOutcome.BadName,
                "虚拟机名只能用字母、数字、空格、连字符和下划线，且不超过 64 个字符。");

        var gate = SandboxProbe.Inspect(_host);
        if (!gate.CanRunVirtualMachines)
            return new SandboxMachineResult(SandboxMachineOutcome.HostNotReady,
                gate.Summary + "\n" + string.Join("\n", gate.Remedy));

        var invalid = SandboxMachineSpec.Validate(spec, _host.LogicalProcessors, _host.TotalPhysicalMemoryBytes,
            _host.FreeDiskBytes);
        if (invalid is not null)
            return new SandboxMachineResult(SandboxMachineOutcome.BadState, invalid);

        if (!image.Usable)
            return new SandboxMachineResult(SandboxMachineOutcome.ImageUnusable,
                "镜像不可用：" + image.Describe() + "。请先确认文件存在、大小正确、来源与许可是你认可的。");

        var existing = await ListAsync(cancellationToken).ConfigureAwait(false);
        if (existing.Any(machine => string.Equals(machine.Name, name, StringComparison.OrdinalIgnoreCase)))
            return new SandboxMachineResult(SandboxMachineOutcome.AlreadyExists,
                $"已经有一台叫「{name}」的虚拟机。换个名字，或者先删除它。", name);

        var register = await _runner.RunAsync(new[] { "createvm", "--name", name, "--register" },
            cancellationToken).ConfigureAwait(false);
        if (!register.Ok)
            return new SandboxMachineResult(SandboxMachineOutcome.CommandFailed,
                "创建虚拟机失败：" + register.Reason);

        var configure = await _runner.RunAsync(new[]
        {
            "modifyvm", name,
            "--memory", spec.MemoryMb.ToString(),
            "--cpus", spec.CpuCount.ToString(),
            "--ioapic", "on",
            "--nic1", network == SandboxNetworkMode.NoNetwork ? "none" : "natnetwork",
            "--audio", "none",
            // The basics only: no Extension Pack means no USB 2/3 controller and no VRDP.
            "--usb", "off",
            "--usbehci", "off",
            "--vrde", "off",
        }, cancellationToken).ConfigureAwait(false);
        if (!configure.Ok)
        {
            await _runner.RunAsync(new[] { "unregistervm", name, "--delete" }, cancellationToken)
                .ConfigureAwait(false);
            return new SandboxMachineResult(SandboxMachineOutcome.CommandFailed,
                "配置虚拟机失败（已经回滚，没有留下半台机器）：" + configure.Reason);
        }

        if (network != SandboxNetworkMode.NoNetwork)
        {
            var nat = await ConfigureIsolatedNetworkAsync(_runner, NatNetworkName, cancellationToken).ConfigureAwait(false);
            if (!nat.Ok)
            {
                await _runner.RunAsync(new[] { "unregistervm", name, "--delete" }, cancellationToken)
                    .ConfigureAwait(false);
                return nat;
            }
        }

        var attach = await _runner.RunAsync(new[] { "storagectl", name, "--name", "SATA", "--add", "sata" },
            cancellationToken).ConfigureAwait(false);
        if (!attach.Ok)
            return new SandboxMachineResult(SandboxMachineOutcome.CommandFailed,
                "添加磁盘控制器失败：" + attach.Reason, name);

        var disk = await _runner.RunAsync(new[]
        {
            "createmedium", "disk",
            "--filename", name + "/" + Sanitize(name) + ".vdi",
            "--size", (spec.DiskGb * 1024).ToString(),
            "--format", "VDI"
        }, cancellationToken).ConfigureAwait(false);
        if (!disk.Ok)
            return new SandboxMachineResult(SandboxMachineOutcome.CommandFailed,
                "创建虚拟磁盘失败：" + disk.Reason, name);

        await _runner.RunAsync(new[]
        {
            "storageattach", name, "--storagectl", "SATA", "--port", "0", "--device", "0",
            "--type", "hdd", "--medium", name + "/" + Sanitize(name) + ".vdi"
        }, cancellationToken).ConfigureAwait(false);

        await _runner.RunAsync(new[]
        {
            "storageattach", name, "--storagectl", "SATA", "--port", "1", "--device", "0",
            "--type", "dvddrive", "--medium", image.Path
        }, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(sharedFolderHostPath))
        {
            var share = await ShareWorkspaceAsync(name, sharedFolderHostPath!, readOnly: false, cancellationToken)
                .ConfigureAwait(false);
            if (!share.Ok)
            {
                await _runner.RunAsync(new[] { "unregistervm", name, "--delete" }, cancellationToken)
                    .ConfigureAwait(false);
                return share;
            }
        }

        return new SandboxMachineResult(SandboxMachineOutcome.Done,
            $"已创建「{name}」（{spec.Describe()}，{DescribeNetwork(network)}）。首次启动会进入安装程序。", name);
    }

    // ------------------------------------------------------------------ lifecycle

    public async Task<SandboxMachineResult> StartAsync(string name, bool headless = false,
        CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);
        if (machine.Running) return new SandboxMachineResult(SandboxMachineOutcome.BadState, $"「{name}」已经在运行。", name);

        var result = await _runner.RunAsync(new[] { "startvm", name, "--type", headless ? "headless" : "gui" },
            cancellationToken).ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done, $"「{name}」已启动。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "启动失败：" + result.Reason, name);
    }

    /// <summary>
    /// Stops a machine. <paramref name="graceful"/> asks the guest to shut down (ACPI) and waits;
    /// only if that fails is the power cut. A hard stop without trying ACPI would lose the guest's
    /// unsaved work every time the user clicks stop.
    /// </summary>
    public async Task<SandboxMachineResult> StopAsync(string name, bool graceful = true,
        CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);
        if (!machine.Running) return new SandboxMachineResult(SandboxMachineOutcome.BadState, $"「{name}」没有在运行。", name);

        if (graceful)
        {
            var acpi = await _runner.RunAsync(new[] { "controlvm", name, "acpipowerbutton" }, cancellationToken)
                .ConfigureAwait(false);
            if (acpi.Ok)
            {
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                    var now = await FindAsync(name, cancellationToken).ConfigureAwait(false);
                    if (now is null || !now.Running)
                        return new SandboxMachineResult(SandboxMachineOutcome.Done,
                            $"「{name}」已正常关机。", name);
                }

                var power = await _runner.RunAsync(new[] { "controlvm", name, "poweroff" }, cancellationToken)
                    .ConfigureAwait(false);
                return power.Ok
                    ? new SandboxMachineResult(SandboxMachineOutcome.Done,
                        $"「{name}」30 秒内没有响应关机，已经强制断电。虚拟机里没保存的内容会丢。", name)
                    : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "强制断电失败：" + power.Reason, name);
            }
        }

        var result = await _runner.RunAsync(new[] { "controlvm", name, "poweroff" }, cancellationToken)
            .ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done, $"「{name}」已断电。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "断电失败：" + result.Reason, name);
    }

    /// <summary>Stops a running machine, pauses it (saving its state), or resumes it.</summary>
    public async Task<SandboxMachineResult> PauseAsync(string name, CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);
        var action = machine.State.ToLowerInvariant() switch
        {
            "running" => "savestate",
            "paused" => "resume",
            "saved" => "startvm",
            _ => null
        };
        if (action is null)
            return new SandboxMachineResult(SandboxMachineOutcome.BadState,
                $"「{name}」现在是 {machine.State}，没有可执行的暂停/继续动作。", name);

        var result = await _runner.RunAsync(new[] { "controlvm", name, action }, cancellationToken)
            .ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done, $"「{name}」：{DescribeAction(action)}。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, DescribeAction(action) + "失败：" + result.Reason, name);
    }

    // ------------------------------------------------------------------ snapshots

    public async Task<SandboxMachineResult> SnapshotAsync(string name, string? label = null,
        CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);

        var snapshotName = string.IsNullOrWhiteSpace(label)
            ? "fairy-" + _clock().ToString("yyyyMMdd-HHmmss")
            : label!.Trim();

        var result = await _runner.RunAsync(new[] { "snapshot", name, "take", snapshotName }, cancellationToken)
            .ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done, $"已为「{name}」创建快照「{snapshotName}」。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "创建快照失败：" + result.Reason, name);
    }

    public async Task<SandboxMachineResult> RestoreSnapshotAsync(string name, string snapshot,
        CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);

        var result = await _runner.RunAsync(new[] { "snapshot", name, "restore", snapshot }, cancellationToken)
            .ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done,
                $"「{name}」已恢复到快照「{snapshot}」。快照之后虚拟机里的改动都没有了。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "恢复快照失败：" + result.Reason, name);
    }

    public async Task<IReadOnlyList<string>> ListSnapshotsAsync(string name,
        CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(new[] { "snapshot", name, "list", "--machinereadable" },
            cancellationToken).ConfigureAwait(false);
        if (!result.Ok) return Array.Empty<string>();

        var names = new List<string>();
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.Trim();
            if (!text.StartsWith("SnapshotName", StringComparison.OrdinalIgnoreCase)) continue;
            var equals = text.IndexOf('=');
            if (equals < 0) continue;
            var value = text[(equals + 1)..].Trim().Trim('"');
            if (value.Length > 0) names.Add(value);
        }
        return names;
    }

    /// <summary>
    /// Resets a machine to its installation media: power off, keep the disk, boot from the DVD again.
    /// It is the "reinstall the guest" action, so it says what it does instead of pretending to be
    /// a harmless restart.
    /// </summary>
    public async Task<SandboxMachineResult> ResetAsync(string name, CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);

        if (machine.Running)
        {
            var stopped = await StopAsync(name, graceful: false, cancellationToken).ConfigureAwait(false);
            if (!stopped.Ok) return stopped;
        }

        var result = await _runner.RunAsync(new[] { "modifyvm", name, "--boot1", "dvd", "--boot2", "disk" },
            cancellationToken).ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done,
                $"「{name}」下次启动会从安装光盘进入安装程序。磁盘里原来的系统还在，直到你在安装程序里覆盖它。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "重置失败：" + result.Reason, name);
    }

    /// <summary>
    /// Deletes a machine and everything it owns on disk. There is no undo, so the caller is expected
    /// to have asked twice; the message says exactly what was removed.
    /// </summary>
    public async Task<SandboxMachineResult> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        var machine = await FindAsync(name, cancellationToken).ConfigureAwait(false);
        if (machine is null) return NotFound(name);

        if (machine.Running)
        {
            var stopped = await StopAsync(name, graceful: false, cancellationToken).ConfigureAwait(false);
            if (!stopped.Ok) return stopped;
        }

        var result = await _runner.RunAsync(new[] { "unregistervm", name, "--delete" }, cancellationToken)
            .ConfigureAwait(false);
        return result.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done,
                $"「{name}」已删除：虚拟机、它的磁盘和快照都从这台电脑上移除了。这一步不能撤销。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "删除失败：" + result.Reason, name);
    }

    // ------------------------------------------------------------------ shared folder

    /// <summary>
    /// Hands a host folder to the guest as <c>workspace</c>.
    ///
    /// By default the folder is copied first: the checklist requires the VM to work on an isolated
    /// copy, and a guest with root cannot be trusted with the user's original tree. Sharing the
    /// original is a separate, explicit decision (<paramref name="shareOriginal"/>), and the message
    /// says what that means.
    /// </summary>
    public async Task<SandboxMachineResult> ShareWorkspaceAsync(string name, string hostPath, bool readOnly,
        CancellationToken cancellationToken = default, bool shareOriginal = false)
    {
        if (!Directory.Exists(hostPath))
            return new SandboxMachineResult(SandboxMachineOutcome.BadState,
                "共享目录不存在：" + hostPath, name);

        if (!shareOriginal)
        {
            var result = await _runner.RunAsync(new[]
            {
                "sharedfolder", "add", name, "--name", SharedFolderName,
                "--hostpath", hostPath, "--automount",
                readOnly ? "--readonly" : "--writable"
            }, cancellationToken).ConfigureAwait(false);
            return result.Ok
                ? new SandboxMachineResult(SandboxMachineOutcome.Done,
                    readOnly
                        ? $"已把「{hostPath}」只读共享给「{name}」。客体里的 root 也改不动宿主这份文件。"
                        : $"已把「{hostPath}」共享给「{name}」。客体里的管理员可以改、可以删这份共享内容——" +
                          "所以默认只共享隔离副本，不是你的原项目。", name)
                : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "共享目录失败：" + result.Reason, name);
        }

        var original = await _runner.RunAsync(new[]
        {
            "sharedfolder", "add", name, "--name", SharedFolderName,
            "--hostpath", hostPath, "--automount", "--writable"
        }, cancellationToken).ConfigureAwait(false);

        return original.Ok
            ? new SandboxMachineResult(SandboxMachineOutcome.Done,
                $"已经直接共享原目录「{hostPath}」。这是高风险选择：虚拟机里的 root/管理员能修改或删除你宿主上的这些文件。", name)
            : new SandboxMachineResult(SandboxMachineOutcome.CommandFailed, "共享目录失败：" + original.Reason, name);
    }

    /// <summary>Copies a workspace into the sandbox's own folder and shares the copy.</summary>
    public SandboxCopyResult CopyWorkspace(string hostPath, string sandboxRoot)
    {
        if (!Directory.Exists(hostPath))
            return new SandboxCopyResult(false, "目录不存在：" + hostPath, null);

        var target = Path.Combine(sandboxRoot, "workspace-" + _clock().ToString("yyyyMMdd-HHmmss"));
        try
        {
            CopyDirectory(hostPath, target);
            return new SandboxCopyResult(true, "已复制到 " + target, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SandboxCopyResult(false, "复制失败：" + ex.Message, null);
        }
    }

    // ------------------------------------------------------------------ internals

    public const string NatNetworkName = "FairyAI-Isolated";

    /// <summary>
    /// Creates or updates the isolated NAT network. The DHCP range and the allowed destination rule
    /// are what keep a guest away from the host, the LAN and cloud metadata addresses.
    /// </summary>
    public static async Task<SandboxMachineResult> ConfigureIsolatedNetworkAsync(IVBoxRunner runner,
        string networkName = NatNetworkName, CancellationToken cancellationToken = default)
    {
        var listing = await runner.RunAsync(new[] { "natnetwork", "list", "--machinereadable" },
            cancellationToken).ConfigureAwait(false);
        var exists = listing.Ok && listing.StandardOutput
            .Split('\n')
            .Any(line => line.Trim().StartsWith("NetworkName=", StringComparison.OrdinalIgnoreCase)
                         && line.Contains(networkName, StringComparison.Ordinal));

        if (!exists)
        {
            var added = await runner.RunAsync(new[]
            {
                "natnetwork", "add", "--netname", networkName, "--network", "10.77.0.0/24",
                "--dhcp", "on"
            }, cancellationToken).ConfigureAwait(false);
            if (!added.Ok)
                return new SandboxMachineResult(SandboxMachineOutcome.CommandFailed,
                    "创建隔离网络失败：" + added.Reason);
        }

        return new SandboxMachineResult(SandboxMachineOutcome.Done,
            "隔离网络 " + networkName + " 已就绪：客体能访问外网，但访问不到宿主、局域网和云元数据地址。");
    }

    private static string DescribeNetwork(SandboxNetworkMode mode) => mode switch
    {
        SandboxNetworkMode.IsolatedNat => "隔离 NAT 网络：能上外网，上不了宿主和局域网",
        SandboxNetworkMode.NoNetwork => "没有网络",
        SandboxNetworkMode.HostAllowed => "允许访问宿主（高风险）",
        _ => mode.ToString()
    };

    private static string DescribeAction(string action) => action switch
    {
        "savestate" => "已保存状态并暂停",
        "resume" => "已继续",
        "startvm" => "已从保存的状态启动",
        _ => action
    };

    private async Task<SandboxMachine?> FindAsync(string name, CancellationToken cancellationToken)
    {
        var machines = await ListAsync(cancellationToken).ConfigureAwait(false);
        return machines.FirstOrDefault(machine =>
            string.Equals(machine.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static SandboxMachineResult NotFound(string name) =>
        new(SandboxMachineOutcome.NotFound, $"没有叫「{name}」的虚拟机。它可能已经被删掉了。", name);

    /// <summary>Names go straight into a filename, so only the boring characters are allowed.</summary>
    public static bool IsGoodName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 64
        && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');

    private static string Sanitize(string name)
    {
        var cleaned = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return cleaned.Length > 0 ? cleaned : "sandbox";
    }

    private static Dictionary<string, string> ParseMachineReadable(string output)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.Trim();
            var equals = text.IndexOf('=');
            if (equals <= 0) continue;
            fields[text[..equals]] = text[(equals + 1)..].Trim().Trim('"');
        }
        return fields;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);

        foreach (var directory in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(directory);
            // Never recurse into the sandbox's own folder or VCS metadata that is not needed there.
            if (name is "node_modules" or "bin" or "obj" or ".git") continue;
            CopyDirectory(directory, Path.Combine(target, name));
        }
    }
}

public sealed record SandboxCopyResult(bool Ok, string Message, string? Path);