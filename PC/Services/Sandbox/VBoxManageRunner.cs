using System.IO;

namespace MyAiAssistant.Services.Sandbox;

/// <summary>
/// Runs one VBoxManage command and hands back its exit code and output. It is an interface for two
/// reasons that both matter: the VM lifecycle has to be testable without VirtualBox installed, and
/// there must be exactly one place that decides how a command line is built — nowhere else in the
/// app is allowed to spawn VBoxManage.
/// </summary>
public interface IVBoxRunner
{
    /// <summary>Runs <paramref name="arguments"/> and returns the outcome. Never throws for a non-zero exit.</summary>
    Task<VBoxResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);
}

public sealed record VBoxResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Ok => ExitCode == 0;

    /// <summary>
    /// The most useful line VBoxManage printed. It puts its reason on stderr, and its reasons are
    /// specific ("Could not find a registered machine named..."), so they are shown, not swallowed.
    /// </summary>
    public string Reason
    {
        get
        {
            var text = (StandardError + "\n" + StandardOutput).Trim();
            if (text.Length == 0) return $"VBoxManage 退出码 {ExitCode}，没有输出";
            var line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? text;
            return line.Length > 300 ? line[..300] : line;
        }
    }
}

/// <summary>
/// The real runner. Arguments are passed one by one — never through a shell, never joined into a
/// single string — so a VM name with a space or a quote cannot become a second command.
/// </summary>
public sealed class VBoxManageRunner : IVBoxRunner
{
    private readonly string _vboxManagePath;
    private readonly int _timeoutSeconds;

    public VBoxManageRunner(string vboxManagePath, int timeoutSeconds = 120)
    {
        if (string.IsNullOrWhiteSpace(vboxManagePath))
            throw new ArgumentException("没有 VBoxManage 路径", nameof(vboxManagePath));
        _vboxManagePath = vboxManagePath;
        _timeoutSeconds = timeoutSeconds;
    }

    public async Task<VBoxResult> RunAsync(IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = _vboxManagePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new System.Diagnostics.Process { StartInfo = startInfo };
        process.Start();

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"VBoxManage 超过 {_timeoutSeconds} 秒没有返回，已经结束它。");
        }

        return new VBoxResult(process.ExitCode,
            await stdout.ConfigureAwait(false),
            await stderr.ConfigureAwait(false));
    }
}

/// <summary>
/// What one VM looks like to the manager. Only the facts the UI shows are here; nothing about the
/// VM's contents is ever opened by this app.
/// </summary>
public sealed record SandboxMachine(
    string Name,
    string State,
    int CpuCount,
    int MemoryMb,
    string? SharedFolderHostPath)
{
    public bool Running => State.Equals("running", StringComparison.OrdinalIgnoreCase);

    public bool Accessible => State.Equals("inaccessible", StringComparison.OrdinalIgnoreCase) == false;

    public string Describe() =>
        $"{Name}：{State}，{CpuCount} 核 / {MemoryMb} MB" +
        (SharedFolderHostPath is null ? "，未共享目录" : $"，共享 {SharedFolderHostPath}");
}

/// <summary>
/// The sandbox network. <see cref="NATNetwork"/> is VirtualBox's own NAT network: guests can reach
/// the internet (when the rule below allows it) but cannot dial the host or the LAN. It is the only
/// mode this manager creates, because the checklist requires a restricted network by default.
/// </summary>
public enum SandboxNetworkMode
{
    /// <summary>Guest may reach the internet but not the host, not the LAN, not link-local metadata.</summary>
    IsolatedNat = 0,

    /// <summary>No network at all. Fast and safest, but nothing can be installed inside.</summary>
    NoNetwork,

    /// <summary>The user explicitly allowed host-only access. High risk, opt-in, warned about.</summary>
    HostAllowed
}

/// <summary>The ISO a VM is created from, checked before anything is written.</summary>
public sealed record SandboxImage(string Path, string Source, string Version, long SizeBytes, string License)
{
    public bool Usable => File.Exists(Path) && SizeBytes > 0;

    public string Describe() =>
        $"{Path}（{Version}，{SandboxFormat.Bytes(SizeBytes)}，来源 {Source}，许可 {License}）";
}

public static class SandboxFormat
{
    public static string Bytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
    }

    public static string Gigabytes(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";
}