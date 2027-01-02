# 独立产品站部署（2027-01-01 更新）

本目录是纯静态产品站与账号门户；账号认证由独立的 Supabase Auth 提供。只发布 `dist`，不发布检查脚本、配置、凭据、`keepalive` Worker 源码或其他仓库目录。

## 2027-01-01：仙灵  alpha 3（内部 3.0.0-alpha.3）发布与验收

> 本节是当前状态；下方 alpha.2 / alpha.1 记录保留为历史。

- **版本口径**：对外版本名 **仙灵  alpha 3**（两个空格），内部更新号 `3.0.0-alpha.3`；旧 `V3.0.0` 是已退役的测试代号。三端包、安装器/文件属性、Android `versionName`（`versionCode=3000003`）、Linux 产品版本均显示对外名字；清单、包名与版本比较保留 SemVer。发布提交 `7be2ca4`（`main`），标签 `v3.0.0-alpha.3`（annotated，指向 `7be2ca4`）；本节所在提交只追加验收/部署记录，不改应用代码。
- **GitHub Release**：<https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/tag/v3.0.0-alpha.3>（release id `505944854`，prerelease，name `仙灵  alpha 3`）。
- **资产（API digest 与下载 302 → 200 的 Content-Length 已核对）**：
  - Windows：`FairyAI_Setup_3.0.0-alpha.3.exe`，121,432,007 B，SHA-256 `38a7a925609b3b9b9d555d83a3689a131864ebe0b690c85f931eeef0c3543bdb`，`NotSigned`；安装器 ProductVersion 为 `仙灵  alpha 3`。
  - Android：`FairyAI-Android-3.0.0-alpha.3.apk`，62,719,903 B，SHA-256 `e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe`（`versionName=仙灵  alpha 3`，`versionCode=3000003`；发布密钥签名，`apksigner` v2+v3 通过，`CN=ProjectARK`，证书 SHA-256 `540651f744cefa788c9cbef3926839cede83ae7e4cd79fab3c0abd211ea78b82`）。
  - Linux：`FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz`，40,604,649 B，SHA-256 `0d427690135fad0f07753501269321bfd4c34d63dc8271294303ff37bd12724c`（217 文件，含 `updates.json`；`fairyai.dll` ProductVersion `仙灵  alpha 3`）。
- **更新清单**：`site/update-manifest.json` 为 **sequence 6**，签发 `2026-12-31T23:25:08.636Z`，到期 `2027-03-31T23:25:08.636Z`；离线 ECDSA P-256 私钥签发，`node site/check.mjs` 用编进客户端的公钥复核外层与三条平台签名、哈希、地址与版本，全部通过。
- **测试与构建**：
  - PC 全量 `run-all.ps1`：**49 suites / 49 passed**（`SignedUpdates` 118、`Startup` 19、`Linux` 121、`Docs` 35、`SystemNotifications` 45 等）；日志 `.tmp/alpha3/full-suite.log`。Android `SignedUpdates` **124 项通过**；假安装器 smoke 17 项沿用（脚本未改）。
  - Windows Inno Setup 7 编译成功；Android Release 构建 0 错误 / 24 警告（9:10），签名与 badging 已核对；Linux publish 215 文件 + 打包 217 文件，`pack.py` 报 `PROBLEMS: none`。
- **Windows 真实安装 / 升级辅助验证**：
  - 下载器真实链路（`.tmp/alpha3/live-check`，`--download`）：`3.0.0-alpha.3` = `current`；`3.0.0-alpha.2` / `alpha.1` = `available` 并通知 `3.0.0-alpha.3`；真实从 GitHub Release 下载 Windows 安装包 121,432,007 B、SHA-256 校验通过（`LIVE_UPDATE_CHECK=PASS`）；真实公网下载线上清单并与 `site/update-manifest.json` 逐字节一致（`LIVE_PUBLIC_DOWNLOAD=PASS`），日志 `.tmp/alpha3/live-update.log`、`live-download.log`、`live-public.log`。
  - 正式安装包在本机静默安装成功（exit 0，从 `D:\cache\temp` 副本运行；安装到 `C:\Users\l1763\AppData\Local\Programs\仙灵\`，199 文件 / 243,952,439 B；exe ProductVersion 与卸载 `DisplayName`/`DisplayVersion` 均为 `仙灵  alpha 3`；`updates.json` 已安装）。**从工作区 `.tmp` 直接运行 Inno 安装器/卸载器在本机被环境拦截（exit 1，无安装日志）；这是本机环境现象，不是包或脚本错误，已用 `D:\cache\temp` 副本与真实安装验证。**
  - 真实更新助手 + 真实安装器：以 `D:\cache\temp` 下的测试宿主调用 `UpdateInstaller.TryLaunch`（等待 PID、`/VERYSILENT`、不重启）对真实下载的暂存安装包执行，助手日志显示 installer exit 0（`.tmp/alpha3/helper-install.log`）。测试宿主若放在工作区 `.tmp` 内会因上述环境问题使子安装器 exit 1；移到 `D:\cache\temp` 后通过。
  - **未做**：在已安装的 alpha 3 应用里构造更高版本清单，验证应用自身 `OnExit` → 助手 → 安装 → 重启的完整自动链路；alpha.2 只提示、不会自动下载，不存在“alpha.2 → alpha.3 自动安装”路径。该链路留待下一版验收。
- **干净 Windows runner 安装验收（alpha.3 正式包）**：workflow `Verify Windows Install` run <https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/actions/runs/53144675849>（2027-01-01 21:24–21:25 Asia/Shanghai；`windows-latest`，image `win25-vs2026`；workflow checkout 记录为 `502a469`，安装资产仍是 `7be2ca4` 发布、SHA-256 与上表一致的发布包）。**21/21 检查 PASS**（`summary.json`：`pass=true`、`failed=[]`）：下载 121,432,007 B / SHA-256 一致、静默安装 exit 0（9.0s，199 文件 / 243,945,871 B）、`ProductVersion`/`InformationalVersion`/卸载 `DisplayName`/`DisplayVersion` 均为 `仙灵  alpha 3`（`FileVersion` `3.0.0.0`）、`updates.json` 有效且 `manifest_url` 指向线上清单、首启向导 `仙灵 - 首次配置`、注入配置后 Web 看板/审批门/托盘/ready 全部通过、静默卸载 exit 0 且卸载键移除；卸载后保留 5 个运行时文件 `audit_log.jsonl`、`chat_history.db`、`config.json`、`fairy.log`、`shortcuts.json`。证据 `.tmp/alpha3/clean-runner/`。
- **站点部署与公网验证**：`node site/check.mjs` 全部通过；`node site/build.mjs` 生成 27 个资源；本轮两次部署：先 `https://c787a950.fairyai-site.pages.dev` 补入 alpha.3 干净 runner 21/21 与 121 MB 真实下载证据，再 **`https://85dc17b0.fairyai-site.pages.dev`** 修正“Android 安装前复算”表述（alpha.3 仅下载/复用校验，源码已补待下一版）并加入配对安全待加固说明（不改变任何包、清单或版本号），自定义域名 `https://projectark-fairy.de5.net/` 已生效。线上实测 `/`、`/release/`、`/docs/updates`、`/docs/guide`、`/docs/platforms`、`/docs/privacy`、`/update-manifest.json` 均 200；首页/发布中心/更新/平台/指南页含“仙灵  alpha 3”、三个新哈希、run `53144675849` 与“配对安全待加固”，不再含 `alpha.3 本轮没有重跑干净机`、`本机对 GitHub 大文件` 等旧表述，也没有 `.tmp/` 等本机路径；线上清单与 `site/update-manifest.json` SHA-256 均为 `425cbfb90414ca973e21e8ba766b5023c82d4e888c95d8bad4b13f53c1308f3b`。三端资产 URL 均 `302 → 200`，`Content-Length` 与上表一致。
- **未验收 / 边界**：Android 真机下载/系统安装器/未知来源授权与安装后版本、Linux 真机运行与手动解压替换、手机-PC 真机配对均未做（2027-01-01 只读连机核对手机为 HUAWEI ANG-AN00 / Android 12 上的 alpha.2，versionCode 3000002，与 alpha.3 同证书可覆盖升级；真机步骤见 `docs/checklists/real-device-acceptance-runbook.md`）；alpha.3 干净机 21/21 已补跑，真实模型 22/22 本轮未重跑（alpha.2 的 22/22 仍作历史证据）；Windows 安装包仍未签名（SignPath 未获批）；同步仍为实验且不可用；账号自助注销仍为人工邮件。

