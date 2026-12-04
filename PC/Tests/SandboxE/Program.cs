using MyAiAssistant.Services.Sandbox;

namespace SandboxE.Tests;

/// <summary>
/// Pins the Sandbox E host gate. The failure that matters is not "the VM crashed" — it is the user
/// staring at a disabled button with no idea why. Every blocked state must name the missing thing,
/// say what to do about it, and never imply that we will install VirtualBox or edit their firmware
/// for them.
///
/// The last group runs the probe against the real machine: whatever it reports here must match what
/// this host actually has.
/// </summary>
internal static class Program
{
    private const long GiB = 1024L * 1024 * 1024;

    private static int _checks;

    private static int Main()
    {
        try
        {
            CapableHostChecks();
            MissingVirtualBoxChecks();
            FirmwareChecks();
            ResourceChecks();
            RealHostChecks();

            Console.WriteLine($"All {_checks} sandbox-probe checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
    }

    private static void CapableHostChecks()
    {
        var report = SandboxProbe.Inspect(new FakeHost("C:\\Oracle\\VirtualBox\\VBoxManage.exe"));

        CheckEqual(SandboxStatus.Ready, report.Status, "capable host status");
        Check(report.CanRunVirtualMachines, "capable host should be allowed to run VMs");
        Check(report.Unmet.Count == 0, $"capable host should have no unmet requirement, got: {Describe(report)}");
        Check(report.Remedy.Count == 0, "a capable host needs no remedy text");
        CheckEqual("C:\\Oracle\\VirtualBox\\VBoxManage.exe", report.VBoxManagePath, "VBoxManage path");
        Check(!SandboxProbe.UsesExtensionPack, "Sandbox E must not depend on the VirtualBox Extension Pack");
        CheckEqual(5, report.Requirements.Count, "every requirement is reported, not just the first failure");
    }

    private static void MissingVirtualBoxChecks()
    {
        var report = SandboxProbe.Inspect(new FakeHost(null));
        var remedy = string.Join("\n", report.Remedy);

        CheckEqual(SandboxStatus.VirtualBoxMissing, report.Status, "missing VirtualBox status");
        Check(!report.CanRunVirtualMachines, "missing VirtualBox must block VMs");
        CheckEqual(null, report.VBoxManagePath, "no path when VirtualBox is missing");
        Check(remedy.Contains(SandboxProbe.VirtualBoxDownloadUrl), "remedy must point at Oracle's download page");
        Check(remedy.Contains("不会自动安装"), "remedy must say we will not auto-install");
        Check(remedy.Contains("Extension Pack"), "remedy must state the Extension Pack is not used");
        Check(report.Summary.Contains("VirtualBox"), $"summary should name the blocker, got '{report.Summary}'");
        Check(report.Unmet.Any(r => r.Code == "virtualbox.present"), "unmet list should carry the VirtualBox requirement");
    }

    private static void FirmwareChecks()
    {
        var report = SandboxProbe.Inspect(new FakeHost("C:\\vb\\VBoxManage.exe") { Virtualization = false });
        var remedy = string.Join("\n", report.Remedy);

        CheckEqual(SandboxStatus.VirtualizationDisabled, report.Status, "virtualisation disabled status");
        Check(remedy.Contains("VT-x"), "remedy must name Intel VT-x");
        Check(remedy.Contains("BIOS"), "remedy must tell the user where to look");
        Check(remedy.Contains("不会代替用户修改"), "we must not claim to edit firmware settings for the user");
        Check(remedy.Contains("Hyper-V"), "the firmware bit is ambiguous when Hyper-V/VBS is on, so the remedy must say so");
        Check(report.Unmet.Count == 1, "only the firmware requirement should be unmet");
    }

    private static void ResourceChecks()
    {
        var smallCpu = SandboxProbe.Inspect(new FakeHost("C:\\vb\\VBoxManage.exe") { Processors = 2 });
        CheckEqual(SandboxStatus.NotEnoughCpu, smallCpu.Status, "two-core host status");
        Check(smallCpu.Unmet.Any(r => r.Code == "host.cpu" && r.Message.Contains("2 ")),
            "the CPU message must quote the real core count");

        var smallMemory = SandboxProbe.Inspect(new FakeHost("C:\\vb\\VBoxManage.exe") { Memory = 4 * GiB });
        CheckEqual(SandboxStatus.NotEnoughMemory, smallMemory.Status, "4 GB host status");
        Check(smallMemory.Unmet.Any(r => r.Code == "host.memory" && r.Message.Contains("4.0 GB")),
            "the memory message must quote real gigabytes");

        var smallDisk = SandboxProbe.Inspect(new FakeHost("C:\\vb\\VBoxManage.exe") { Disk = 5 * GiB });
        CheckEqual(SandboxStatus.NotEnoughDisk, smallDisk.Status, "small-disk host status");
        Check(smallDisk.Unmet.Any(r => r.Code == "host.disk" && r.Message.Contains("5.0 GB")),
            "the disk message must quote real gigabytes");
        Check(smallDisk.Remedy.Any(r => r.Contains("Ubuntu")), "disk remedy should say what will fill the disk");

        var everythingWrong = SandboxProbe.Inspect(new FakeHost(null)
        {
            Virtualization = false, Processors = 2, Memory = 2 * GiB, Disk = 1 * GiB,
        });
        CheckEqual(SandboxStatus.VirtualBoxMissing, everythingWrong.Status, "the first blocker is the headline");
        CheckEqual(5, everythingWrong.Unmet.Count, "a broken host should list every unmet requirement");
        Check(everythingWrong.Remedy.Count >= 4, "a broken host should get one remedy per problem");

        // Limits are the caller's call, not baked in: a lab machine may be allowed to run a tiny VM.
        var relaxed = SandboxProbe.Inspect(
            new FakeHost("C:\\vb\\VBoxManage.exe") { Processors = 2, Memory = 4 * GiB, Disk = 5 * GiB },
            new SandboxLimits(MinLogicalProcessors: 2, MinTotalMemoryBytes: 3 * GiB, MinFreeDiskBytes: 4 * GiB));
        CheckEqual(SandboxStatus.Ready, relaxed.Status, "relaxed limits should let a small machine through");
    }

    private static void RealHostChecks()
    {
        var host = new WindowsSandboxHost();
        var report = SandboxProbe.Inspect(host);

        Console.WriteLine($"  host: cores={host.LogicalProcessors}, " +
                          $"memory={host.TotalPhysicalMemoryBytes / GiB:0.0} GiB, " +
                          $"free disk={host.FreeDiskBytes / GiB:0.0} GiB, " +
                          $"firmware virtualization={host.FirmwareVirtualizationEnabled}, " +
                          $"VBoxManage={host.FindVBoxManage() ?? "(not installed)"}");
        Console.WriteLine($"  verdict: {report.Status} — {report.Summary}");
        foreach (var requirement in report.Requirements)
            Console.WriteLine($"    [{(requirement.Satisfied ? "ok" : "--")}] {requirement.Message}");

        Check(host.LogicalProcessors > 0, "the real host reports a positive core count");
        Check(host.TotalPhysicalMemoryBytes > 0, "the real host reports real physical memory");
        Check(host.FreeDiskBytes > 0, "the real host reports free disk space");

        var detected = host.FindVBoxManage();
        if (detected is null)
        {
            CheckEqual(SandboxStatus.VirtualBoxMissing, report.Status,
                "a host without VBoxManage must be reported as missing VirtualBox");
        }
        else
        {
            Check(File.Exists(detected), $"reported VBoxManage path must exist: {detected}");
            CheckEqual(detected, report.VBoxManagePath, "report must carry the discovered path");
        }

        // Search paths are injectable, so discovery can be tested without touching Program Files.
        var directory = Path.Combine(Path.GetTempPath(), $"vbox-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var fake = Path.Combine(directory, "VBoxManage.exe");
            File.WriteAllText(fake, "not really an executable");
            var injected = new WindowsSandboxHost(new[] { directory }, directory);
            CheckEqual(fake, injected.FindVBoxManage(), "injected search directory should be honoured");
            CheckEqual(fake, SandboxProbe.Inspect(injected).VBoxManagePath, "probe should use the injected host");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Describe(SandboxEnvironmentReport report) =>
        string.Join("; ", report.Requirements.Select(r => $"{r.Code}={(r.Satisfied ? "ok" : "unmet")}"));

    private sealed class FakeHost : ISandboxHost
    {
        private readonly string? _vboxManagePath;

        public FakeHost(string? vboxManagePath) => _vboxManagePath = vboxManagePath;

        public bool Virtualization { get; init; } = true;

        public int Processors { get; init; } = 16;

        public long Memory { get; init; } = 32 * GiB;

        public long Disk { get; init; } = 500 * GiB;

        public string? FindVBoxManage() => _vboxManagePath;

        public bool FirmwareVirtualizationEnabled => Virtualization;

        public int LogicalProcessors => Processors;

        public long TotalPhysicalMemoryBytes => Memory;

        public long FreeDiskBytes => Disk;
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new Exception(name);
    }

    private static void CheckEqual<T>(T expected, T actual, string name)
    {
        _checks++;
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{name}: expected '{expected}', got '{actual}'");
    }
}
