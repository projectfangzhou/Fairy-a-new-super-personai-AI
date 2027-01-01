# 自动更新

这份文档说明自动更新的信任锚、PC 端行为、Android / Linux 的边界、验证到哪一步、哪些没做。

## 一句话

**2027-01-01 已发布 `仙灵  alpha 3`（内部更新号 `3.0.0-alpha.3`），自动更新随本版启用。** 当前下载的三端包都内置 `updates.json`：Windows 默认自动下载并校验，退出时静默安装或更新窗口「立即重启并安装」；Android 自动下载 APK 后经系统安装器由用户确认；Linux 只下载暂存、不自动安装。**已发布的 alpha.2 只提示、不会自动下载**，因此从 alpha.2 升级到本版必须手动下载安装包；本版之后的真实自动更新全链路（真实下载 → 退出/重启安装）尚未验收。下面描述的行为已在 alpha 3 包中，但离线测试/构建通过不等于真实链路已验收；边界见「验证到哪一步」。

## 为什么这样做

更新必须能在不依赖操作系统代码签名的情况下，判断“这个安装包是不是仙灵签发的、有没有被替换或回滚”。Windows 安装包目前仍未签名（SignPath 尚未获批），SmartScreen 只会提示“未知发布者”，不能作为信任依据。因此信任锚放在离线签名密钥上：

- **清单 ECDSA P-256 + SHA-256（IEEE P1363）**：`update-manifest.json` 外层、每个平台条目、以及条目的 `url` 与 `sha256` 都在签名范围内；公钥 `PinnedUpdateKey` **编译进客户端**（PC、Android、Linux 共用同一把）。
- **配置不是信任锚**：`updates.json` 位于用户可写位置（Windows 应用目录或 `%APPDATA%\FairyAI`；Android 随 APK 内置、AppData 可覆盖；Linux 随包或 `~/.config/fairyai`），只提供 `manifest_url` 与 `public_key`；公钥与编译进客户端的 `PinnedUpdateKey` 不一致会被拒绝（`key-mismatch`）。
- **防回滚**：本机记录公钥指纹、sequence 与清单摘要；sequence 变小、同一 sequence 换摘要、指纹不符或状态文件损坏都拒绝。
- **下载不是“拿到 URL 就信”**：URL 来自已验签的清单，但仍然只接受 HTTPS；重定向由下载器**手动跟随**（最多 5 跳，每一跳重新按公网 HTTPS 校验：`https`、443 端口、无 userinfo、无 fragment、必须是带点的公网域名——不接受 IP、localhost 或内网保留后缀）；不携带凭据；PC 上限 512 MB（Android 300 MB）；边写临时文件边算 SHA-256；只有哈希与签名清单一致才原子改名为暂存文件；Windows 在把暂存文件交给更新助手前再算一次哈希，文件被替换或损坏就拒绝启动；Android 在打开系统安装器前复算（2027-01-01 自查后补入源码，alpha.3 已发布 APK 仍是下载时校验），系统安装器还会核验 APK 发布签名。**更新助手启动到安装器执行之间不再次校验（同用户本地进程的 TOCTOU 风险见「限制与风险」），尚未修复。**
- **签名边界**：清单签名只用于更新校验，不是安装包/APK 代码签名。Windows 安装包仍未签名，自动更新不依赖也不产生 SmartScreen 信誉；Android APK 仍由发布密钥签名，由系统安装器核验。

## 代码在哪

