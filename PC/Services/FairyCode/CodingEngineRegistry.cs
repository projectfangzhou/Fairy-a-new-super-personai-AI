using System.Diagnostics;
using System.IO;

namespace MyAiAssistant.Services.FairyCode;

/// <summary>
/// What the registry knows about one coding agent on this machine.
///
/// <paramref name="CanDispatch"/> is the honest part: an engine can be installed and findable
/// and still not be dispatchable, because dispatching it would bypass the approval gate. Only
/// engines whose every tool call reaches <see cref="Permissions.ApprovalGate"/> are marked true.
/// A false here is not "coming soon" — it is "detected, deliberately not driven yet".
/// </summary>
public sealed record EngineDescriptor(
    string Id,
    string DisplayName,
    string Version,
    string Locator,
    bool CanDispatch,
    string Note);

/// <summary>
/// Finds the coding agents that exist on this machine. Every probe runs the CLI and reads its
/// version, so a shim pointing at a missing binary is reported as broken rather than available —
/// exactly the failure that a stale <c>claude.cmd</c> produces.
///
/// Dispatch is deliberately narrow (DESIGN decisions Q32/Q33): only Pi Agent is driven, because
/// it is the only one whose tool calls pass through this app's approval gate. The rest are
/// listed so the registry tells the truth about the machine instead of pretending they are not
/// there.
/// </summary>
public sealed class CodingEngineRegistry
{
    /// <summary>Detection order. The first dispatchable engine is the default.</summary>
    private static readonly EngineCandidate[] Candidates =
    [
        new("pi", "Pi Agent", ["pi.cmd", "pi"], ProbeStyle.NodeScript,
            @"node_modules\@earendil-works\pi-coding-agent\dist\bundle\cli.js",
            CanDispatch: true,
            Note: "工具调用经过本应用审批闸门"),
        new("claude", "Claude Code", [], ProbeStyle.Executable,
            @"D:\npm-global\node_modules\@anthropic-ai\claude-code\bin\claude.exe",
            CanDispatch: false,
            Note: "独立二进制，权限由它自己管理，本应用拦不到它的写入"),
        new("agy", "Agy", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "独立二进制，尚未接入审批闸门"),
        new("dsh", "DeepSeek Harness", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "独立二进制，尚未接入审批闸门"),
        new("openclaude", "OpenClaude", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "独立二进制，尚未接入审批闸门"),
        new("cline", "Cline", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "本机未安装"),
        new("opencode", "OpenCode", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "本机未安装"),
        new("codex", "Codex CLI", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "本机未安装"),
        new("aider", "Aider", [], ProbeStyle.Executable, null,
            CanDispatch: false,
            Note: "本机未安装")
    ];

    private readonly object _sync = new();
    private IReadOnlyList<EngineDescriptor>? _cache;

    /// <summary>The engine a dispatch uses: the configured one when it can dispatch, else the default.</summary>
    public EngineDescriptor? DefaultDispatchable(string? configuredId)
    {
        var all = All();
        if (!string.IsNullOrWhiteSpace(configuredId))
        {
            var match = all.FirstOrDefault(e => string.Equals(e.Id, configuredId, StringComparison.OrdinalIgnoreCase));
            if (match is { CanDispatch: true }) return match;
        }
        return all.FirstOrDefault(e => e.CanDispatch);
    }

    /// <summary>Every known engine, detected or not. Cached until <see cref="Refresh"/>.</summary>
    public IReadOnlyList<EngineDescriptor> All()
    {
        lock (_sync) return _cache ??= Candidates.Select(Describe).ToArray();
    }

    /// <summary>Re-runs detection. The control centre calls this when the user asks to probe.</summary>
    public IReadOnlyList<EngineDescriptor> Refresh()
    {
        var fresh = Candidates.Select(Describe).ToArray();
        lock (_sync) _cache = fresh;
        return fresh;
    }

    private static EngineDescriptor Describe(EngineCandidate candidate)
    {
        var (path, version, broken) = Detect(candidate);
        if (path is null)
            return new EngineDescriptor(candidate.Id, candidate.DisplayName, "未安装", "—",
                false, candidate.Note);

        if (broken is not null)
            return new EngineDescriptor(candidate.Id, candidate.DisplayName, "不可用", path,
                false, broken);

        return new EngineDescriptor(candidate.Id, candidate.DisplayName, version, path,
            candidate.CanDispatch, candidate.Note);
    }

