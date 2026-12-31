using System.Diagnostics;
using System.IO;
using System.Text;

namespace MyAiAssistant.Services;

/// <summary>Everything the detached update helper needs. The app path is the executable that was
/// running when the update was staged, so a relaunch after silent install lands in the same
/// installation (the installer keeps its own directory when it upgrades).</summary>
public sealed record UpdateInstallPlan(string InstallerPath, string AppPath, string LogPath,
    int WaitForProcessId, bool Relaunch, bool Quiet);

/// <summary>
/// Starts the downloaded installer after this process exits. The installer is launched by a
/// short PowerShell helper rather than by the app itself: Windows cannot replace a running
/// executable, so the old process must finish first. The helper waits for the old PID, runs
/// Inno Setup silently (no prompts, no reboot), and relaunches the app only when the user
/// chose "restart and install". The installer remains per-user (PrivilegesRequired=lowest),
/// so this never asks for elevation.
/// </summary>
public static class UpdateInstaller
{
    public const string ScriptName = "apply-update.ps1";

    /// <summary>Builds the helper script. Kept separate from launching so tests can inspect the
    /// exact arguments and quoting without spawning anything.</summary>
    public static string BuildScript(UpdateInstallPlan plan)
    {
        var relaunch = plan.Relaunch ? "$true" : "$false";
        // Static flags only; paths go through ProcessStartInfo.FileName/WorkingDirectory, so there
        // is no command-line quoting to get wrong.
        var arguments = plan.Quiet
            ? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP-"
            : "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP-";
        var installerDirectory = Path.GetDirectoryName(plan.InstallerPath) ?? "";
        var appDirectory = Path.GetDirectoryName(plan.AppPath) ?? "";
        // Start-Process is deliberately avoided: in a hidden Windows PowerShell it can block
        // before creating the child process. System.Diagnostics.Process.Start is the primitive
        // Start-Process itself uses, and behaves the same in interactive and hidden sessions.
        return $$"""
            $ErrorActionPreference = 'Stop'
            $log = {{Quote(plan.LogPath)}}
            function Write-UpdateLog([string]$message) {
                try { Add-Content -LiteralPath $log -Value ("[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $message) -Encoding UTF8 } catch { }
            }
            function Start-UpdateProcess([string]$file, [string]$arguments, [string]$workingDirectory) {
                $info = New-Object System.Diagnostics.ProcessStartInfo
                $info.FileName = $file
                $info.Arguments = $arguments
                $info.WorkingDirectory = $workingDirectory
                $info.UseShellExecute = $false
                $info.CreateNoWindow = $true
                return [System.Diagnostics.Process]::Start($info)
            }
            Write-UpdateLog 'update helper started'
            try {
                $old = Get-Process -Id {{plan.WaitForProcessId}} -ErrorAction SilentlyContinue
                if ($null -ne $old) { try { [void]$old.WaitForExit(20000) } catch { } }
                Start-Sleep -Milliseconds 900
                Write-UpdateLog 'starting installer'
                $installer = Start-UpdateProcess -file {{Quote(plan.InstallerPath)}} -arguments '{{arguments}}' -workingDirectory {{Quote(installerDirectory)}}
                $finished = $installer.WaitForExit(600000)
                if (-not $finished) {
                    Write-UpdateLog 'installer did not finish within 600 seconds'
                } else {
                    $exitCode = $installer.ExitCode
                    Write-UpdateLog ('installer exit code ' + $exitCode)
                    if ($exitCode -eq 0 -and {{relaunch}}) {
                        Write-UpdateLog 'relaunching app'
                        [void](Start-UpdateProcess -file {{Quote(plan.AppPath)}} -arguments '' -workingDirectory {{Quote(appDirectory)}})
                        Write-UpdateLog 'app relaunched'
                    }
                }
            } catch {
                Write-UpdateLog ('update failed: ' + $_.Exception.Message)
            } finally {
                try { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue } catch { }
            }
            """;
    }

    /// <summary>Writes the helper next to the staged installer and launches it hidden. Returns
    /// false (with a readable reason) instead of throwing so the caller can keep the app open
    /// and show the error.</summary>
    public static (bool Ok, string Message) TryLaunch(UpdateInstallPlan plan)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(plan.InstallerPath) || !File.Exists(plan.InstallerPath))
                return (false, "找不到已下载的安装包。");
            if (!string.Equals(Path.GetExtension(plan.InstallerPath), ".exe", StringComparison.OrdinalIgnoreCase))
                return (false, "更新安装包不是可执行文件。");
            if (plan.Relaunch && (string.IsNullOrWhiteSpace(plan.AppPath) || !File.Exists(plan.AppPath)))
                return (false, "找不到当前应用的可执行文件，无法重启。");
            if (plan.WaitForProcessId <= 0)
                return (false, "无法确定当前进程。");
            var directory = Path.GetDirectoryName(Path.GetFullPath(plan.LogPath));
            if (string.IsNullOrEmpty(directory)) return (false, "更新日志目录无效。");
            Directory.CreateDirectory(directory);

            var scriptPath = Path.Combine(directory, ScriptName);
            File.WriteAllText(scriptPath, BuildScript(plan), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell)) powershell = "powershell.exe";
            var start = new ProcessStartInfo
            {
                FileName = powershell,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = directory,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", scriptPath })
                start.ArgumentList.Add(argument);
            using var helper = Process.Start(start);
            if (helper is null) return (false, "无法启动更新助手进程。");
            return (true, plan.Relaunch ? "正在退出并安装更新…" : "退出时将安装更新。");
        }
        catch (Exception ex)
        {
            return (false, "无法启动更新助手：" + ex.Message);
        }
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