| 文件 | 管什么 |
| --- | --- |
| `PC/Services/SignedUpdateManifest.cs` | 清单/配置解析、签名校验、`SafeUrl`、防回滚状态、SemVer 形状比较 |
| `PC/Services/SignedUpdateService.cs` | 检查循环、发现新版、`DownloadAsync`、暂存/复用、`TryStartInstall` / `TryStartInstallOnExit`、自动更新偏好 |
| `PC/Services/UpdateDownloader.cs` | 仅 HTTPS、手动重定向、逐跳校验、大小上限、流式 SHA-256、`.part` 原子改名、失败清理、安装前 `FileMatchesSha256` |
| `PC/Services/UpdateInstaller.cs` | 生成并启动 PowerShell 安装助手（等待旧进程、静默运行安装器、按需重启、日志、脚本自删） |
| `PC/Services/UpdatePreferences.cs` | `%APPDATA%\FairyAI\update-settings.json` 的 `autoUpdate` 偏好（默认开） |
| `PC/Services/PinnedUpdateKey.cs` | 编译进客户端的更新公钥 |
| `PC/Windows/UpdateWindow.xaml` / `.xaml.cs` | 更新窗口：当前版本、状态、进度、自动更新开关、检查/下载/立即重启并安装/打开发布页 |
| `PC/App.xaml.cs` | 接线：`SignedUpdateService` 构造与 `Start()`；`UpdateAvailable`/`UpdateReady` → 通知/自动下载；`OnExit` 调 `TryStartInstallOnExit`；托盘「检查更新」打开窗口 |
| `Android/Services/SignedUpdateService.cs` | Android 的检查、自动/手动下载、偏好、状态；使用共享清单验签与 SemVer 规则 |
| `Android/Services/UpdateDownloader.cs` | Android 下载器（300 MB 上限、60 秒响应头/读空闲超时） |
| `Android/Platforms/Android/AndroidUpdateInstaller.cs` | FileProvider + `ACTION_VIEW` 调系统安装器；Android 8+ 未知来源授权引导 |
| `Linux/MainWindow.cs` | Linux 的检查循环、自动/手动下载、暂存、更新卡片与状态栏 |
| `Linux/updates.json`、`PC/Installer/updates.json` | 同一份 `manifest_url` + `public_key`；Linux 构建/发布时复制到输出目录 |
| `site/update-manifest.json`、`site/docs/updates.html` | 当前清单（sequence 6，alpha.3）与对外说明 |

## PC 端行为

- **检查**：启动后检查一次，之后每 6 小时一次（`CheckInterval` = 6h）；单次清单请求超时 15 秒，只接受 `200` + `application/json`。验签、防回滚、90 天有效期都在接受之前；失败只让本次检查记为 `error` 等状态，不影响本地使用。
- **自动更新默认开启**：`update-settings.json` 里的 `autoUpdate`，默认 `true`。发现新版时：
  - 自动更新开：后台 `DownloadAsync()` 下载安装包到 `%LOCALAPPDATA%\FairyAI\Updates\FairyAI_Setup_<版本>.exe`；已存在且哈希与清单一致的文件直接复用；下载并校验完成后发 `UpdateReady`，托盘通知「仙灵更新已就绪」（文案写明退出时自动安装，也可立即重启安装）；失败时托盘通知可读原因，可重试。
  - 自动更新关：只发「仙灵有新版本」通知，不自动下载；更新窗口里可手动「下载更新」，下载后仍可点「立即重启并安装」。
- **安装时机**：只在用户退出仙灵或点击「立即重启并安装」时执行，不会在用户工作期间自行关闭/安装。
  - 正常退出：`App.OnExit` 调 `TryStartInstallOnExit` → 自动更新开启且已有校验通过的暂存文件时启动助手，`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP-`，**不重启、不自动拉起**，下次启动即新版。
  - 立即重启并安装：更新窗口调 `TryStartInstall(relaunch: true, quiet: false, ...)`，`/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP-`（显示安装进度），退出后由助手安装并在退出码 0 时重新拉起应用。
  - 自动更新关：退出时 `TryStartInstallOnExit` 直接返回“自动更新已关闭，退出时不安装”；从窗口点「立即重启并安装」仍可安装（`TryStartInstall` 不检查开关）。
- **安装助手**：`UpdateInstaller` 在暂存目录写 `apply-update.ps1`，以隐藏的 Windows PowerShell 启动。脚本等待旧 PID 退出（最多 20 秒）、休眠约 0.9 秒、运行安装器（最多等 10 分钟）、把退出码与结果写入 `%LOCALAPPDATA%\FairyAI\Updates\install.log`；仅当退出码为 0 且 `relaunch=true` 才重启；完成后自删。脚本用 `System.Diagnostics.Process` 而不是 `Start-Process`——本机实测 `Start-Process` 在隐藏的 Windows PowerShell 里会阻塞在创建子进程之前（见 `.tmp/smoke-tmp/` 的调试记录）。
- **权限**：Inno 安装器仍是 per-user（`PrivilegesRequired=lowest`），助手不请求管理员/UAC；不会提权安装。
- **托盘与窗口**：托盘菜单「检查更新」打开 `UpdateWindow`；窗口显示当前版本、状态、进度、自动更新开关、检查更新/下载更新/立即重启并安装/打开发布页。自动更新开关持久化到 `update-settings.json`，损坏或缺失时回退为默认开启，不阻塞启动。
- **安装前再校验（Windows）**：`TryStartInstall` 重新计算暂存文件 SHA-256，与清单不一致就拒绝并提示重新下载；`InstallStarted` 闩锁避免退出时重复启动助手，也避免重复安装。Android 于 2027-01-01 源码补上 `VerifyReadyAsync`（`Android/App.xaml.cs` 与 `Android/Pages/SettingsPage.xaml.cs` 打开系统安装器前复算；`DiscardReady` 清除被替换的暂存文件），alpha.3 已发布 APK 尚未包含该补丁。
- **清理**：就绪/下载完成后按平台清理旧安装包（保留当前就绪文件）；只删除 `FairyAI_Setup_*.exe` / `FairyAI-Linux-*.tar.gz` 模式的文件，失败不阻塞更新。
- **已发布的 alpha.2（历史）**：只有检查与提示（`UpdateAvailable` → 通知），没有自动下载与安装代码；从 alpha.2 升级到 `仙灵  alpha 3` 需手动下载，不存在“alpha.2 → alpha.3 自动安装”的路径。