## 2026-12-27：v3.0.0-alpha.2 发布与验收

> 本节是当前状态；下方 2026-12-26 的 alpha.1 记录保留为历史。

- **版本与标签**：`v3.0.0-alpha.2`。应用代码/发布提交为 `6aa3b92`；之后的提交（`a67e9de` 等）只追加验收记录、部署记录与文档，不改应用代码；标签 `v3.0.0-alpha.2` 指向包含这些记录的最新提交。GitHub Release <https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/tag/v3.0.0-alpha.2>（release id `499099790`，prerelease）。alpha.1 保留；alpha.2 版本更高，旧客户端会收到更新提示。
- **资产（API digest 与下载 Content-Length 已核对）**：
  - Windows：`FairyAI_Setup_3.0.0-alpha.2.exe`，121,404,914 B，SHA-256 `bb7a4d88d774ce4a291c6e580c06e7fc19ff3345fafcb9af4bff601f0369506f`，`NotSigned`。
  - Android：`FairyAI-Android-3.0.0-alpha.2.apk`，62,551,834 B，SHA-256 `89bb9600586c32b29fa955764e76907845459e86a81203ff39ed8644ee9d2755`（`ApplicationDisplayVersion=3.0.0-alpha.2`，`ApplicationVersion=3000002`，发布密钥签名）。
  - Linux：`FairyAI-Linux-3.0.0-alpha.2-linux-x64.tar.gz`，40,581,991 B，SHA-256 `4b8c52547ab8ad22bc6528257c79f8bab81ad37be6261324702bb5070883774f`（216 文件；`Linux.csproj` Version 统一为 `3.0.0-alpha.2`）。
  - 验证构建（不发布）：`FairyAI_Setup_3.0.0-alpha.2-verify.exe`，121,404,906 B，SHA-256 `63ddba21ec7ad24e8f8195d776a64f9996e2c2514e1627007f3c7ee25ddfd9eb`（`/DVERIFY_BUILD`，只去掉 HKCU 卸载注册表写入）。
- **更新清单**：`site/update-manifest.json` 为 **sequence 5**，签发 `2026-12-27T02:27:57.458Z`，到期 `2027-03-27T02:27:57.458Z`；`node site/check.mjs` 用编进客户端的 P-256 公钥复核外层与三条平台签名、哈希、地址与版本。序号单调递增，旧客户端不会回滚。
- **构建元数据说明**：Windows 构建时 HEAD 为 `1a2888d`（alpha.2 改动尚在工作树），随后同一工作树提交为 `6aa3b92`。因此包内 `InformationalVersion` 为 `3.0.0-alpha.2+1a2888df4d80c1276c8e6b5830abcf9f4c8cd6fe`（构建时元数据）；包体与 `6aa3b92` 的代码一致。正式包与验证包安装后的 `MyAiAssistant.dll` SHA-256 均为 `b929776559d3f53021bdee12747d3a04be18c1fe902d132e8302bc530afc2554`，`MyAiAssistant.exe` 为 `3521e7d33ef2058f67f12417150dc9554d89eb7d776fd7b36292b1c306c1b870`。
- **干净 Windows 安装验收（正式包）**：workflow `Verify Windows Install` run <https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/actions/runs/52045933411>，GitHub 托管全新 `windows-latest`（Windows Server 2025，`win25-vs2026`，无火绒），提交 `6aa3b92`；21/21 检查 PASS，证据 `.tmp/clean-install/alpha2/`：
  - 下载 SHA-256 校验通过；静默安装 exit 0 / 8.9s / 199 文件 / 243,833,931 B；`updates.json` 与卸载注册表写入成功（`仙灵 version 3.0.0-alpha.2`）。
  - 首次启动进入 1/13 配置向导（截图 `desktop-first-run.png`）；注入测试配置后完整启动：Web 看板 `127.0.0.1:8080`、审批门接线、托盘、`Fairy AI ready` 日志均出现（`desktop-configured.png`），进程 20 秒存活。
  - 静默卸载 exit 0；卸载键与 `MyAiAssistant.exe` 移除；运行时生成的 5 个文件保留（`audit_log.jsonl`、`chat_history.db`、`config.json`、`fairy.log`、`shortcuts.json`），需手动清理。
  - 干净机安装后的 `MyAiAssistant.dll` 哈希 `b929…` 与本机验证包安装一致 → 正式包与本机真实模型验收所用验证包的应用载荷相同。
- **真实模型 + 主对话审批（安装后的应用）**：真实 DeepSeek `deepseek-chat`（服务端映射 `deepseek-flash`）在 alpha.2 验证构建安装目录上复验，两次运行均 **22/22 PASS**：允许轮 `clipboard_copy` 在点击允许前不执行，允许后写入并写 `allowed` 审计；拒绝轮点击拒绝后剪贴板不变并写 `user-denied`；最终回复与剪贴板/审计一致。详见 `.tmp/real-approval/REPORT.md`（alpha.1 存档 `REPORT-alpha1.md`）。边界：只实测 `clipboard_copy`；拒绝轮真实模型首条 prompt 有时不调用工具并虚构“被拒绝/已写入”，显式重试后才真正调用（alpha.2 两次运行中一次首条即调用、一次重试）；审计回退应用目录 `audit\`；本机 Win11 托盘图标未出现在通知区/溢出面板，脚本以窗口消息结束（未执行 `OnExit`）。
- **同步完整性审计（`.tmp/sync-verify/REPORT.md`）**：结论仍为“实验、不可用”。关键证据：`WriteLocal` 无生产调用方（聊天/设置/主题不进入同步）、无保险库/存储/同步 UI/API、`SyncWanted` 无赋值/不持久化、无自动同步、新设备无法导入保险库头、记录外壳明文含路径/时间/内容 SHA-256、规范 WebDAV 曾 409。本轮修复：WebDAV 逐级 MKCOL（本地严格 loopback + 真实账号上传 201 通过，409 未复现）、失败摘要显示阻断/不可用/损坏原因且失败返回 `Ok=false`、过期会话阻断文案、`ExportTo`/`ClearLocalCache` 误导文案；Sync 套件 57→62。真实账号：生产 Supabase 登录成功（`Verified`），`SyncWanted=true` 后严格 WebDAV 上传 1 条通过，测试后清理；后续两次重连不可达（非凭据拒绝），提示 Supabase 网络偶发不稳定。未做：数据桥、UI、自动同步、新设备加入、真实 Nextcloud/NAS、冲突解决、确认流程（按用户决定，alpha.2 不阻断、正式版前补齐或砍范围）。
- **真实邮箱（维护者验收）**：注册 → 收验证邮件 → 点链接回跳 `/login/` → 登录已走通；生产 SMTP 已配置，QQ／163／Outlook 送达已测；找回密码邮件、限流与更广邮箱未确认。本轮未重复创建账号。
- **本机火绒环境**：未签名正式包静默安装仍会因写 HKCU 卸载键被拦截并回滚；验证构建（去掉该写入）可安装，用于本机真实模型验收。从 `PC\Installer\Output` 直接 `Start-Process` 未签名安装器会触发隐藏的 “Open File - Security Warning”；从 `D:\cache\temp` 的副本用 `ProcessStartInfo(UseShellExecute=false)` 运行可安装（仅本机测试技巧，不改变正式包行为）。
- **站点部署与公网验证**：`node site/build.mjs` 生成 27 个公开资源，`node site/check.mjs` 全部通过；Cloudflare Pages 部署 `https://7e16b4b5.fairyai-site.pages.dev`（前几轮 `d80d0c0f`、`bfa41b39`；最终轮把平台文档里的本机证据路径改为 Actions run 引用），自定义域名已生效。线上实测 `https://projectark-fairy.de5.net/`、`/release/`、`/docs/updates`、`/docs/guide`、`/update-manifest.json` 均 200：首页/发布中心/文档含 `v3.0.0-alpha.2` 与 Windows 新哈希，清单为 `sequence 5`。Release 资产 API `digest` 与上表一致；`curl -I -L` 对 Windows/Android 资产得到 `302 → 200`，`Content-Length` 121404914 / 62551834；本机对 `release-assets.githubusercontent.com` 的一次整包 GET 超时（0 字节），但 GitHub 干净 runner 已成功下载 Windows 包并校验 SHA-256，判定为本机网络偶发。`SignedUpdateService` 联网验证：`3.0.0-alpha.2` → `current`；`3.0.0-alpha.1` / `3.0.0-alpha.0` → `available` 并通知 `3.0.0-alpha.2`（`.tmp/update-live-alpha2/`、`.tmp/alpha2/update-live.log`）。

