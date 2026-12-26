; 仙灵（FairyAI）Windows 安装脚本 —— Inno Setup 6 / 7
;
; 构建前先跑：dotnet build PC\MyAiAssistant.csproj -c Release
; 应用首次启动会自己弹纸/墨配置向导，所以安装器不再写 config.json，
; 也不再问 API Key —— 旧版那套小写 JSON 与现在的 AppConfig 大小写不匹配，
; 写进去既读不出来，还会把已有配置覆盖掉。

#define MyAppName "仙灵"
#define MyAppVersion "3.0.0-alpha.1"
#define MyAppPublisher "仙灵"
#define MyAppExeName "MyAiAssistant.exe"

[Setup]
AppId={{F8A3B2C1-D4E5-6F78-9A0B-C1D2E3F4A5B6}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputDir=Output
OutputBaseFilename=FairyAI_Setup_{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
DisableDirPage=no
SetupIconFile=..\Assets\appicon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}

[Files]
Source: "..\bin\Release\net10.0-windows\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\Dependencies\Everything\*"; DestDir: "{app}\Everything"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "cloudflare-worker.js"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\BlenderAddon\fairyai_image_to_3d.py"; DestDir: "{app}\BlenderAddon"; Flags: ignoreversion
Source: "deploy_blender_addon.bat"; DestDir: "{app}\BlenderAddon"; Flags: ignoreversion
Source: "skills\*.md"; DestDir: "{app}\skills"; Flags: ignoreversion
Source: "deploy_skills.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "Bots\*"; DestDir: "{app}\Bots"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
; 没有 .NET 10 桌面运行时就先装（约 55 MB，静默）
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""$u='https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe'; $o=Join-Path $env:TEMP 'fairyai-dotnet10.exe'; Invoke-WebRequest $u -OutFile $o -UseBasicParsing; Start-Process $o -ArgumentList '/install /quiet /norestart' -Wait"""; \
    StatusMsg: "正在安装 .NET 10 桌面运行时（约 55 MB）..."; Flags: runhidden waituntilterminated; \
    Check: not IsDotNet10DesktopInstalled

; Live2D / 网页看板需要 WebView2
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""$u='https://go.microsoft.com/fwlink/p/?LinkId=2124703'; $o=Join-Path $env:TEMP 'fairyai-webview2.exe'; Invoke-WebRequest $u -OutFile $o -UseBasicParsing; Start-Process $o -ArgumentList '/silent /install' -Wait"""; \
    StatusMsg: "正在安装 WebView2 运行时..."; Flags: runhidden waituntilterminated; \
    Check: not IsWebView2Installed

; 可选集成：Blender 插件与技能包（静默安装时不动用户的 Blender 目录）
Filename: "{app}\BlenderAddon\deploy_blender_addon.bat"; \
    StatusMsg: "正在部署 Blender 插件..."; Flags: runhidden waituntilterminated skipifsilent

Filename: "{app}\deploy_skills.bat"; \
    StatusMsg: "正在部署技能包..."; Flags: runhidden waituntilterminated skipifsilent

Filename: "{app}\{#MyAppExeName}"; \
    Description: "启动仙灵"; Flags: nowait postinstall skipifsilent

[Code]
function IsDotNet10DesktopInstalled(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec('cmd.exe', '/c dotnet --list-runtimes | findstr /C:"Microsoft.WindowsDesktop.App 10."', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function IsWebView2Installed(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec('cmd.exe', '/c reg query "HKLM\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" /v pv', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;
