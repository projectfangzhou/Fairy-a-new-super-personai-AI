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

**自动更新（2026-12-31 源码已实现，未发布）**：PC / Android / Linux 三端已加入自动更新并通过离线测试——PC `SignedUpdates` 106 项、`Startup` 19 项（更新接线）、Linux 套件 110 项、Android `SignedUpdates` 115 项，更新助手假安装器 smoke 17 项，真实清单联网检查与真实小文件公网 HTTPS 下载 + 哈希校验通过；Android Debug 构建成功（Debug APK 为 fast deployment 壳，不是最终自包含包），**Release 签名构建成功**（`RELEASE_BUILD_EXIT=0`，6 警告/0 错误；Release APK 62,413,829 B / SHA-256 `6334454c4803feaf6b14520873a2a3ca6e8378920ada9881db8116299c0ab240`，`apksigner verify` v2+v3 通过，发布证书 CN=ProjectARK，含 `assets/updates.json` 与 FileProvider 清单；Release APK 是自包含最终安装包）（详见 `PC/docs/auto-update.md`）。**尚未发布 `v3.0.0-alpha.3`**（本轮没有构建 alpha.3 版本包；新 Android Release APK 版本仍为 alpha.2、未上传 Release）：当前线上/下载的 `v3.0.0-alpha.2` 仍是“Windows 只提示、Android/Linux 不检查、不自动下载或安装”，清单仍为 alpha.2 的 sequence 5。下一版行为：Windows 默认自动更新（发现新版自动下载到 `%LOCALAPPDATA%\FairyAI\Updates\`、按清单 SHA-256 校验、退出时静默安装或更新窗口「立即重启并安装」；关闭后退出不装，仍可手动检查/下载/重启安装）；Android 内置 `updates.json`、自动下载 APK 后经系统安装器由用户确认（无静默安装，Android 8+ 需允许未知来源）；Linux 随包 `updates.json`、检查 + 自动下载 tar.gz 暂存但不自动安装/解压。**未验收**：alpha.2 → alpha.3 真实下载 + 校验 + 退出安装 + 重启安装、Android 真机系统安装器/未知来源、Linux 真机、本机对 GitHub 大文件的完整下载（本机加速器缓冲/超时、Android 下载 HTTP 502 或超时）；Windows 安装包仍未签名，清单签名 ≠ 安装包代码签名。手机-PC 配对修复同样尚未发布。

**当前版本 `v3.0.0-alpha.2`（预发布，2026-12-27）**。**2026-12-31 复核发现该发布包的手机-PC 配对不可用**：电脑端局域网服务只监听本机回环，Android 端也未允许局域网明文 HTTP；源码已修、新增 `PC/Tests/LanPairing` 52 项检查，但修复尚未进入任何发布包，也还没有真机验收（见 [正式版发布计划](docs/checklists/formal-release-plan.md)）。账号与同步的现状必须单独说清：账号注册/登录/邮箱验证可用（注册 → 验证邮件 → 回跳 `/login/` → 登录已由维护者用真实邮箱走通，生产 SMTP 与 QQ／163／Outlook 送达已测；找回密码邮件未确认）；**端到端加密同步仍为实验且不可用**——`VaultSyncService.WriteLocal` 无生产调用方（聊天/设置/主题不进入同步）、没有保险库/存储/同步界面入口、`SyncWanted` 不持久化且全仓无赋值、无自动同步、新设备无法导入保险库头；WebDAV 中间集合 MKCOL、失败摘要与 `Ok=false`、过期会话提示本轮已修，但真实 Nextcloud/NAS 与跨设备未验收。审计证据见 `.tmp/sync-verify/REPORT.md` 与 `PC/docs/account-sync.md`。干净 Windows runner 安装验收见 `.tmp/clean-install/alpha2/`（正式包，21/21 PASS，运行 52045933411）；真实模型主对话审批见 `.tmp/real-approval/REPORT.md`（安装后的 alpha.2 验证构建，与正式包应用载荷相同：DLL 哈希 `b9297765…` 与干净机正式包一致；两次运行均 22/22）；`SignedUpdateService` 联网验证 alpha.2 为 `current`、alpha.1 得到 `available` 并通知 alpha.2（`.tmp/alpha2/update-live.log`）。站点已部署（最新 `7e16b4b5.fairyai-site.pages.dev`），线上版本与清单为 alpha.2 / sequence 5。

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
