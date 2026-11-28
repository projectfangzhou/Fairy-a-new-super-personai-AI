#Requires -Version 5.1
<#
.SYNOPSIS
    跑遍 PC/Tests 下所有自检套件；只要有任何一个没过，就以非 0 退出。

.DESCRIPTION
    以前"全量套件全绿"指的是"这次记得跑的那几个"。这个脚本把清单变成仓库里的一件东西：
    凡是 PC/Tests 下带 *.Tests.csproj 的目录都是一个套件，逐个编译、运行、判定。

    唯一例外是 DeskBench：它是一个长期驻留的 bench，起一个看板端口等人或模拟器来驱动，
    本身没有通过/失败的概念，跑它会永远不退出。

    两个环境处理：
      - TMP/TEMP 指到仓库 .tmp 下的临时目录。用户 temp 不可写或被杀软锁住时，套件会
        因为"建不了临时目录"整片变红，看起来像套件坏了——那种红没有信息量。
      - dotnet 优先用 Program Files 下的（PATH 里那个可能是旧 SDK）。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1 -Only LocalSend,Clipboard
#>
param(
    [string[]] $Only = @(),
    [int] $TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'

$testsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoDir = Split-Path -Parent (Split-Path -Parent $testsDir)

$scratch = Join-Path $repoDir '.tmp\suite-run'
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$env:TMP = $scratch
$env:TEMP = $scratch

$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

$notASuite = @{
    DeskBench = 'long-running bench: binds a dashboard port and waits for a human or emulator'
}

$projects = Get-ChildItem $testsDir -Directory |
    ForEach-Object { Get-ChildItem $_.FullName -Filter *.Tests.csproj -File -ErrorAction SilentlyContinue } |
    Where-Object { $notASuite.Keys -notcontains (Split-Path -Leaf (Split-Path -Parent $_.FullName)) } |
    Sort-Object Name

if ($Only.Count -gt 0) {
    $projects = $projects | Where-Object {
        $name = Split-Path -Leaf (Split-Path -Parent $_.FullName)
        $Only -contains $name
    }
    $missing = $Only | Where-Object {
        $wanted = $_
        -not ($projects | Where-Object { (Split-Path -Leaf (Split-Path -Parent $_.FullName)) -eq $wanted })
    }
    if ($missing) { Write-Host "unknown suite(s): $($missing -join ', ')" -ForegroundColor Red; exit 2 }
}

$results = @()
foreach ($project in $projects) {
    $name = Split-Path -Leaf (Split-Path -Parent $project.FullName)
    $stdout = Join-Path $scratch "$name.out.txt"
    $stderr = Join-Path $scratch "$name.err.txt"
    Remove-Item $stdout, $stderr -ErrorAction SilentlyContinue

    $build = & $dotnet build $project.FullName -c Release -v q --nologo 2>&1
    if ($LASTEXITCODE -ne 0) {
        $why = ($build | Select-String -Pattern 'error ' | Select-Object -First 2) -join ' | '
        $results += [pscustomobject]@{ Suite = $name; State = 'BUILD-FAIL'; Detail = $why }
        continue
    }

    $exe = Get-ChildItem (Join-Path (Split-Path -Parent $project.FullName) 'bin\Release') -Filter *.exe -Recurse -File |
        Where-Object { $_.Name -notmatch '^MyAiAssistant' } | Select-Object -First 1
    if (-not $exe) {
        $results += [pscustomobject]@{ Suite = $name; State = 'NO-EXE'; Detail = '' }
        continue
    }

    $process = Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr -WindowStyle Hidden
    $finished = $process.WaitForExit($TimeoutSeconds * 1000)
    if (-not $finished) {
        try { Stop-Process -Id $process.Id -Force -ErrorAction Stop } catch { }
        $results += [pscustomobject]@{ Suite = $name; State = 'TIMEOUT'; Detail = ">$($TimeoutSeconds)s" }
        continue
    }

    # A failed assertion throws out of the suite's Assert(), so it lands on stderr
    # ("Unhandled exception. System.Exception: FAILED: <name>") and the stdout line that would have
    # said "All N checks passed." never gets printed. Only stderr is searched: a suite is free to
    # print the words "failed" or "error" on stdout while describing what it deliberately refused to
    # do (UdaNotification does exactly that), and -match is case-insensitive here.
    $errLines = @(Get-Content $stderr -ErrorAction SilentlyContinue | Where-Object { $_.Trim() })
    $lines = @(Get-Content $stdout -ErrorAction SilentlyContinue | Where-Object { $_.Trim() })

    $failure = $errLines | Where-Object { $_ -match 'FAILED|Unhandled exception|TIMEOUT' } | Select-Object -First 1
    if (-not $failure -and $lines.Count -and $lines[-1] -notmatch 'passed|^PASS')
    {
        $failure = $lines[-1]
    }

    if ($failure) {
        $results += [pscustomobject]@{ Suite = $name; State = 'FAIL'; Detail = $failure.Trim() }
        continue
    }

    $last = if ($lines.Count) { $lines[-1] } else { '' }
    if ($last -match 'passed|^PASS') {
        $results += [pscustomobject]@{ Suite = $name; State = 'PASS'; Detail = $last.Trim() }
    } else {
        $results += [pscustomobject]@{ Suite = $name; State = 'UNKNOWN'; Detail = 'no verdict printed' }
    }
}

foreach ($result in $results) {
    $colour = switch ($result.State) { 'PASS' { 'Green' } 'UNKNOWN' { 'Yellow' } default { 'Red' } }
    Write-Host ('{0,-22} {1,-12} {2}' -f $result.Suite, $result.State, $result.Detail) -ForegroundColor $colour
}

$bad = @($results | Where-Object { $_.State -ne 'PASS' })
Write-Host ''
Write-Host ("{0} suites, {1} passed, {2} not passed." -f $results.Count, ($results.Count - $bad.Count), $bad.Count)
if ($bad.Count -gt 0) { exit 1 }
exit 0