### 2026-12-31 手机-PC 配对复核与文档修正（未发新包）

- 复核发现 **alpha.2 发布包的手机-PC 配对不可用**：PC `LanSyncService` 的 `_lanEnabled` 从未置真且 `HttpListener` 非管理员只能绑 localhost；`Sync.Enabled` 默认 false 且无 UI 开关，启动日志为“配对未开启”；Android targetSdk 36 未允许明文 HTTP；配对窗口提示的路径与 Android 实际入口不符；两套配对流程（托盘 6 位码 vs 控制中心 10 分钟一次性邀请码）被指南混用。
- 源码修复（未发布）：PC 改原始 TCP HTTP 服务并在 `EnableLan` 时监听 `0.0.0.0`；配对窗口「生成新配对码」同时启用 `Sync.Enabled`/`EnableLan` 并启动服务、显示真实端点与防火墙提示、列出持久化令牌、可关闭局域网服务；Android 增加 `usesCleartextTraffic`、按 `no_code`/`bad_code`/`rate_limited`/连接失败分别提示、配对前保存设备名、改名清除旧令牌、开关需已配对、启动时恢复笔记同步；配对入口文案按实际导航统一为「看板 → 设备连接 → 连接到电脑」（实际底部标签为 对话/看板/任务/设置，没有「设备」标签）；控制中心「配对设备组」页面注明 Android 不接入该流程。新增 `PC/Tests/LanPairing` 52 项（真实 TCP 服务、经 LAN 地址配对、摘要/待办/回答/笔记/上传/配置、限流、`ConnectivityManager` 启停），全量 PC 套件通过；Android Debug 构建 0 错误，合并清单确认 `usesCleartextTraffic="true"` 与 targetSdk 36。
- Android 文件互传复核：发送入口与接收服务未接出；官网/指南/隐私说明与 README 已改为如实说明“尚未接出”，不再宣称“收发文件”。
- 文档与站点：修正 Android Shizuku 表述（改为实验中：代码已接入、默认关闭、逐项授权/每次确认、未真机验收、无障碍未实现）；更新配对指南、旧文档（`PC/docs/linux-client.md`、`screen-control.md`、`android-bridge.md`、`v2.0-checklist.md`）；新增 `docs/checklists/formal-release-plan.md`；`node site/check.mjs` 通过。
- 站点部署：`node site/build.mjs` → 27 个资源；Cloudflare Pages 最终部署 **`https://ae3e6814.fairyai-site.pages.dev`**（此前 `afeb6b80` 的指南仍写了旧的「设备」标签路径，已由本次部署修正）；自定义域名实测 `/`、`/release/`、`/docs/guide`、`/docs/platforms`、`/docs/privacy`、`/login/`、`/update-manifest.json` 均 200（`.html` 后缀 308 → 200）；线上已出现“alpha.2 配对不可用 / 修复未发布”的提示、Android 文件互传边界与按实际导航修正的「看板 → 设备连接 → 连接到电脑」入口。**GitHub Release 的三个 alpha.2 包与更新清单未变动；修复需随下一版（建议 alpha.3）重新构建、真机验收后再发布。**

### 2026-12-31 自动更新源码实现与站点口径更新（未发新包；最终部署 `56df0049`）