## Android

- **随包配置**：`Android/Resources/Raw/updates.json`（与 `PC/Installer/updates.json` 同一 `manifest_url` 与公钥；AppData 同名文件可覆盖；信任锚仍是编译进 APK 的 `PinnedUpdateKey`）。
- **检查与下载**：SemVer 形状比较；前台激活/恢复立即检查，之后每 6 小时一次；默认自动更新开启（`updates-prefs.json`，默认 `true`）。发现新版自动下载 APK 到应用目录，仅 HTTPS、手动跟随最多 5 跳并逐跳校验、300 MB 上限、流式 SHA-256、`.part` 原子改名；已有哈希一致的文件直接复用。
- **安装**：校验通过后 App 弹「更新已下载…现在安装吗？」，点「安装」经 FileProvider（`${applicationId}.fileprovider`，路径为应用目录 `updates/`）用 `ACTION_VIEW` + `application/vnd.android.package-archive` 调系统安装器；Android 8+ 若 `canRequestPackageInstalls` 为 false，先打开 `ACTION_MANAGE_UNKNOWN_APP_SOURCES` 引导并给可读提示；无安装器/失败都有可读提示。**没有静默安装路径**，系统安装器会再让用户确认并校验 APK 的发布密钥签名。
- **界面**：设置页「软件更新」卡片（当前版本、自动更新开关、检查更新/下载更新/安装更新、进度与状态）；App 与设置页共用同一个服务实例，只有 App 弹更新/安装提示。关闭自动更新后仍检查并提示「发现新版本」，可手动下载/安装；自动下载失败每个版本提示一次。
- **签名边界**：清单验签只验证版本、URL 与 SHA-256，不等于 APK 代码签名。
- **构建与验收边界**：Debug 构建成功，但 Debug APK 是 fast deployment 壳（增量构建只更新程序集，不重打包 APK 壳），**不是最终自包含安装包**；**alpha.3 Release 签名构建成功**（`RELEASE_BUILD_EXIT=0`，24 警告/0 错误，9:10；APK 62,719,903 B / SHA-256 `e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe`，`versionName=仙灵  alpha 3`、`versionCode=3000003`；`apksigner` v2+v3 通过，1 个签名者 `CN=ProjectARK`，证书 SHA-256 `540651f744cefa788c9cbef3926839cede83ae7e4cd79fab3c0abd211ea78b82`；含 `assets/updates.json`、`res/xml/file_paths.xml` 与合并清单 `REQUEST_INSTALL_PACKAGES` + FileProvider；**Release APK 才是自包含最终安装包**，已随 `仙灵  alpha 3` 发布）。**真机安装、未知来源授权、系统安装器确认、真实 APK 自动下载仍未验收**。

## Linux

- **随包配置**：`Linux/updates.json`（与 `PC/Installer/updates.json` 逐字节相同；`~/.config/fairyai/updates.json` 可覆盖）；偏好与回滚状态在 `~/.config/fairyai/update-settings.json`、`~/.config/fairyai/updates-state.json`。
- **行为**：`Update.CheckAutomatically` 控制自动检查并下载；开启时启动检查一次、之后每 6 小时一次，发现新版自动下载 `FairyAI-Linux-<版本>-linux-x64.tar.gz` 到 `~/.local/share/fairyai/updates/` 并校验 SHA-256；关闭后停止自动检查并取消在途自动下载，手动检查/下载仍可点。
- **不自动安装**：不解压、不覆盖、不运行下载的归档；`SignedUpdateService.TryStartInstall` 在非 Windows 直接拒绝并返回说明。就绪后状态栏/设置页显示路径与「Linux 预览版不自动安装；退出后解压替换（或到发布中心手动下载）」。
- **本版包已包含该接线**：`FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz` 随带 `updates.json`，二进制使用技术版本 `3.0.0-alpha.3`（显示名映射为 `仙灵  alpha 3`）；已发布 alpha.2 tar 没有更新接线。详见 [linux-client.md](linux-client.md)。

