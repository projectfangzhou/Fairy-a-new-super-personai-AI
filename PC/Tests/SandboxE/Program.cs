using System.IO;
using MyAiAssistant.Services.Sandbox;

namespace SandboxE.Tests;

/// <summary>
/// Pins both halves of Sandbox E: the host gate (which must always explain itself) and the VM
/// lifecycle (which must never surprise the user with what it did to their machine).
///
/// Nothing here starts VirtualBox. The lifecycle is driven through a scripted runner that records
/// every command, so the checks are about the decisions — which command, in which order, and what
/// is refused — rather than about whether VirtualBox happens to be installed today.
/// </summary>
internal static class Program
{
    private const long GiB = 1024L * 1024 * 1024;

    private static int _checks;

    private static int Main()
    {
        try
        {
            // --- the host gate
            CapableHostChecks();
            MissingVirtualBoxChecks();
            FirmwareChecks();
            ResourceChecks();

            // --- the lifecycle
            ListChecks();
            CreateRefusesBeforeItTouchesAnything();
            CreateBuildsAnIsolatedMachine();
            LifecycleChecks();
            SnapshotChecks();
            SharedFolderChecks();
            DeleteChecks();
            SpecChecks();

            RealHostChecks();

            Console.WriteLine($"All {_checks} sandbox checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
    }

    // ------------------------------------------------------------------ gate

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

        var relaxed = SandboxProbe.Inspect(
            new FakeHost("C:\\vb\\VBoxManage.exe") { Processors = 2, Memory = 4 * GiB, Disk = 5 * GiB },
            new SandboxLimits(MinLogicalProcessors: 2, MinTotalMemoryBytes: 3 * GiB, MinFreeDiskBytes: 4 * GiB));
        CheckEqual(SandboxStatus.Ready, relaxed.Status, "relaxed limits should let a small machine through");
    }

    // ------------------------------------------------------------------ lifecycle

    private static void ListChecks()
    {
        var runner = new ScriptedRunner();
        runner.Answer("list vms",
            "\"Ubuntu 开发\" {a1b2c3}\n\"Windows 11\" {d4e5f6}\n\"<inaccessible>\" {ffff}", 0);
        runner.Answer("showvminfo Ubuntu 开发 --machinereadable",
            "name=\"Ubuntu 开发\"\nVMState=\"running\"\ncpus=4\nmemory=8192\n", 0);
        runner.Answer("showvminfo Windows 11 --machinereadable",
            "name=\"Windows 11\"\nVMState=\"poweroff\"\ncpus=2\nmemory=4096\n", 0);

        var manager = new SandboxMachineManager(runner, new FakeHost("vbox"));
        var machines = manager.ListAsync().GetAwaiter().GetResult();

        CheckEqual(3, machines.Count, "every listed machine is reported");
        Check(machines[0].Running, "the running machine is reported as running");
        CheckEqual(4, machines[0].CpuCount, "the core count is read from the machine");
        CheckEqual(8192, machines[0].MemoryMb, "the memory is read from the machine");
        Check(!machines[2].Accessible, "an inaccessible machine is marked as such instead of looking healthy");
        Check(machines[1].Describe().Contains("poweroff"), "describe says what state the machine is in");
    }

    private static void CreateRefusesBeforeItTouchesAnything()
    {
        var image = TempImage();

        // No VirtualBox: the gate's words, and not one command run.
        var runner = new ScriptedRunner();
        var manager = new SandboxMachineManager(runner, new FakeHost(null));
        var blocked = manager.CreateAsync("Test", new SandboxMachineSpec(2, 2048, 20), image)
            .GetAwaiter().GetResult();
        Check(blocked.Outcome == SandboxMachineOutcome.HostNotReady, "a host without VirtualBox is refused");
        Check(blocked.Message.Contains(SandboxProbe.VirtualBoxDownloadUrl), "the refusal points at Oracle");
        CheckEqual(0, runner.Commands.Count, "nothing is executed when the host is not ready");

        // A bad name is refused before anything is created.
        var ready = new SandboxMachineManager(new ScriptedRunner(), new FakeHost("vbox"));
        var badName = ready.CreateAsync("bad/name", new SandboxMachineSpec(2, 2048, 20), image)
            .GetAwaiter().GetResult();
        Check(badName.Outcome == SandboxMachineOutcome.BadName, "a name with a slash is refused");

        // A missing image is refused with the image's details in the message.
        var missing = new SandboxImage("C:\\nope\\ubuntu.iso", "ubuntu.com", "24.04 LTS", 0, "MIT");
        var noImage = ready.CreateAsync("Test", new SandboxMachineSpec(2, 2048, 20), missing)
            .GetAwaiter().GetResult();
        Check(noImage.Outcome == SandboxMachineOutcome.ImageUnusable, "an unusable image is refused");
        Check(noImage.Message.Contains("来源"), "the refusal names the source and licence the user must check");

        // An existing machine of the same name is not recreated.
        var dupRunner = new ScriptedRunner();
        dupRunner.Answer("list vms", "\"Test\" {1}", 0);
        dupRunner.Answer("showvminfo Test --machinereadable", "VMState=\"poweroff\"", 0);
        var dup = new SandboxMachineManager(dupRunner, new FakeHost("vbox"))
            .CreateAsync("Test", new SandboxMachineSpec(2, 2048, 20), image).GetAwaiter().GetResult();
        Check(dup.Outcome == SandboxMachineOutcome.AlreadyExists, "a duplicate name is refused");
        Check(!dupRunner.Commands.Any(c => c.StartsWith("createvm")), "no createvm is attempted for a duplicate");

        File.Delete(image.Path);
    }

    private static void CreateBuildsAnIsolatedMachine()
    {
        var image = TempImage();
        var runner = ScriptedRunner.HealthyHost();
        var manager = new SandboxMachineManager(runner, new FakeHost("vbox"));

        var created = manager.CreateAsync("开发机", new SandboxMachineSpec(4, 8192, 40), image)
            .GetAwaiter().GetResult();

        Check(created.Ok, "a healthy host creates the machine: " + created.Message);
        Check(runner.Commands.Any(c => c == "createvm --name 开发机 --register"), "createvm runs with the name");
        Check(runner.Commands.Any(c => c.Contains("--cpus 4")), "the requested core count is applied");
        Check(runner.Commands.Any(c => c.Contains("--memory 8192")), "the requested memory is applied");

        var modify = runner.Commands.First(c => c.StartsWith("modifyvm 开发机"));
        Check(modify.Contains("--usb off") && modify.Contains("--usbehci off"),
            "USB is off: no Extension Pack means no USB 2/3 controller");
        Check(modify.Contains("--vrde off"), "remote display is off");
        Check(modify.Contains("--nic1 natnetwork"), "the default network is the isolated NAT network");

        Check(runner.Commands.Any(c => c.StartsWith("natnetwork add")), "the isolated network is created first");
        Check(runner.Commands.Any(c => c.Contains("--network 10.77.0.0/24")), "the isolated network has its own range");
        Check(!runner.Commands.Any(c => c.Contains("--hostpath")), "no shared folder unless the caller passed one");

        Check(created.Message.Contains("隔离 NAT"), "the message says which network the guest got");

        File.Delete(image.Path);
    }

    private static void LifecycleChecks()
    {
        // A stopped machine starts; the same machine then reports running, so a second start is refused.
        var runner = new ScriptedRunner();
        runner.Answer("list vms", "\"Test\" {1}", 0);
        runner.Answer("showvminfo Test --machinereadable", "VMState=\"poweroff\"", 0, times: 1);
        runner.Answer("showvminfo Test --machinereadable", "VMState=\"running\"", 0);
        runner.Answer("startvm Test --type gui", "", 0);
        var manager = new SandboxMachineManager(runner, new FakeHost("vbox"));

        var started = manager.StartAsync("Test").GetAwaiter().GetResult();
        Check(started.Ok && runner.Commands.Any(c => c == "startvm Test --type gui"), "start runs startvm");

        var headless = manager.StartAsync("Test").GetAwaiter().GetResult();
        Check(headless.Outcome == SandboxMachineOutcome.BadState, "starting an already running machine is refused");
        CheckEqual(1, runner.Commands.Count(c => c.StartsWith("startvm")), "a refused start runs no startvm");

        runner.Answer("list vms", "\"Test\" {1}", 0);
        var missing = manager.StartAsync("Nope").GetAwaiter().GetResult();
        Check(missing.Outcome == SandboxMachineOutcome.NotFound, "starting a missing machine says it is missing");

        // Graceful stop: ACPI first, then wait for the state to change.
        var stopRunner = new ScriptedRunner();
        stopRunner.Answer("list vms", "\"Test\" {1}", 0);
        stopRunner.Answer("showvminfo Test --machinereadable", "VMState=\"running\"", 0, times: 1);
        stopRunner.Answer("controlvm Test acpipowerbutton", "", 0);
        stopRunner.Answer("showvminfo Test --machinereadable", "VMState=\"poweroff\"", 0);
        var stopper = new SandboxMachineManager(stopRunner, new FakeHost("vbox"));
        var stopped = stopper.StopAsync("Test").GetAwaiter().GetResult();
        Check(stopped.Ok, "a graceful stop succeeds");
        Check(stopRunner.Commands.Any(c => c == "controlvm Test acpipowerbutton"), "graceful stop asks the guest first");
        Check(!stopRunner.Commands.Any(c => c.Contains("poweroff")), "no power cut when the guest shuts down properly");

        // Pause maps to the right command per state.
        var pauseRunner = new ScriptedRunner();
        pauseRunner.Answer("list vms", "\"Test\" {1}", 0);
        pauseRunner.Answer("showvminfo Test --machinereadable", "VMState=\"running\"", 0);
        var pauser = new SandboxMachineManager(pauseRunner, new FakeHost("vbox"));
        pauser.PauseAsync("Test").GetAwaiter().GetResult();
        Check(pauseRunner.Commands.Any(c => c == "controlvm Test savestate"), "pausing a running machine saves its state");
    }

    private static void SnapshotChecks()
    {
        var runner = ScriptedRunner.HealthyHost("\"Test\" {1}");
        runner.Answer("showvminfo Test --machinereadable", "VMState=\"poweroff\"", 0);
        var manager = new SandboxMachineManager(runner, new FakeHost("vbox"),
            () => new DateTimeOffset(2026, 12, 12, 9, 30, 0, TimeSpan.Zero));

        runner.Answer("snapshot Test take", "", 0);
        var taken = manager.SnapshotAsync("Test").GetAwaiter().GetResult();
        Check(taken.Ok, "a snapshot is taken: " + taken.Message + " / " + string.Join(" ; ", runner.Commands));
        Check(runner.Commands.Any(c => c == "snapshot Test take fairy-20261212-093000"),
            "the default snapshot label carries the time, so two snapshots cannot collide");

        runner.Answer("snapshot Test restore fairy-20261212-093000", "", 0);
        var restored = manager.RestoreSnapshotAsync("Test", "fairy-20261212-093000").GetAwaiter().GetResult();
        Check(restored.Ok && restored.Message.Contains("没有"), "restoring says the later changes are gone");

        runner.Answer("snapshot Test list --machinereadable",
            "SnapshotName=\"base\"\nSnapshotUUID=\"x\"\nSnapshotName=\"after install\"\nSnapshotUUID=\"y\"\n", 0);
        var list = manager.ListSnapshotsAsync("Test").GetAwaiter().GetResult();
        CheckEqual(2, list.Count, "snapshots are listed by name");
        Check(list[1] == "after install", "a snapshot name with a space survives the parse");

        // Reset boots from the install media again instead of silently doing nothing.
        runner.Answer("modifyvm Test --boot1 dvd --boot2 disk", "", 0);
        var reset = manager.ResetAsync("Test").GetAwaiter().GetResult();
        Check(reset.Ok && reset.Message.Contains("安装"), "reset explains it boots the installer next time");
        Check(runner.Commands.Any(c => c.Contains("--boot1 dvd")), "reset changes the boot order");
    }

    private static void SharedFolderChecks()
    {
        var hostPath = Path.Combine(Path.GetTempPath(), "sandbox-share-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hostPath);
        try
        {
            var runner = ScriptedRunner.HealthyHost("\"Test\" {1}");
            runner.Answer("showvminfo Test --machinereadable", "VMState=\"poweroff\"", 0);
            var manager = new SandboxMachineManager(runner, new FakeHost("vbox"));

            var readOnly = manager.ShareWorkspaceAsync("Test", hostPath, readOnly: true).GetAwaiter().GetResult();
            Check(readOnly.Ok, "a read-only share is accepted");
            Check(runner.Commands.Any(c => c.Contains("--readonly")), "read-only really passes --readonly");
            Check(readOnly.Message.Contains("root"), "the message names the risk the guest would have");

            var writable = manager.ShareWorkspaceAsync("Test", hostPath, readOnly: false).GetAwaiter().GetResult();
            Check(writable.Message.Contains("默认只共享隔离副本"), "a writable share says the default is a copy");

            var original = manager.ShareWorkspaceAsync("Test", hostPath, readOnly: false, shareOriginal: true)
                .GetAwaiter().GetResult();
            Check(original.Message.Contains("高风险"), "sharing the original is labelled high risk");

            // The copy is what the default path hands over.
            // The copy goes somewhere outside the source tree: copying a folder into itself would
            // recurse forever, and the test would prove nothing about a real workspace anyway.
            var workspace = Path.Combine(hostPath, "project");
            var sandboxRoot = Path.Combine(hostPath, "sandbox");
            Directory.CreateDirectory(workspace);
            Directory.CreateDirectory(sandboxRoot);
            File.WriteAllText(Path.Combine(workspace, "code.txt"), "int x;");
            var copy = manager.CopyWorkspace(workspace, sandboxRoot);
            Check(copy.Ok && copy.Path is not null, "a workspace is copied into the sandbox");
            Check(File.Exists(Path.Combine(copy.Path!, "code.txt")), "the copy has the workspace's files");

            var missing = manager.ShareWorkspaceAsync("Test", Path.Combine(hostPath, "gone"), false)
                .GetAwaiter().GetResult();
            Check(missing.Outcome == SandboxMachineOutcome.BadState, "sharing a folder that does not exist is refused");
        }
        finally
        {
            try { Directory.Delete(hostPath, recursive: true); } catch { }
        }
    }

    private static void DeleteChecks()
    {
        var runner = new ScriptedRunner();
        runner.Answer("list vms", "\"Test\" {1}", 0);
        runner.Answer("showvminfo Test --machinereadable", "VMState=\"running\"", 0);
        runner.Answer("controlvm Test poweroff", "", 0);
        runner.Answer("unregistervm Test --delete", "", 0);
        var manager = new SandboxMachineManager(runner, new FakeHost("vbox"));

        var deleted = manager.DeleteAsync("Test").GetAwaiter().GetResult();
        Check(deleted.Ok, "deleting a running machine stops it first");
        Check(runner.Commands.Any(c => c == "controlvm Test poweroff"), "a running machine is powered off before deletion");
        Check(runner.Commands.Any(c => c == "unregistervm Test --delete"), "the machine and its disk are deleted");
        Check(deleted.Message.Contains("不能撤销"), "the message says deletion cannot be undone");

        var ghost = manager.DeleteAsync("Ghost").GetAwaiter().GetResult();
        Check(ghost.Outcome == SandboxMachineOutcome.NotFound, "deleting a missing machine is reported as missing");
    }

    private static void SpecChecks()
    {
        var spec = new SandboxMachineSpec(4, 8192, 40);
        Check(SandboxMachineSpec.Validate(spec, 16, 32 * GiB, 500 * GiB) is null, "a reasonable spec passes");

        var tooManyCores = SandboxMachineSpec.Validate(new SandboxMachineSpec(15, 8192, 40), 16, 32 * GiB, 500 * GiB);
        Check(tooManyCores is not null && tooManyCores.Contains("14"), "too many cores is refused with the real ceiling");

        var tooMuchMemory = SandboxMachineSpec.Validate(new SandboxMachineSpec(4, 24576, 40), 16, 32 * GiB, 500 * GiB);
        Check(tooMuchMemory is not null && tooMuchMemory.Contains("16"), "more than half the memory is refused");

        var tooMuchDisk = SandboxMachineSpec.Validate(new SandboxMachineSpec(4, 8192, 400), 16, 32 * GiB, 500 * GiB);
        Check(tooMuchDisk is not null && tooMuchDisk.Contains("250"), "half the free disk is the ceiling");

        CheckEqual(14, SandboxMachineSpec.MaxCpuFor(16), "the CPU ceiling leaves two cores for the host");
        CheckEqual(1, SandboxMachineSpec.MaxCpuFor(2), "a two-core host still yields the minimum, not a negative ceiling");
        Check(SandboxMachineManager.IsGoodName("Ubuntu 开发"), "a normal name is accepted");
        Check(!SandboxMachineManager.IsGoodName("../../evil"), "a traversal-looking name is refused");
        Check(!SandboxMachineManager.IsGoodName(new string('a', 65)), "a 65-character name is refused");
    }

    // ------------------------------------------------------------------ the real host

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

    // ------------------------------------------------------------------ helpers

    private static SandboxImage TempImage()
    {
        var path = Path.Combine(Path.GetTempPath(), "img-" + Guid.NewGuid().ToString("N") + ".iso");
        File.WriteAllBytes(path, new byte[4096]);
        return new SandboxImage(path, "ubuntu.com/download", "24.04 LTS", 4096, "Ubuntu licence");
    }

    private static string Describe(SandboxEnvironmentReport report) =>
        string.Join("; ", report.Requirements.Select(r => $"{r.Code}={(r.Satisfied ? "ok" : "unmet")}"));

    /// <summary>Records every command and answers from a table, like VBoxManage would.</summary>
    private sealed class ScriptedRunner : IVBoxRunner
    {
        private readonly List<(string Prefix, string Out, string Err, int Code, int Times)> _answers = new();

        public List<string> Commands { get; } = new();

        public static ScriptedRunner HealthyHost(string listVms = "")
        {
            var runner = new ScriptedRunner();
            runner.Answer("list vms", listVms, 0);
            runner.Answer("natnetwork list --machinereadable", "", 0);
            runner.Answer("natnetwork add", "", 0);
            runner.Answer("createvm", "", 0);
            runner.Answer("modifyvm", "", 0);
            runner.Answer("storagectl", "", 0);
            runner.Answer("createmedium", "", 0);
            runner.Answer("storageattach", "", 0);
            return runner;
        }

        public void Answer(string prefix, string output, int code, string error = "", int times = int.MaxValue) =>
            _answers.Add((prefix, output, error, code, times));

        public Task<VBoxResult> RunAsync(IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default)
        {
            var line = string.Join(' ', arguments);
            Commands.Add(line);

            for (var i = 0; i < _answers.Count; i++)
            {
                var answer = _answers[i];
                if (!line.StartsWith(answer.Prefix, StringComparison.Ordinal)) continue;
                if (answer.Times <= 0) continue;
                if (answer.Times != int.MaxValue) _answers[i] = answer with { Times = answer.Times - 1 };
                return Task.FromResult(new VBoxResult(answer.Code, answer.Out, answer.Err));
            }

            return Task.FromResult(new VBoxResult(0, "", ""));
        }
    }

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