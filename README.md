# 仙灵（FairyAI）

一个本地优先的 AI 助手，两端在同一个仓库里：

| 目录 | 是什么 | 技术栈 |
|---|---|---|
| `PC/` | Windows 桌面端（药丸 + 对话面板 / 全屏；面板里可直接处理待审批） | .NET 10 WPF，Inno Setup 打包 |
| `Android/` | 手机端 | .NET MAUI（net10.0-android） |

产品站：<https://projectark-fairy.de5.net/>；文档中心：<https://projectark-fairy.de5.net/docs/>（含[使用指南](https://projectark-fairy.de5.net/docs/guide.html)、[隐私说明](https://projectark-fairy.de5.net/docs/privacy.html)）；发布中心：<https://projectark-fairy.de5.net/release/>；登录页：<https://projectark-fairy.de5.net/login/>。Windows 安装包、Android APK 与 Linux 实验预览包在下载区，文件托管在 GitHub Releases。仓库首页：<https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI>。

代码签名政策（[产品站](https://projectark-fairy.de5.net/#code-signing-policy) / [发布中心](https://projectark-fairy.de5.net/release/#code-signing-policy)）已公布：固定署名为 “Free code signing provided by SignPath.io, certificate by SignPath Foundation.”，Authors / Reviewers / Approvers 三个角色当前均由仓库所有者 `@projectfangzhou` 担任（单维护者项目）。**Windows 安装包目前仍未签名**，项目尚未获得 SignPath Foundation 批准；SmartScreen 可能提示未知发布者，请先核对 SHA-256。详见 `site/DEPLOYMENT.md`。

> 鸿蒙端不在这个仓库里。

两端通过**配对 + 局域网**协作：电脑下发 6 位配对码与每设备令牌（配对码不是一次性的，重新生成新配对码后旧码才失效），之后手机可以读任务摘要、回答待审批、与电脑互相同步笔记；手机本机屏幕操作（Shizuku：点击/滑动/输入/读屏/截屏）已接入代码但默认关闭、需逐项授权并每次确认，尚未真机验收，无障碍自动操作未实现，不宣称手机能自主操作其他 App。**主对话内置工具调用现在统一经过 `ApprovalGate` 与 `OperationAudit`**：低风险工具按代码里的名单由规则放行并写入审计，风险类别需用户批准，未分类的新工具默认按未知风险要求批准，没有可用审批界面、被拒绝、取消或超时不执行。屏幕操作与 MCP 在各自入口内经过同一个审批门；Fairy Code 工作区写入与命令仍需逐次批准；Home Assistant 等外部调用也走同一审批门。审批决策写入本机审计（默认 `%APPDATA%\FairyAI\audit`；不可写时回退到应用目录 `audit\`，与 `fairy.log` 同级；两处都不可写时审批门无法记录决策，所有经审批门的工具调用（包括低风险工具）都会被拒绝执行，不会绕过审批），工具名、参数与结果前 200 字符仍写入本机 `fairy.log`（可能含敏感信息）。详见隐私说明与 `site/DEPLOYMENT.md`。

**当前版本 `仙灵  alpha 3`（预发布，2027-01-01；内部更新号 `3.0.0-alpha.3`；旧 `V3.0.0` 只是测试代号）**。对外显示名统一为“仙灵  alpha 3”（两个空格）：Windows 安装器/文件属性、Android `versionName`、Linux 产品版本与更新窗口均显示该名字；签名清单、包文件名与版本比较仍用 SemVer `3.0.0-alpha.3`（已发布 alpha.2 客户端与清单结构只认该形状）。三端包已重建并发布：Windows `FairyAI_Setup_3.0.0-alpha.3.exe` 121,432,007 B / SHA-256 `38a7a925609b3b9b9d555d83a3689a131864ebe0b690c85f931eeef0c3543bdb`（`NotSigned`）；Android `FairyAI-Android-3.0.0-alpha.3.apk` 62,719,903 B / SHA-256 `e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe`（`versionName=仙灵  alpha 3`、`versionCode=3000003`，发布密钥签名，`apksigner` v2+v3 通过，证书 CN=ProjectARK）；Linux `FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz` 40,604,649 B / SHA-256 `0d427690135fad0f07753501269321bfd4c34d63dc8271294303ff37bd12724c`（217 文件，含 `updates.json`）。更新清单已用离线私钥签为 **sequence 6**（2026-12-31 签发，2027-03-31 到期 UTC），站点 `site/update-manifest.json` 与三端哈希一致。

**自动更新与配对修复已随本版发布**：Windows 默认自动下载到 `%LOCALAPPDATA%\FairyAI\Updates\`、按清单 SHA-256 校验、退出时静默安装或更新窗口「立即重启并安装」；Android 内置 `updates.json`、自动下载 APK 后经系统安装器由用户确认（无静默安装，Android 8+ 需允许未知来源）；Linux 随包 `updates.json`、检查 + 自动下载 tar.gz 暂存但不自动安装/解压。离线测试通过：PC `SignedUpdates` 118 项、`Startup` 19 项、Linux 套件 121 项、Android `SignedUpdates` 124 项、更新助手假安装器 smoke 17 项；三端构建、Android Release 签名、清单验签与站点自检通过；真实清单联网检查、公网小文件下载与 121 MB Windows 安装包真实下载均通过；干净 Windows runner 安装验收 21/21 PASS（2027-01-01，run 53144675849，`.tmp/alpha3/clean-runner/`）。手机-PC 配对修复（PC 按开关监听局域网、Android 允许局域网明文 HTTP、`LanPairing` 52 项）已包含在本版包。**2027-01-02 真机验收**：在 HUAWEI ANG-AN00 / Android 12 + Windows 11 上完成 alpha.3 功能验收（系统安装器升级 alpha.2→alpha.3、首启、配对、摘要、真实待审批允许/真实点击拒绝、笔记双向与墓碑、撤销、改名、错码/限流/服务关闭；证据 `.tmp/alpha3/phone-acceptance/20270102-1223/summary.md`）；同时发现审批 5 分钟超时被误记为 `user-denied`（**main 已修**：`ApprovalGate` 对审批器吞掉取消后返回 `false` 的情况按超时/取消归因，`Permissions` 套件 31 项通过；**未随 alpha.3 发布**，alpha.3 包仍是旧行为）。**未验收**：本版之后的真实自动更新全链路（真实下载 → 退出/重启安装；alpha.2 只提示、不会自动下载）、Android 自动下载/系统安装器更新（alpha.3→alpha.4）、Linux 真机、重启后配对保持/多台手机/防火墙/错误端口/无码；Windows 安装包仍未签名，清单签名 ≠ 安装包代码签名。**配对安全未验收**（明文 HTTP、无服务端认证、旧限流可换名等，见下）。真机步骤见 `docs/checklists/real-device-acceptance-runbook.md`；详见 `PC/docs/auto-update.md`、`site/DEPLOYMENT.md` 与 `.tmp/alpha3/`。

**2027-01-01 发布后自查（正式版阻断，详见 [正式版发布计划 §1.7](docs/checklists/formal-release-plan.md)）**：alpha.3 的配对限流可换 `X-From-Device` 绕过（main 已改为按来源地址 + 全局限流，`LanPairing` 59 项，**未随 alpha.3 发布**）、局域网明文且无服务端认证、配对码无 TTL、重新生成码/改名不撤销旧令牌；Android 安装前复算已在 main 补上（`SignedUpdates` 127 项），alpha.3 APK 仍只在下载/复用时校验。许可证：Linux tar 无任何声明；Windows 实际安装专有 `Everything.exe` 与声明矛盾、缺根 LICENSE/通知、PiAgent 传递依赖未导出；Android 无项目级声明且现有通知含不存在组件。真机功能验收只在可信家庭局域网短时开启，用完点「关闭局域网服务」；真机通过不等于配对安全验收；报告在 `.tmp/alpha3/security-pairing.md`、`security-update.md`、`license-inventory.md`。

**仍需单独说清的状态**：账号注册/登录/邮箱验证可用（真实邮箱走通注册 → 验证邮件 → 回跳 `/login/` → 登录，生产 SMTP 与 QQ／163／Outlook 送达已测；找回密码未确认）；**端到端加密同步仍为实验且不可用**——`VaultSyncService.WriteLocal` 无生产调用方、没有保险库/存储/同步界面入口、`SyncWanted` 不持久化且全仓无赋值、无自动同步、新设备无法导入保险库头；WebDAV 中间集合 MKCOL、失败摘要与 `Ok=false`、过期会话提示已修，但真实 Nextcloud/NAS 与跨设备未验收（证据 `.tmp/sync-verify/REPORT.md`、`PC/docs/account-sync.md`）。alpha.2 的干净 Windows runner 安装验收（21/21 PASS，run 52045933411）与真实模型主对话审批（22/22）仍作历史证据；alpha.3 已补跑干净 runner 安装验收（21/21 PASS，run 53144675849），脚本化真实模型 22/22 本轮未重跑（2027-01-02 真机验收中进行了真实 DeepSeek 待审批允许/拒绝各一次，见 `summary.md`）。2027-01-02 已完成 alpha.3 手机-PC 配对**功能**真机验收，但**配对安全仍未验收**（明文 HTTP、无服务端认证、旧限流、令牌生命周期，见 [正式版发布计划](docs/checklists/formal-release-plan.md) §1.1/§1.7.1）。

## 构建

**桌面端**

```
cd PC
dotnet build MyAiAssistant.csproj -c Release
```

安装包用 `PC/Installer/` 下的 Inno Setup 脚本打包。

**手机端**

```
cd Android
$env:JAVA_HOME='<JDK 21>'
dotnet build -f net10.0-android -p:AndroidSdkDirectory=<Android SDK>
```

Release 签名需要环境变量 `ANDROID_KEYSTORE_PATH` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_ALIAS` / `ANDROID_KEY_PASSWORD`，或直接跑 `Android/build-release.ps1`（它从仓库外的 `~/.fairyai-keys` 读取）。**签名材料不进仓库。**

## 测试

```
# 手机端（控制台断言程序）
dotnet run --project Android/Tests/Tools
dotnet run --project Android/Tests/Notes
dotnet run --project Android/Tests/Vision
dotnet run --project Android/Tests/Screen
dotnet run --project Android/Tests/SignedUpdates

# 桌面端
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1      # 全部套件（48 个）
dotnet run --project PC/Tests/NoteSync
dotnet run --project PC/Tests/PairedDesk
dotnet run --project PC/Tests/SummarySync
dotnet run --project PC/Tests/Dashboard
dotnet run --project PC/Tests/Account
dotnet run --project PC/Tests/Sync
dotnet run --project PC/Tests/Vault
```

手机端另有 `Android/Tools/check_xaml.py`（XAML 结构与代码后置一致性）和 `Tools/find_mojibake.py`（双重编码中文扫描）。

> 跑桌面端测试前把 `TEMP`/`TMP` 指向一个可写目录（本机默认为 `D:\cache\temp`，沙箱里不可写）。

## 许可

MIT，见 `LICENSE`。第三方组件清单在各端的 `THIRD-PARTY-NOTICES.md`。