## 验证到哪一步

| 项 | 结果 | 证据 |
| --- | --- | --- |
| PC `SignedUpdates` | **118 项通过**（验签、防回滚、SemVer、公开显示名/内部更新号分离、下载重定向/哈希/超限/取消/复用、更新助手脚本与安装决策；含模拟 Linux 分支的 `ubuntu` 条目选择、tar.gz 暂存路径与拒绝安装） | `PC/Tests/SignedUpdates`（`.tmp/alpha3/`，2027-01-01 复跑） |
| PC `Startup` 接线 | **19 项通过**（订阅 `UpdateAvailable`/`UpdateReady`、`Start()`、`OnExit` 的 `TryStartInstallOnExit`/`InstallStarted`、`DownloadUpdateAsync`） | `PC/Tests/Startup`（`.tmp/suite-run/Startup.out.txt`） |
| 更新助手（假安装器 smoke） | **17 项通过**：`/SILENT` + 退出 0 重启、`/VERYSILENT` 不重启、退出码 3 不重启、日志、脚本自删 | `.tmp/update-install-smoke/smoke.log`（`SMOKE=17 checks passed`） |
| 真实清单联网检查 | **PASS**（`LIVE_UPDATE_CHECK=PASS`）：`3.0.0-alpha.3` = `current`；`3.0.0-alpha.2` / `3.0.0-alpha.1` = `available` 并通知 `3.0.0-alpha.3`；清单外层与三条平台条目验签通过；线上清单与 `site/update-manifest.json` 逐字节一致 | `.tmp/alpha3/live-update.log`、`.tmp/alpha3/live-download.log` |
| 真实小文件公网 HTTPS 下载 + 哈希 | **PASS**（`LIVE_PUBLIC_DOWNLOAD=PASS`）：用同一个 `UpdateDownloader` 下载 `https://projectark-fairy.de5.net/update-manifest.json`，落盘文件与 `site/update-manifest.json` 逐字节一致（SHA-256 `425cbfb9…`） | `.tmp/alpha3/live-public.log`、`.tmp/alpha3/stage-public/update-manifest.json` |
| 121 MB GitHub 安装包真实下载 | **PASS**（`LIVE_UPDATE_CHECK=PASS`，`--download`）：用 `UpdateDownloader` 从 GitHub Release 真实下载 Windows 安装包 121,432,007 B，SHA-256 与清单一致（`downloadOk=True`、`staged=121432007B`、`shaMatches=True`）；此前本机加速器超时的问题本轮已跑通 | `.tmp/alpha3/live-download.log`（`old alpha.2` 路径触发下载与暂存） |
| Android `SignedUpdates` | **124 项通过**（`All 124 checks passed.`）；Release 签名构建成功（`RELEASE_BUILD_EXIT=0`，24 警告/0 错误，9:10；APK 62,719,903 B / SHA-256 `e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe`，`versionName=仙灵  alpha 3`、`versionCode=3000003`；`apksigner` v2+v3，`CN=ProjectARK`，证书 SHA-256 `540651f744cefa788c9cbef3926839cede83ae7e4cd79fab3c0abd211ea78b82`；含 `assets/updates.json`、`res/xml/file_paths.xml` 与合并清单 `REQUEST_INSTALL_PACKAGES` + FileProvider）；**真机安装未验收**（本版 Release APK 已发布） | `.tmp/alpha3/android-build.log`、`.tmp/alpha3/FairyAI-Android-3.0.0-alpha.3.apk` |
| Linux 套件 | **121 项通过**；`dotnet publish Linux/Linux.csproj -c Release -r linux-x64 --self-contained true` 0 错误；publish 输出含 `updates.json`；归档 217 文件 / 40,604,649 B / SHA-256 `0d427690135fad0f07753501269321bfd4c34d63dc8271294303ff37bd12724c` | `.tmp/alpha3/` |
| Android 真实 APK 下载 | **未完成**：本环境对 Android 更新下载的尝试第一次返回 HTTP 502，第二次等待响应头超时（「下载服务器长时间没有响应，已停止等待。」），未取得暂存 APK；该历史尝试针对 alpha.2，alpha.3 的真机下载随真机验收补做 | `.tmp/android-update/live-run.log`、`.tmp/android-update/live-run-attempt1.log` |

**未验证 / 未做（不要当成已验收）**：