    /// <summary>
    /// Returns the located path, its version, and a reason when the location is a dead end.
    /// A present-but-broken launcher reports the broken reason instead of "未安装", because the
    /// two need different fixes and the user should not have to guess which one they have.
    /// </summary>
    private static (string? Path, string Version, string? Broken) Detect(EngineCandidate candidate)
    {
        if (candidate.Probe == ProbeStyle.NodeScript)
        {
            var cli = ResolveNodeScript(candidate);
            if (cli is null) return (null, "", null);

            var version = RunVersion(FindNode(), [cli, "--version"]);
            return version is null
                ? (cli, "", "启动失败：node 或 cli.js 无法执行")
                : (cli, version, null);
        }

        var exe = candidate.ExplicitPath;
        if (exe is null || !File.Exists(exe))
            exe = FromPath(candidate.Executables).FirstOrDefault();

        if (exe is null) return (null, "", null);

        var reported = RunVersion(exe, ["--version"]);
        if (reported is null)
            return (exe, "", "启动失败：文件存在但无法执行（可能是指向缺失二进制的启动脚本）");

        return (exe, reported, null);
    }

    /// <summary>
    /// Finds the node script behind a launcher shim. The shim lives beside a
    /// <c>node_modules</c> folder, and <paramref name="EngineCandidate.ExplicitPath"/> is the
    /// path inside that folder — not a path relative to the shim itself.
    /// </summary>
    private static string? ResolveNodeScript(EngineCandidate candidate)
    {
        var packageRelative = candidate.ExplicitPath;
        if (string.IsNullOrWhiteSpace(packageRelative)) return null;

        // The app ships its own Pi (and PiAgentLocator starts that copy). Prefer it over a global
        // install, otherwise a machine with only the bundled engine would list Pi as available
        // while FairyCodeTool refuses to dispatch because the registry found nothing.
        if (candidate.Id == "pi")
        {
            var overridden = Environment.GetEnvironmentVariable("FAIRY_PI_CLI");
            if (!string.IsNullOrWhiteSpace(overridden) && File.Exists(overridden)) return overridden;

            var vendored = Path.Combine(
                AppContext.BaseDirectory, PiAgentVendored.FolderName, "dist", "bundle", "cli.js");
            if (File.Exists(vendored)) return vendored;
        }

        foreach (var shim in FromPath(candidate.Executables))
        {
            var dir = Path.GetDirectoryName(shim);
            if (string.IsNullOrEmpty(dir)) continue;
            var combined = Path.Combine(dir, packageRelative);
            if (File.Exists(combined)) return combined;
        }

        // A globally installed package can also sit outside PATH.
        foreach (var root in new[] { @"D:\npm-global", @"C:\npm-global", @"D:\npm-global\node_modules" })
        {
            var combined = Path.Combine(root, packageRelative);
            if (File.Exists(combined)) return combined;
        }

        return null;
    }

    private static string? RunVersion(string? fileName, string[] arguments)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo);
            if (process is null) return null;
            // Detection is synchronous on purpose: it runs once at startup and once when the
            // user clicks 检测, never on a UI-critical path.
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            var stdout = process.StandardOutput.ReadToEnd().Trim();
            var stderr = process.StandardError.ReadToEnd().Trim();
            if (process.ExitCode != 0) return null;
            var text = stdout.Length > 0 ? stdout : stderr;
            return FirstLine(text);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string FirstLine(string value)
    {
        var line = value.Replace("\r", string.Empty).Split('\n').FirstOrDefault()?.Trim() ?? string.Empty;
        return line.Length == 0 ? "" : line.Length <= 40 ? line : line[..40];
    }

    private static string? FindNode()
    {
        foreach (var candidate in FromPath(["node.exe", "node"]))
            if (File.Exists(candidate)) return candidate;
        var programFiles = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        return File.Exists(programFiles) ? programFiles : null;
    }

    private static IEnumerable<string> FromPath(IReadOnlyList<string> fileNames)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) yield break;
        foreach (var raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var fileName in fileNames)
            {
                string candidate;
                try { candidate = Path.Combine(raw.Trim('"'), fileName); }
                catch (ArgumentException) { continue; }
                if (File.Exists(candidate)) yield return candidate;
            }
        }
    }

    internal enum ProbeStyle
    {
        /// <summary>A node script run through the node runtime (Pi Agent).</summary>
        NodeScript,
        /// <summary>A standalone executable or launcher shim.</summary>
        Executable
    }

    private sealed record EngineCandidate(
        string Id,
        string DisplayName,
        string[] Executables,
        ProbeStyle Probe,
        string? ExplicitPath,
        bool CanDispatch,
        string Note);
}
