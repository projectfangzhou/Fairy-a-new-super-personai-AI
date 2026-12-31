; 仙灵（FairyAI）Windows 安装脚本 —— Inno Setup 6 / 7
;
; 构建前先跑：dotnet build PC\MyAiAssistant.csproj -c Release
; 应用首次启动会自己弹纸/墨配置向导，所以安装器不再写 config.json，
; 也不再问 API Key —— 旧版那套小写 JSON 与现在的 AppConfig 大小写不匹配，
; 写进去既读不出来，还会把已有配置覆盖掉。

#define MyAppName "仙灵"
; 对外版本名：仙灵  alpha 3（两个空格）；V3.0.0 只是测试代号，不再作为对外版本号。
#define MyAppVersion "仙灵  alpha 3"
; 内部更新号：只用于更新清单排序与包文件名，必须保持 SemVer 形状，alpha.2 客户端才能发现本版。
#define MyAppTechnicalVersion "3.0.0-alpha.3"
; 安装器 PE 版本资源必须是数字，不能显示中文/空格。
#define MyAppVersionNumeric "3.0.0.3"
#define MyAppPublisher "仙灵"
#define MyAppExeName "MyAiAssistant.exe"
; /DVERIFY_BUILD 只用于本机验证：跳过 Add/Remove 卸载注册表项（火绒会拦截未签名安装器写 HKCU）。
; 正式发布包不加这个 define，行为不变。
#ifdef VERIFY_BUILD
  #define BuildSuffix "-verify"
#else
  #define BuildSuffix ""
#endif

[Setup]
AppId={{F8A3B2C1-D4E5-6F78-9A0B-C1D2E3F4A5B6}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersionNumeric}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputDir=Output
OutputBaseFilename=FairyAI_Setup_{#MyAppTechnicalVersion}{#BuildSuffix}
; 构建机 8 GB，ultra64 在浏览器/模拟器并行时会 OOM；fast 让打包可稳定重复。
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
DisableDirPage=no
SetupIconFile=..\Assets\appicon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
#ifdef VERIFY_BUILD
; 仅验证包：不写 HKCU 卸载项，避免本机火绒拦截未签名安装器。
CreateUninstallRegKey=no
#endif

[Files]
Source: "..\bin\Release\net10.0-windows\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\Dependencies\Everything\*"; DestDir: "{app}\Everything"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "cloudflare-worker.js"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\BlenderAddon\fairyai_image_to_3d.py"; DestDir: "{app}\BlenderAddon"; Flags: ignoreversion
Source: "deploy_blender_addon.bat"; DestDir: "{app}\BlenderAddon"; Flags: ignoreversion
Source: "skills\*.md"; DestDir: "{app}\skills"; Flags: ignoreversion
Source: "deploy_skills.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "Bots\*"; DestDir: "{app}\Bots"; Flags: ignoreversion recursesubdirs createallsubdirs
; 签名更新检查的客户端配置。放在应用目录，安装器不写 %APPDATA%：
; 未签名安装器写用户 AppData 可能被安全软件拦截；应用从 exe 同目录读取，
; 用户仍可用 %APPDATA%\FairyAI\updates.json 覆盖。信任锚是编进 exe 的公钥。
Source: "updates.json"; DestDir: "{app}"; Flags: ignoreversion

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
  { 机器级的 .NET 10 在 Program Files 下；PATH 里的用户级 dotnet 可能只列 8.x，
    直接问 PATH 会让安装器误以为没装而联网下载。优先查 Program Files。 }
  Result := Exec('cmd.exe', '/c ""%ProgramFiles%\dotnet\dotnet.exe" --list-runtimes 2>nul | findstr /C:"Microsoft.WindowsDesktop.App 10."', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  if not Result then
    Result := Exec('cmd.exe', '/c dotnet --list-runtimes 2>nul | findstr /C:"Microsoft.WindowsDesktop.App 10."', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function IsWebView2Installed(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec('cmd.exe', '/c reg query "HKLM\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" /v pv', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;