- **本版之后的真实自动更新全链路**：已安装的 alpha 3 发现更高版本 → 真实下载、SHA-256 校验、退出时静默安装、重启安装、安装后版本正确——未做。alpha.2 只提示、不会自动下载，所以“alpha.2 → alpha.3 自动安装”不是一条存在的路径；alpha.2 用户需手动下载本版。
- **真实网络下载失败路径**：响应头超时、15 分钟总超时、断网、GitHub 302 后的失败/限流只在单元测试（FakeHandler）与真实小文件上验证；121 MB Windows 安装包的真实下载已通过，但 59.7 MB APK 的真实下载未完成。
- **Android 真机**：系统安装器、未知来源授权、升级后版本、真实自动下载、无安装器提示未验收；Debug APK 为 fast deployment 壳（非最终包），Release APK 已随 `仙灵  alpha 3` 发布但未在真机安装。真机升级/配对步骤见 `docs/checklists/real-device-acceptance-runbook.md`。
- **Linux 真机**：真实网络/TLS、`ubuntu` 分支选择、tar.gz 暂存、更新卡片/状态栏渲染、退出后手动解压替换均未在 Linux 上运行。
- **Windows 真窗口与整链**：更新窗口点击、托盘「检查更新」、退出时真实安装（非假安装器）未做端到端验收；已单独验证真实更新助手 + 真实安装器对真实暂存的安装包 exit 0（`.tmp/alpha3/helper-install.log`），但这不是“已安装 alpha.3 发现 alpha.4 → 下载 → 退出安装 → 重启”的整链。
- **回滚/覆盖**：没有已安装版本回滚机制；失败安装不破坏当前版本由助手逻辑与假安装器 smoke 覆盖，真实安装器失败路径未实测。
- **增量更新**：每次下载完整安装包/APK，没有 delta 更新。
- **无人值守**：Windows 只在用户退出或点「立即重启并安装」时安装，不会静默自动重启；Android 必须用户确认；Linux 不自动安装。

## 限制与风险

- **GitHub 可达性**：部分网络下 GitHub Releases 下载可能很慢或失败；失败会显示并可重试，或改为回发布中心手动下载。下载 URL 与 SHA-256 都在签名清单里，重定向不能换内容。
- **超时**：PC 下载 60 秒响应头超时 / 15 分钟总时长；Android 另有 60 秒读空闲超时；超时后停止等待并清理 `.part`，不留下半成品。
- **未签名安装包**：自动更新依赖离线清单签名 + SHA-256，不依赖 SmartScreen；安装包仍无数字代码签名，SmartScreen 仍可能提示“未知发布者”。
- **签名私钥**：唯一的信任根是离线私钥；私钥泄露等于更新信任被攻破。私钥不入库，也不随包分发。
- **错误提示**：下载/安装失败在更新窗口、托盘通知或设置页显示可读原因；解析失败的清单只记错误，不提示更新。
- **状态文件**：回滚状态损坏时客户端拒绝应用新清单，而不是重置信任（fail closed），需要用户删除 `updates-state.json` 后重试。
- **2027-01-01 发布后安全自查（未修复项，正式版前处理）**：① 更新助手脚本与暂存安装包都在用户可写目录 `%LOCALAPPDATA%\FairyAI\Updates`，`TryStartInstall` 复算哈希后到助手执行安装器之间不再校验（TOCTOU；应用以管理员运行时条件性 High）；② 防回滚状态 `updates-state.json` 与可覆盖的 `updates.json` 均可被本地用户删除/改写，旧清单在 90 天有效期内可被重放（当前没有更高历史版本可降级）；③ 静默安装路径会联网下载并执行未固定哈希的 .NET 10 / WebView2 安装包，且 WebView2 检测只看 HKLM；④ `.part` 崩溃残留与安装失败无回滚；⑤ 时钟回拨可绕过过期校验。完整报告与证据见 `.tmp/alpha3/security-update.md`。Android 安装前复算已在源码修复（见上），尚未发布。

## 对外口径（站点/发布）

- 当前已发布/可下载的 `仙灵  alpha 3`（内部更新号 `3.0.0-alpha.3`）：三端都已启用自动更新；Windows 自动下载并校验，退出时静默安装或「立即重启并安装」；Android 自动下载后交系统安装器由用户确认；Linux 只下载暂存，不自动安装。
- 已发布的 `alpha.2` 只提示、不会自动下载；从 alpha.2 升级到本版需手动下载。本版之后的真实自动更新全链路、Android 真机、Linux 真机、手机-PC 真机配对尚未验收。
- 清单签名 ≠ 安装包/APK 代码签名；Windows 安装包仍未签名，SignPath 尚未获批。
- 详见 [site/docs/updates.html](../../site/docs/updates.html)。