- **源码（未发布 `alpha.3`）**：PC / Android / Linux 三端加入自动更新——PC 默认自动更新开启，发现新版自动下载到 `%LOCALAPPDATA%\FairyAI\Updates\` 并 SHA-256 校验，退出时静默安装（`/VERYSILENT`，不重启）或更新窗口「立即重启并安装」（`/SILENT` + 重启）；关闭后退出不装、仍可手动检查/下载/重启安装；安装助手 PowerShell 等待旧 PID、10 分钟安装器等待、日志与脚本自删，仍为 per-user 无 UAC。Android APK 内置 `updates.json`，SemVer、前台每 6 小时检查并默认自动下载 APK（300 MB 上限、60 秒响应头/读空闲超时），校验后经 FileProvider 调系统安装器由用户确认（无静默安装，Android 8+ 引导「安装未知应用」）。Linux 随包 `updates.json`，检查 + 自动下载 tar.gz 到 `~/.local/share/fairyai/updates/` 并校验，不自动安装/解压。详见 `PC/docs/auto-update.md`。
- **验证证据**：**PC 全量 `run-all.ps1`：49 suites / 49 passed**（含 `SignedUpdates` 106、`Startup` 19、`Linux` 110、`Docs` 35；另修复了一处与本功能无关的既有测试时间依赖：`PC/Tests/Notifications` 原先用实时时钟配 0–23 静默窗口，23 点后必失败，现固定为中午时刻）；Linux 套件 110 项、Android `SignedUpdates` 115 项通过；更新助手假安装器 smoke 17 项（`.tmp/update-install-smoke/smoke.log`）；真实清单联网检查通过（alpha.2 = current、alpha.1 → available）；真实小文件公网 HTTPS 下载 + 哈希通过（`stage-public/update-manifest.json` 与 `site/update-manifest.json` 一致）。Android Debug 构建成功（Debug APK 为 fast deployment 壳，不是最终自包含安装包）；**Release 签名构建成功**（`RELEASE_BUILD_EXIT=0`，6 警告/0 错误，9:38；Release APK 62,413,829 B / 2026-12-31 22:36:19 / SHA-256 `6334454c4803feaf6b14520873a2a3ca6e8378920ada9881db8116299c0ab240`，1076 条目；`apksigner verify` APK Signature Scheme v2+v3 通过，1 个签名者 `CN=ProjectARK`，证书 SHA-256 `540651f744cefa788c9cbef3926839cede83ae7e4cd79fab3c0abd211ea78b82`；含 `assets/updates.json`、`res/xml/file_paths.xml` 与合并清单 `REQUEST_INSTALL_PACKAGES` + FileProvider；Release APK 是自包含最终安装包；证据 `.tmp/android-update/REPORT.md`、`release-build.log`、`apk-inspect-release.txt`、`release-signing.txt`）。真机/模拟器安装、未知来源授权、真实 APK 下载仍未验收；新 Release APK 未发布、未上传 Release。
- **未验证**：alpha.2 → alpha.3 真实下载 + 退出安装 + 重启安装、Windows 更新窗口/托盘真实点击、Android 真机系统安装器/未知来源授权、Linux 真机运行与手动解压替换、本机对 GitHub 大文件的完整下载（本机加速器缓冲/超时；Android 下载 HTTP 502 或超时）。**不能把测试通过写成自动更新已验收可用。**
- **清单与下载包未变**：三个 alpha.2 包与 `site/update-manifest.json`（sequence 5，签发 2026-12-27，到期 2027-03-27）保持原哈希；当前已发布 alpha.2 仍只提示（Windows）/不检查（Android、Linux），不自动下载或安装。下一版发布时需重新构建三平台包、重签清单并递增 sequence。
- **站点与文档口径**：`site/docs/updates.html` 改为“alpha.2 仍只提示；下一版（alpha.3，源码已实现、尚未发布/验收）将自动下载并安装”，补 Windows/Android/Linux 流程、用户控制、退出/重启安装、自动开关、安全边界、超时与未验收项；`guide.html` 的 07 更新与故障排查、`privacy.html` 更新检查与下载、`platforms.html` 三端边界、`release/index.html` 下一版预告与更新区、`index.html` + `i18n.js` 下载区/FAQ/平台矩阵（`plat.n4`）、`README.md`、`PRODUCT.md`、`docs/checklists/*`（新增自动更新验收项，59/40）与 `PC/docs/system-notifications.md` 同步；新增 `PC/docs/auto-update.md` 并加入 `PC/docs/README.md` 索引。`site/check.mjs` 增加自动更新口径断言（alpha.2 不自动下载、下一版自动下载/安装、不上传会话内容、PC 106 / Android 115 / smoke 17、未验收边界），保留原隐私与签名政策覆盖。
- **站点自检**：`cd site && node check.mjs` 全部通过（2026-12-31）；`node build.mjs` 生成 27 个公开资源。
- **部署与线上验证（2026-12-31）**：两次部署：`https://1f42f5f0.fairyai-site.pages.dev`（首轮“alpha.2 只提示 / 下一版源码已实现、未发布”口径）→ 最终 **`https://56df0049.fairyai-site.pages.dev`**（收紧 Android Release 构建表述后；`node build.mjs` 27 个公开资源）。自定义域名实测：`/`、`/release/`、`/docs/updates`、`/docs/guide`、`/docs/privacy`、`/docs/platforms`、`/login/`、`/update-manifest.json` 均 200；线上 `/docs/updates` 与 `/release/` 已出现“当前 alpha.2 仍只提示 / 下一版（alpha.3，未发布）源码已实现”“Release 签名构建成功 / apksigner v2+v3 / 发布证书 CN=ProjectARK / Debug APK 为 fast deployment 壳 / Release APK 是自包含最终安装包”等收紧后的表述；`/update-manifest.json` 仍为 **sequence 5 / alpha.2**（三个包与哈希未变）。

## 构建与发布

```powershell
cd site
node check.mjs
node build.mjs
npx wrangler pages deploy dist --project-name fairyai-site --branch main
```

- 构建复制 27 个公开资源：`index.html`、`site.css`、`app.js`、`auth.js`、`i18n.js`、`site.webmanifest`、`favicon.ico`、`favicon-32.png`、`favicon-16.png`、`apple-touch-icon.png`、`icon-192.png`、`icon-512.png`、`og-image.png`、`_headers`、`_redirects`、`update-manifest.json`、`release/index.html`、`login/index.html`、`login/login.js`、`login/login.css`、`docs/index.html`、`docs/docs.css`、`docs/guide.html`、`docs/privacy.html`、`docs/account-sync.html`、`docs/updates.html`、`docs/platforms.html`；`node check.mjs` 全部通过。
- 线上地址：<https://projectark-fairy.de5.net/>（自定义域名，2026-12-25 激活）
- Pages 默认域名：<https://fairyai-site.pages.dev/>
- 2026-12-26 本轮部署：<https://5a2ce11a.fairyai-site.pages.dev>（新增 `/docs/` 文档中心、隐私说明与独立 `/login/`；含 26 个公开资源、`_redirects`、`/auth.js`；源码提交 `c057098`，基于 `fccf82e` 的 Windows release workflow 提交之上）。上一轮部署：<https://f29ef925.fairyai-site.pages.dev>（首屏轨道构图、下载区三平台、发布中心 `/release/`、签名更新清单 sequence 3、新的 Windows 安装包）。
- 2026-12-26 第二轮部署：<https://95efdd8b.fairyai-site.pages.dev>（使用指南、Code signing policy、GitHub 入口、主对话审批门文案与重新构建的 alpha.1 安装包哈希）与 <https://9ebf815c.fairyai-site.pages.dev>（补充登录页的使用指南与 GitHub 仓库入口）。部署源码 `e13eda9`（含 `dae02d3` 审批门修复与 `7338f0e` 重新构建/清单 sequence 4；之后仅追加验证记录）。
- 回滚：Cloudflare Pages 项目 `fairyai-site` 的 Deployments 历史里选择旧部署回滚；用 `npx wrangler pages deployment list --project-name fairyai-site` 查看记录。
- 缓存：`_headers` 让 `/index.html`、`/site.css`、`/app.js`、`/auth.js`、`/i18n.js`、`/update-manifest.json`、`/release/index.html`、`/login/*`、`/docs/*` 返回 `Cache-Control: public, max-age=0, must-revalidate`；CSS/JS 链接带 `?v=20261226-1`。页面源码里品牌图标写 `width/height="26"`、首屏图标写 `280`，即使旧 CSS 被缓存也不至于把图标放大成整屏——本次“界面突兀”的根因就是新 HTML 配到了旧 CSS。
- 路由：`_redirects` 把 `/login`、`/docs`、`/release` 规范化到目录页（301）；页面内链接统一写 `/login/`、`docs/`、`release/`。

2026-12-26 公网验证：`https://projectark-fairy.de5.net/`、`https://fairyai-site.pages.dev/`、`/release/`、`https://www.projectark-fairy.de5.net/`、`https://www.projectark-fairy.de5.net/release/` 均返回 200；`/site.css?v=20261226-1`（28771 B）、`/app.js?v=20261226-1`（28460 B）、`/update-manifest.json`（`application/json`）、`/icon-512.png`、`/og-image.png`、`/site.webmanifest` 均 200。`update-manifest.json` 的 signature 已用编译进客户端的 P-256 公钥独立验签通过（`site/check.mjs`），并用真实 `SignedUpdateService` 联网验证：sequence 3，当前版 `current`，模拟旧版 `available`。本机 PowerShell 访问 Cloudflare API 偶尔超时，以上以浏览器与真实应用验证为准。

> 本机访问 `api.cloudflare.com` 时 IPv6 不通，wrangler 会报 `fetch failed`；用 `$env:NODE_OPTIONS='--dns-result-order=ipv4first'` 后 `whoami` 与部署均恢复正常。

## 域名与 DNS

- `projectark-fairy.de5.net` 已加入 Pages 项目 `fairyai-site` 的自定义域名；Pages API 返回 `status=active`、`validation=active`、`verification=active`。
- 2026-12-26：`www.projectark-fairy.de5.net` 已通过 Pages API 加入同一个项目（域名 id `e305a72b-da2b-41c9-9b6b-452bc2021340`）。当时因当前 wrangler OAuth 令牌只有 `zone:read`，调用 `/zones/{zone}/dns_records` 的 GET/POST 都返回 403（`Authentication error`），Pages 状态为 `pending: CNAME record not set`。
- 随后账号持有人手工补了 `www` CNAME → `fairyai-site.pages.dev`（Proxied）。2026-12-26 实测：`www.projectark-fairy.de5.net` 解析成功、`https://www.projectark-fairy.de5.net/` 返回 200（标题「仙灵 FairyAI · 只属于你的个人 AI」）、`https://www.projectark-fairy.de5.net/release/` 返回 200（标题「发布中心 · 仙灵 FairyAI」）。Pages API 的最终 `active` 状态未再单独查询；以 HTTPS 实测为准。
- 所需 apex 记录为 CNAME：`@` → `fairyai-site.pages.dev`（Proxied），由账号持有人手工添加。
- `forallteammates.dpdns.org`、`projectfangzhou.dpdns.org` 的服务未改动。

## 下载与安装包（GitHub Releases）

产品站自带「下载」区，并上线了发布中心 `/release/`（同一 Pages 项目内的独立静态页，带当前版本、三个平台的包、SHA-256、改动说明、已知边界与签名更新说明；不是独立 Worker 或独立域名）。安装包由 GitHub Releases 托管，页面直接给出平台、版本、体积、构建日期、SHA-256 与发布页：

- 发布页：<https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/tag/v3.0.0-alpha.1>（标签指向本轮构建提交；2026-12-11 的旧 alpha.1 打包标签此前没有 Release 资产，本次前移到 2026-12-26 构建）
- 2026-12-26 发布验证（最终安装包）：Release 页 200；三个资产的 API `digest` 与下表 SHA-256 一致；三个下载地址经 `github.com` 302 后均返回 200，`Content-Length` 分别为 121404554 / 62551834 / 40582903 字节。`site/check.mjs` 的版本/地址/哈希断言与页面一致。
- Windows 安装包：`v3.0.0-alpha.1 / FairyAI_Setup_3.0.0-alpha.1.exe`，115.8 MB（121,404,554 B），SHA-256 `5ab6eca164a45d731dff321a4d83a68eb0c0d0c4d320f8ef52183a6656f9bfda`；**2026-12-26 17:46 重新构建**，包含主对话审批门/审计修复（应用版本 `3.0.0-alpha.1+dae02d371f0731be88ef8f4380f0750e676df26b`）。此前构建的 `d9ee829e…e5041eb`（121,401,023 B，构建于 14:43）不含审批门修复；版本号仍为 alpha.1，更新检查按版本号比较，不会把旧包提示为新版。
  - 验证包（`/DVERIFY_BUILD`，仅去掉卸载注册表写入，不发布）SHA-256 `61813772450837e3e1cb515304646c7717a6c06169044d6886134c697805f6c3`（121,404,562 B），静默安装 exit 0 / 152.7s / 199 文件；安装后的 `MyAiAssistant.dll` SHA-256 `9d30221bcf14e0cbf8995612acb253945d61a2d860eac3a1ee001ab415d0e546` 与构建输出一致，`updates.json` 存在。
  - 正式包（未签名）在本机静默安装仍被火绒拦截：耗时 24.2 s、exit 4、回滚，日志 `RegCreateKeyEx failed; code 5`（写 HKCU 卸载键）；正式包尚未在放行环境完成安装。
- Android APK：`v3.0.0-alpha.1 / FairyAI-Android-3.0.0-alpha.1.apk`，59.7 MB，SHA-256 `0ea17af65d5ad70f93f8988774fd476584cf93e012eb073e1d014a5b801adc01`
- Linux 预览包：`v3.0.0-alpha.1 / FairyAI-Linux-3.0.0-alpha.1-linux-x64.tar.gz`，38.7 MB，SHA-256 `960f973b1129ff0621d4123e7fa6768ebf776a272a8f405527de9c3ef668037c`；在 Windows 上交叉发布，未在 Ubuntu/Debian 真机启动过。
- Windows 构建：`dotnet build PC/MyAiAssistant.csproj -c Release`，再用 Inno Setup 7 编译 `PC/Installer/FairyAI_Setup.iss`；安装包当前 **没有** 数字代码签名（`Get-AuthenticodeSignature` 为 `NotSigned`），系统可能提示未知发布者。构建机 8 GB，`Compression` 已从 `lzma2/ultra64` 降到 `lzma2/fast`（ultra64 在浏览器/模拟器并行时 OOM）；因此包体从 103.6 MB 增至 115.8 MB。
- Android 构建：`Android/build-release.ps1`（签名材料在仓库外 `~/.fairyai-keys`）；APK 由发布密钥签名，`apksigner` 证书 DN 为 `CN=ProjectARK, OU=FairyAI, O=ProjectARK`。
- 更新检查（Windows 已启用）：`PC/Installer/updates.json` 安装到 `{app}`（与 `MyAiAssistant.exe` 同级），安装器不写 AppData；`SignedUpdateService` 优先读 `%APPDATA%\FairyAI\updates.json`，没有时回退到应用目录。清单为 <https://projectark-fairy.de5.net/update-manifest.json>（**sequence 4**，2026-12-26T09:50:14Z 签发，有效期至 2027-03-26T09:50:14Z；Windows 条目哈希对应重新构建的安装包）。2026-12-26 用真实网络与真实清单跑通：本版 `3.0.0-alpha.1` 得到 `status=current`；模拟旧版 `3.0.0-alpha.0` 得到 `status=available` 并触发通知；清单外层与三条平台条目均通过签名验证。重新签发后由 `node site/check.mjs` 复核外层与三条平台签名、哈希与地址一致。应用只提示，不自动下载或安装。
- 安装验证（2026-12-26）：本机 8 GB Windows 11，火绒 HIPS 会拦截**未签名进程**写 HKCU 与 C:（用 csc 测试 exe 复现；`cmd.exe`/PowerShell 正常）。正式包静默安装时全部文件（含 `updates.json`）复制成功，但最后写 `HKCU\...\Uninstall\{F8A3B2C1-...}_is1` 时 `RegCreateKeyEx` code 5，自动回滚。用 `ISCC /DVERIFY_BUILD` 构建的仅验证包（`CreateUninstallRegKey=no`，与正式包仅差卸载注册表项）可成功安装并启动；验证包 SHA-256 `23b8f213f6ded6038c75e6e1f22fcac7bab14cc5f971d65dfa6b2a10e53a3ed1`（121,401,031 B），只在本机使用、未上传。交互式安装可能弹火绒允许框；静默安装拿不到放行。旧 1.20.1 的 HKCU 卸载项在此过程中被安装器移除（`D:\fairy\仙灵\` 文件未动）。
- 真实窗口验收发现并修复：控制中心账号面板状态行一直“读取中…”——`WebDashboardService.cs` 的 14 处 `showResult(...)` 调用没有定义、`refresh()` 没有加载 `loadAccount()`/`loadWallpaper()`；同时首次打开控制中心会停在令牌登录页（NavigationCompleted 对 about:blank 触发后误标已注入）。已补 `showResult`、把账号/壁纸加入轮询、操作结果保留 8 秒，并改用 `AddScriptToExecuteOnDocumentCreatedAsync` 在页面脚本前注入 token。Dashboard 套件新增 3 条断言，现为 437 项。
- 真实窗口复验（2026-12-26，最终）：用验证包 `23b8f213…` 全新静默安装（exit 0 / 19.7s / 199 文件）后启动，首次打开控制中心不再出现令牌登录页（约 9s 加载）；账号面板加载为“没有登录。不登录也能用本地功能。”；刷新登录→“现在没有登录。”、退出当前会话→“现在没有登录，不需要退出。”、注册空密码→“密码不能为空。”、非法邮箱→“邮箱格式不对。”均可见，8 秒后回到干净状态；截图见 `.tmp/win-verify/27…39-*.png`。动态壁纸开关能显示反馈，但 `UnauthorizedAccessException`（未签名应用写 `%LOCALAPPDATA%\FairyAI\wallpapers\wallpaper.json` 被火绒拦截），未真正生效；正式包静默安装仍在 HKCU 卸载注册表项处被拦截（exit 4，回滚），需在放行环境复验。23/24/29/30/31 号截图因窗口被最小化/遮挡而作废，详见 `.tmp/win-verify/REPORT.md` §0。
- 更新公钥：`PC/Services/PinnedUpdateKey.cs` 原来仍是旧的 32 字节 Ed25519 值（`0snQR6...`，与 Android 和离线密钥不一致，桌面端永远验不过）。本轮已改为与 `Android/Services/PinnedUpdateKey.cs` 一致的 P-256 公钥 `BOC16Nm...`；`UpdateSigner` 还有命令 `Sign` 与辅助函数 `Sign` 重名导致无法编译，已把辅助函数改名 `SignBytes`。签名私钥在仓库外 `D:\Dev\fairyai-keys\update-signing-ecdsa-p256.pem`（未入库）。
- Android 与 Linux 的更新清单配置尚未随包内置；Android 端验签代码与测试存在，Linux 端更新检查路径尚未接通；后续要启用需另行设计，不要当作已启用。（2026-12-26 时点记录；2026-12-31 起下一版源码已接入，见上文“2026-12-31 自动更新源码实现与站点口径更新”；**已发布的 alpha.2 仍不含**，不要当作已启用。）
- 产品站不自动下载、安装或执行安装包；更新请回到下载区重新下载。
- 替换安装包时：重新构建，上传到 GitHub Release，更新 `site/index.html` 与 `site/release/index.html` 的 `data-release-size` / `data-release-hash`（以及 `site/check.mjs` 的版本断言），**递增 sequence 重新签发** `site/update-manifest.json`（同一 sequence 换摘要会被客户端当作回滚拒绝），再跑 `node check.mjs`。
- 发布中心 `/release/` 已上线（静态页，无 JS；顶栏「发布中心」、下载区与页脚三处入口）；它不是独立 Worker 或独立域名，仍是 `fairyai-site` 的一部分。

## 品牌图标

- 原始图：`docs/brand/app-icon.jpg`（1600×1600，深色底圆环与星芒）。
- 产品站：`site/icon-512.png`、`icon-192.png`、`apple-touch-icon.png`、`favicon-32.png`、`favicon-16.png`、`favicon.ico`、`og-image.png`；favicon、manifest、`og:image` 与页面内品牌标记都指向这套图标。`og-image.png` 是 1200×630 分享图。
- Windows：`PC/Assets/appicon.ico`（16/24/32/48/64/128/256 帧）由 `MyAiAssistant.csproj` 的 `ApplicationIcon` 嵌入 exe，窗口与托盘复用同一图标；`FairyAI_Setup.iss` 用 `SetupIconFile` 让安装器也显示它。
- Android：`Android/Resources/AppIcon/appicon.png`（旧式/自适应前景都可用）与 `appiconfg.png`（整幅 1600 构图缩进 1024 画布，落在自适应安全区）；`Color="#0F0E14"` 与 `Splash` 使用同一深色底。图标由 `MauiIcon` 生成各密度 mipmap，旧的 `.NET` 默认图标已删除。
- 改图标时从 `docs/brand` 重新生成，不要只替换某个尺寸。

## 账号门户（Supabase Auth）

- 项目 URL：`https://vsqczgvirrundhxeuhoo.supabase.co`，认证端点位于 `/auth/v1/`。
- 前端使用浏览器可用的 publishable key（`sb_publishable_...`，已从 `site/app.js` 迁到 `site/auth.js`，是公开密钥，不是 `sb_secret` 或 service_role）；不要把它替换成服务端密钥。
- 2026-12-26 的登录页：独立 `/login/`，首页不再加载认证脚本、也不发认证请求；登录状态存 `localStorage` 的 `fairyai-auth-session`（旧 `sessionStorage` 会话会自动迁移）；每 30 秒按需刷新；支持登录、注册、重发验证邮件、密码重置、退出登录、验证回调与密码恢复设置新密码；20 秒超时，超时/网络错误会把按钮恢复为可用并给出原因。认证逻辑在 `site/auth.js`，语言与页面接线在 `site/login/login.js`。
- 已登录时显示邮箱与「邮箱已验证 / 邮箱待验证」标记；未验证时出现「重发验证邮件」。密码恢复链接进入「新密码」模式，保存后自动退出并要求用新密码登录。
- 2026-12-26 实测（真实 Supabase）：`GET /auth/v1/settings` → 200（邮箱注册启用）；错误密码登录 → `invalid_credentials`，页面显示「邮箱或密码不对。」；`navigator.clipboard` 复制校验和成功；中英文切换无缺失键、无控制台异常。
- 2026-12-26 独立登录页验证：`.tmp/ui-login/auth-flow.log` 134/134、`home-flow.log` 78/78（Supabase 全部模拟，无真实账号/邮件）：首页零认证请求；登录/注册/验证/重发/恢复/取消恢复/退出/30s 刷新；中英切换；错误映射与 20s 超时；旧邮件 hash/query 回跳在首页被 `location.replace` 转发到 `/login/` 并清理地址栏；首屏与手机端无横向溢出。真实邮件（注册→收信→回调登录、重置邮件）仍未用真实邮箱走通，生产 SMTP 与大陆邮箱送达未验收。
- 重定向：生产环境把 `redirect_to` 固定为 `https://projectark-fairy.de5.net/login/`，本地 `127.0.0.1` 才使用 `location.origin + '/login/'`。Supabase Auth 的 **Site URL / Redirect URLs** 需包含 `https://projectark-fairy.de5.net/`（用户此前已确认）与 `https://projectark-fairy.de5.net/login/`；本轮无控制台/管理 API 权限，未能独立复核 `/login/` 是否已加入白名单。若未加入，邮件会回落到 Site URL（首页），首页脚本会把 hash/query 参数原样转发到 `/login/`，因此旧邮件与回落路径仍可用。
- 与桌面端的联动（同一身份，不是自动 SSO）：
  - 桌面端 `AccountSettings.Read` 在 `config.json` 没有 Account 配置时回退到与网站相同的公开项目与 publishable key；写自己的 `AuthBaseUrl` / `PublishableKey` 可覆盖，空值或损坏配置回退默认项目。
  - 桌面端「控制中心 → 账号与同步」用同一邮箱和密码登录；账号面板增加了网页门户入口（外部链接由控制中心用系统浏览器打开，不把公网页面载入本地 WebView）。
  - 网站与桌面端各自保存会话，网页登录不会把令牌交给桌面端；Android 端是已配对电脑的伴侣端，不单独登录网页账号。
- 跨设备同步未验收；登录可用不代表同步上线。真实 WebDAV（Nextcloud/NAS）未对接实测；同步的保险库解锁与存储连接尚未接进界面（能力台账标为“实验中”）。账号删除没有自助入口：用注册邮箱发邮件到 `projectark-xingyan@outlook.com` 人工处理，不承诺时限，只删除 Supabase 身份，不删本机/用户存储密文。
- 隐私审计（2026-12-26，`.tmp/privacy-audit.md`）：草稿的“每次工具调用都需批准”“Android 通过 WebRTC/WebDAV 远程同步”“账号注销服务”均不实，已按实现改写；当时发现主对话栏工具路径 `ToolRegistry.ExecuteToolCallAsync` 直接执行，未接 `ApprovalGate`/审计，只有屏幕操作、Fairy Code 内部写操作、MCP、Home Assistant 等入口走审批门，因此在隐私说明与首页/平台文档如实标为 alpha 已知缺口，网站不再宣称“每次工具调用都留审计”。（**2026-12-26 第二轮已修复**：主对话内置工具统一接入 `ApprovalGate`/`OperationAudit`，旧缺口表述已从网站、文档、README 与 PRODUCT 移除；见下节。）

## 文档中心与隐私说明（2026-12-26 新增）

- 入口：`/docs/`（`site/docs/index.html`），五篇静态中文文档：`guide.html`（使用指南）、`privacy.html`（隐私说明）、`account-sync.html`（账号与同步）、`updates.html`（更新与签名）、`platforms.html`（平台支持）；另有登录、发布中心、FAQ 三个入口卡。共享 `docs.css`，沿用纸墨设计；文档目前以中文提供，英文站为产品摘要。
- 隐私说明：以用户草稿为基础，按 `.tmp/privacy-audit.md` 的实际实现核查后重写，覆盖本机数据与密钥保护边界、云端模型/视觉/语音/搜索、账号与 localStorage、同步只写用户自有存储、Windows 更新检查、Android/Linux 边界、审批门现状（旧缺口已于第二轮修复）、`fairy.log`、Fairy Code 会话审批，以及第三方（Supabase/GitHub/Cloudflare/模型/搜索/消息平台/Home Assistant/ngrok）。
- 关键事实修正：不再写“每次工具调用都需批准/都进审计”；写清风险类别需批准、低风险按规则放行、硬拒绝目标不可绕过；账号注销仅邮件人工处理、无自助、无时限、只删身份；Android 无 WebRTC/WebDAV，文件走 LocalSend 局域网 HTTP，WebRTC 仅 Windows 桌面端；同步 UI 尚未接出开启/停用入口；训练承诺限定为“仙灵自己的模型”；新增数据保留、`fairy.log`、本机删除方式与第三方清单缺口。（**2026-12-26 第二轮起**：主对话内置工具已统一接入审批门与审计，旧“主对话栏部分内置工具当前未接入审批门/审计”的披露已移除；审计位置与回退见下节。）
- 自检：`site/check.mjs` 新增文档中心、隐私披露、登录页、站内链接/锚点、`_redirects`、`_headers` 与构建清单断言；`node check.mjs` 全部通过（266 个双语键、~322 个本地链接/锚点）。页面截图与结构检查见 `.tmp/ui-docs/`。
- 部署与公网已验证（2026-12-26，deployment `5a2ce11a`）：`https://projectark-fairy.de5.net/`、`/login`（301 → `/login/`）、`/login/`、`/docs`（301 → `/docs/`）、`/docs/`、`/docs/privacy.html`（308 → `/docs/privacy`）、`/docs/account-sync`、`/docs/updates`、`/docs/platforms`、`/release/` 均 200；`/auth.js`、`/app.js`、`/docs/docs.css` 200；`_headers` 在 `/docs/privacy` 与 `/login/` 上返回 `Cache-Control: public, max-age=0, must-revalidate` 与 nosniff/referrer/permissions 头。真实浏览器（msedge headless，1440 与 390）验证：首页零认证请求、无内嵌表单；`/login/` 真实请求 Supabase `GET /auth/v1/settings` → 200，状态显示“认证服务可用。邮箱注册已启用；注册后请完成邮箱验证。”，中英切换正常；文档四页 200 且无横向溢出；`/login` 与 `/docs` 的 301 最终落到尾斜杠 URL。`www.projectark-fairy.de5.net` 的 `/login/`、`/docs/privacy.html` 实测 200；`www` 偶发连接超时（本机网络抖动，非 404）。`/docs/privacy.html` 的 308 是 Cloudflare Pages 的 pretty URL 行为，站内链接仍可正常到达；规范地址以 `/docs/privacy` 为准。

## 使用指南、代码签名政策、GitHub 入口与审批门文案（2026-12-26 第二轮，已部署）

- 新增 `/docs/guide.html`（使用指南）并接入文档中心、全部文档页侧栏/顶栏/页脚与首页、发布中心入口；文档中心计数更新为“5 篇文档 · 3 个入口”，入口卡 7 张（4 篇文档 + 3 个入口，隐私说明为头图）。
- 代码签名政策：首页（`#code-signing-policy`，§ 09）、发布中心（`#code-signing-policy`，§ 04）与更新与签名文档（`#code-signing-policy`）三处使用同一 `.sign-policy` 区块：SignPath 固定署名 “Free code signing provided by SignPath.io, certificate by SignPath Foundation.”、Authors / Reviewers / Approvers 三个角色（均为 `@projectfangzhou` 的单维护者事实）、当前“尚未获批、尚未签名”状态、隐私说明/更新文档/SignPath 条款/仓库链接；三处都写明“签名尚未生效”，未宣称已签名或已获批准。首页 FAQ 增加第 9 问，与下载区、页脚互相链接；发布中心导航、更新文档页脚都有政策锚点。
- GitHub：首页、发布中心、文档中心、使用指南与登录页顶栏/页脚增加 GitHub 仓库首页按钮（`https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI`，`rel="noopener"`，顶栏带内联 SVG GitHub 标记、`aria-hidden`、`aria-label`）；原有 GitHub Releases 链接保留。首页、发布中心与登录页增加“使用指南”入口；顶栏在 1180 / 1080 / 980 / 620 / 390px 逐级收紧，发布中心在 700–980px 恢复、620px 以下隐藏“使用指南”顶栏链接与 GitHub 文字（首屏/页脚仍可达），语言切换保持可用。登录页在 1440 / 1024 / 390px 下无横向溢出，GitHub 按钮可见（390px 仅图标），使用指南与 GitHub 页脚链接可达。
- 审批门文案：按 C# 侧已落地的实现更新首页（hero / fact1 / fact3 / cap02 / cap03 / cap06 / dl.caveat / FAQ）、隐私说明「工具审批与审计」、平台文档、README、PRODUCT 与检查清单：主对话内置工具调用统一经过 `ApprovalGate` 与 `OperationAudit`；低风险工具按 `ToolRisk` 名单规则放行且仍写入审计；风险类别需批准；未分类工具默认要求批准；没有可用审批界面、被拒绝、取消或超时不执行；屏幕操作与 MCP 在各自入口内走同一审批门，Fairy Code 工作区写入与命令仍需逐次批准。移除旧“主对话部分内置工具尚未接入”缺口表述；`check.mjs` 反向断言全站不再出现旧缺口与“每次工具调用都需批准/都进审计”的过度表述。保留 cap04（屏幕操作真实桌面端到端未验收）与 `fairy.log` 敏感信息提示。
- 审计位置与回退（按真实窗口 E2E 后的 `OperationAudit`）：默认 `%APPDATA%\FairyAI\audit`；该位置不可写（如被火绒拦截）时回退到应用目录 `audit\`（与 `fairy.log` 同级）；两处都不可写时审批门无法记录决策，**所有经审批门的工具调用（包括低风险工具）都会被拒绝执行**（返回 `未执行：审批门不可用（…）`），不会绕过审批直接运行。隐私说明（速览表、本机数据、工具审批与审计、你的控制权）、使用指南（审计说明与故障排查）、平台文档、README、PRODUCT 已同步；不再声称审计只在 `%APPDATA%`。
- 真实窗口 E2E（2026-12-26，`.tmp/approval-verify/REPORT.md`）：在未签名构建 + 火绒环境下，用真实应用窗口、主对话、审批门、共享待审批队列与岛窗口，配本地 mock LLM（`http://127.0.0.1:18991`，**不是真实模型**）验证：`clipboard_copy` 调用先进入待审批，点击「允许」后工具才执行（剪贴板由 `BEFORE-APPROVAL` 变为 `E2E-APPROVAL-OK`）并写入 `tool.clipboard_copy / ExternalTransfer / allowed / Reviewer:user` 审计；第二轮点击「拒绝」后剪贴板保持 `DENY-BASELINE`，写 `user-denied` 审计，日志为 `未执行：用户拒绝`。审计回退到应用目录 `audit\operations.jsonl` 经实测生效。**边界**：mock 模型只用于触发真实工具调用，不代表真实模型；只实测了 `clipboard_copy`，其余工具的分类/审批由 `ToolCalling` 测试覆盖；低风险工具未在真实窗口单独点过；屏幕操作的真实桌面端到端仍未验收（cap04 保持“实验中”）。截图 `05-approval-pending.png` / `06-after-allow.png` / `07-after-deny.png`。
- 自检：`node site/build.mjs`（27 个公开资源）与 `node site/check.mjs` 全部通过（296 个双语键、441 个本地链接/锚点）。新增断言覆盖：三处 `Code signing policy` 标题与固定署名、三个角色与 `@projectfangzhou` 链接、隐私链接、更新文档/发布中心/首页政策锚点、未签名现状、使用指南 10 个章节与锚点、真实风险/低风险工具名单、首页/发布中心/文档中心/使用指南/登录页的 GitHub 仓库链接、登录页使用指南入口、旧缺口与过度表述的反向检查。
- 本地浏览器验证（msedge headless，本地静态服务器 `http://127.0.0.1:8790`；`.tmp/ui-guide/verify.mjs` 166/166 通过，`verify-results.json` 有逐项明细）：首页、发布中心、文档中心、使用指南在 1440 / 1024 / 768 / 390 px 以及首页中英文下无横向溢出、顶栏不裁切/不重叠、语言切换正常、GitHub/使用指南/代码签名锚点可达、无控制台错误与 i18n 告警。锚点验证用真实 `location.hash`（站点 `scroll-behavior: smooth`，等待滚动稳定到 top≈84px）；覆盖 `/#code-signing-policy`、`/release/#code-signing-policy`、`/docs/updates.html#code-signing-policy`。截图：`home-1440-zh/en.png`、`home-1440-policy(-en).png`、`home-390-zh/en.png`、`release-1440(-policy).png`、`release-390.png`、`docs-1440/390.png`、`guide-1440/390.png`、`guide-1440-daily.png`、`updates-1440-policy.png`、`home/release/docs/guide-{1024,768}.png`、`home/release/updates-policy-block.png`；明细与截图清单见 `.tmp/ui-guide/REPORT.md`。验证中发现并修复：390px 英文下下载区 `.dl-links` 三个链接不换行导致 37px 横向溢出（`.dl-links` 改为可收缩并换行）；`/docs/guide.html` 的 MCP 描述按 `PC/docs/mcp-backend.md` 更正为标准 MCP（JSON-RPC 2.0 / stdio）；首页 `cap12` 的旧“自定义 HTTP 端点”描述一并更正。
- 部署记录：2026-12-26 部署 `95efdd8b`（首轮）与 `9ebf815c`（登录页补充），源码 `e13eda9`（含 `dae02d3` / `7338f0e`）；`dist` 含 27 个公开资源。线上验证（`.tmp/ui-guide/live-results.json` 20/20，msedge headless）：`https://projectark-fairy.de5.net/`、`/docs/`、`/docs/guide`（`/docs/guide.html` 308）、`/docs/privacy`（`.html` 308）、`/docs/updates`、`/docs/platforms`、`/release/`、`/login/` 均 200；首页/发布中心/更新文档三处固定署名、三角色、隐私链接与 `#code-signing-policy` 锚点均在；首页、发布中心、文档中心、使用指南、登录页的 GitHub 仓库链接与使用指南入口可达；首页与指南在 1440 / 390px（含英文首页 390）无横向溢出；登录页真实请求 Supabase `GET /auth/v1/settings` → 200，状态显示“认证服务可用。邮箱注册已启用；注册后请完成邮箱验证。”；无控制台错误。`_headers` 在 `/docs/guide` 与 `/` 返回 `Cache-Control: public, max-age=0, must-revalidate` 与 nosniff/referrer/permissions 头。`/update-manifest.json` 线上为 sequence 4、Windows 哈希 `5ab6eca1…`；GitHub Release 资产 API `digest` 与下载 `302 → 200` 的 `Content-Length` 121404554 / 62551834 / 40582903 一致。截图：`.tmp/ui-guide/live-home-1440.png`、`live-home-policy-1440.png`、`live-home-390-en.png`、`live-guide-1440.png`、`live-guide-390.png`、`live-release-1440.png`、`live-release-policy-1440.png`。
- 真实窗口 E2E 已通过（mock LLM，见上）；真实模型触发工具调用与其余风险工具未在真实窗口逐一实测。新安装包未在放行环境完成正式安装：正式包在本机仍被火绒拦截（exit 4），验证包安装成功并与构建输出核对一致。

## Supabase 免费版保活

免费版项目长期无活动会被暂停。这里用一个独立的 Cloudflare Worker Cron Trigger 定时向 Supabase 发公开请求。

- Worker：`fairyai-supabase-keepalive`（源码在本目录 `keepalive/`）
- Cron：`0 */6 * * *` UTC，即每天 4 次（00:00 / 06:00 / 12:00 / 18:00 UTC）
- 每次运行请求 3 个公开端点：`/auth/v1/settings`、`/auth/v1/health`、`/storage/v1/version`，带 publishable key 的 `apikey` 头；结果写入 KV `FAIRYAI_KEEPALIVE` 的 `last-run` 键。
- 状态地址：<https://fairyai-supabase-keepalive.2213678198.workers.dev/> 返回最近一次运行结果。本机网络访问 `workers.dev` 会超时，此时用下面的 KV 命令查看。
- 部署/修改：

```powershell
cd site\keepalive
npx wrangler deploy
```

- 查看最近一次运行（需要已登录 wrangler 或 `CLOUDFLARE_API_TOKEN`）：

```powershell
npx wrangler kv key get last-run --namespace-id cef8bd529543447fa67c239fc379b119 --remote
```

2026-12-25 验证记录：先用 `*/5 * * * *` 部署并确认 `2026-12-25T12:45:15Z` 的 cron 运行成功（3 项均 200，`ok: true`）；随后改回 `0 */6 * * *` 重新部署，Cloudflare schedules API 返回仅 `0 */6 * * *` 一条。Worker 的 publishable key 是公开值，不是 secret；每次运行只发送 3 个公开只读请求。

## 2027-01-02 真机验收（`仙灵  alpha 3`；无新包/无新 tag）

- 设备：HUAWEI ANG-AN00（Android 12 / API 31，序列号 NBLVB21722009998）＋ 本机 Windows 11（火绒运行，WLAN IP 当日 192.168.3.65）。
- 升级：alpha.2（versionCode 3000002）经**华为系统安装器**（文件管理 → 下载 → APK → 华为应用市场风险提示“应用备案状态未知/未经检测” →「继续安装」→ 统一身份验证要求**锁屏密码，由用户在手机上输入**）覆盖升级到 alpha.3；`versionName=仙灵  alpha 3`、`versionCode=3000003`，`firstInstallTime` 不变（数据保留）。未走 adb 回退、未卸载。
- PC：真实安装目录启动 alpha.3 → 13 步首次配置向导（DeepSeek / `deepseek-chat` / API Key 留空走 Pi 凭据）；`fairy.log` 出现 `Approval gate connected…`、`Web dashboard listening on http://127.0.0.1:8080/`、`Tray icon shown`、`Fairy AI ready`；8080 监听。
- 通过项：系统安装器升级；启动/更新页（当前 `仙灵  alpha 3`、检查为最新）；手动添加 `192.168.3.65:9877` 配对（PC 日志 `Pairing verification: True`）；任务摘要；真实 DeepSeek `clipboard_copy` 待审批——**允许**（手机点允许，剪贴板变为 `PHONE-ACCEPT-ALLOW-20270102A`，审计 `allowed/用户已批准/user`，`DurationMs=123514`）与**真实手机点击拒绝**（第二轮，剪贴板保持基线，审计 `user-denied/用户拒绝/user`，`DurationMs=32424`，PC `未执行：用户拒绝`）；笔记双向同步（手机→PC `PHONE-ACCEPT-NOTE-20270102A`；PC→手机 `PC-ACCEPT-NOTE-20270102A`，手机“接收 1 条”；PC 实际调用 `search_notes` 确认）与删除墓碑（PC `notes.json` 中手机笔记 `IsDeleted=true`；PC `search_notes` 实际调用返回 `No notes found.`）；撤销（控制中心 API 返回“已撤销 HUAWEI-ANG-AN00 的令牌，它需要重新配对”，设备 1→0，手机“令牌已失效，需要重新配对”，PC 日志 `Desk/Summary request rejected (unpaired)`）；改名（手机清本地令牌并提示重配；**PC 仍保留旧名 HUAWEI-ANG-AN00 令牌并列为已配对**——§1.7.1 第 2 条缺口复现）；错码提示；`RATE-TEST` 前 5 次错码后第 6 次“配对失败次数过多，请 10 分钟后再试。”；关闭局域网服务后 9877 停止、手机“连接电脑超时：请确认手机和电脑在同一个 Wi-Fi，并核对电脑 IP 与端口（默认 9877）。”，重新生成码恢复并最终重配（PC 设备列表仅 `HUAWEI-ANG-AN00`）。
- 未测：整机/应用重启后配对保持、多台手机、防火墙拦截、错误端口、无配对码（no_code）、Android 自动下载/系统安装器更新（alpha.3→alpha.4，需下一版）、Shizuku/通知专项/语音/视觉/性能、Linux。
- 偏差与发现：华为「多屏协同」窗口一度占据前台并拦截脚本鼠标输入（用户关闭后恢复）；PC 控制中心三只复选框/“撤销”按钮未在网页实际点选——三个开关用写入 `config.json` 同一组 `Sync` 字段启用（运行时每次现读，等价），撤销用同一 API + 「Agent 控制中心」访问窗口会话令牌执行；配对窗口“已配对设备”在配对成功后仍显示“暂无已配对设备”（不自动刷新）。**新发现 bug（main 已修，未随 alpha.3 发布）**：审批 5 分钟超时被 `PendingQueueApprover.AskAsync` 捕获取消并返回 `false`，`ApprovalGate` 误记为 `user-denied/用户拒绝`（第一次拒绝轮 `DurationMs=300220`；真实手机点拒绝为第二轮 `DurationMs=32424`）；安全上均为失败关闭，但审计/提示原因不准确。修复：`ApprovalGate.AskUserAsync` 在审批器返回 `false` 时先按调用方取消/审批超时归因，`Permissions` 新增 2 条用例并 31 项通过；alpha.3 包未变，需下一版带入。真实 DeepSeek 多次未调用工具却虚构结果（“剪贴板写入成功”等），显式重试后产生真实 `[FC] Tool call`，以日志/审计为准。
- 配对安全仍未验收（明文 HTTP、无服务端认证、alpha.3 旧限流可换名绕过、配对码无 TTL、改名不撤销 PC 旧令牌）；测试完已按建议关闭局域网服务（`EnableLan=false`，9877 不监听）。详细记录与证据索引：`.tmp/alpha3/phone-acceptance/20270102-1223/summary.md`、`fairy.log`、`operations.jsonl`；计划回写见 `docs/checklists/formal-release-plan.md` §1.1。
- 发布状态：**无新 tag、无新 Release、无新资产；alpha.3 包与清单 sequence 6 未改**。
- **站点部署（2027-01-02 16:27，成功）**：本地 `node site/check.mjs` 全部通过、`node site/build.mjs` 生成 27 个资源。此前（14:07 前后）因 `auth.cloudflare.com` 返回 522、wrangler OAuth 令牌过期无法刷新而多次失败；16:27 改用维护者提供、仅本次使用的 Cloudflare API Token（经 `CLOUDFLARE_API_TOKEN` 环境变量传入，令牌文件用后已删除、不入库；Token 首次权限不足返回 `Authentication error [code: 10000]`，补 **Cloudflare Pages: Edit** 后成功）执行 `npx wrangler pages deploy dist --project-name fairyai-site --branch main --commit-dirty=true`，部署 **`https://5dc4dcff.fairyai-site.pages.dev`**（上传 6 个新文件、19 个已存在，含 `_headers`、`_redirects`）。线上复验：`https://projectark-fairy.de5.net/`、`/release/`、`/docs/guide`、`/docs/platforms`、`/docs/updates`、`/update-manifest.json` 均 200（docs 经 308 跳转到无扩展名地址）；首页/发布中心/指南/平台/更新页均含 2027-01-02 真机功能验收与“配对安全未验收”口径，无 `.tmp/` 路径与旧“真机未验收”表述；`update-manifest.json` 线上 SHA-256 `425cbfb90414ca973e21e8ba766b5023c82d4e888c95d8bad4b13f53c1308f3b` 与仓库一致。线上 HTML 字节数与 `site/dist` 略有差异是 Cloudflare 注入 email-decode 脚本所致，内容核验以上述口径为准。证据：`.tmp/alpha3/phone-acceptance/20270102-1223/live-*.html`、`site-deploy8.log`。**alpha.3 包、tag、Release 与清单未变。**
