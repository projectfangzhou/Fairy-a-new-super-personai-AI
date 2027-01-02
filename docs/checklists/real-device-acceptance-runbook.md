# 真机验收手册：Android ↔ Windows（`仙灵  alpha 3`）

> 用途：执行 `formal-release-plan.md` §1.1（手机-PC 配对）与 §1.5（Android 真机）的验收。**本手册是步骤，不是验收结果**；跑完后把实际结果与证据写回 `formal-release-plan.md`、`site/DEPLOYMENT.md` 与指南。
>
> 目标设备/主机：HUAWEI ANG-AN00（Android 12 / API 31）＋ 本机 Windows 11。Linux、多台手机、alpha.3→alpha.4 自动更新全链路不在本手册范围。
>
> **验收结果（2027-01-02，本手册已执行）**：核心功能通过——系统安装器升级 alpha.2→alpha.3、首启、手动添加配对、任务摘要、真实 DeepSeek 待审批（手机点允许；另一次手机真实点拒绝）、笔记双向同步与删除墓碑、撤销、改名、错码、限流（alpha.3 旧实现）、关闭局域网服务超时与重新生成码恢复、更新页显示当前为最新。未测：整机/应用重启后配对保持、多台手机、防火墙、错误端口、无配对码、Android 自动下载/系统安装器更新（需 alpha.4）、Shizuku/通知专项/语音/视觉/性能。新发现：审批 5 分钟超时会被误记为 `user-denied/用户拒绝`（main 已修：`ApprovalGate` 区分超时/取消/用户拒绝，`Permissions` 31 项通过；未随 alpha.3 发布）；配对窗口“已配对设备”不自动刷新。**真机功能通过 ≠ 配对安全验收**（明文 HTTP、无服务端认证、旧限流、令牌生命周期仍未解决）。完整记录、证据索引与偏差说明：`.tmp/alpha3/phone-acceptance/20270102-1223/summary.md` 与 `formal-release-plan.md` §1.1。
>
> **2027-01-01 安全自查提示（先读）**：alpha.3 的局域网配对是**明文 HTTP、无服务端身份认证**；配对限流可换 `X-From-Device` 绕过（main 已改为按来源地址 + 全局限流，但**未随 alpha.3 发布**），配对码无有效期、重新生成码/改名不撤销旧令牌。真机功能验收只在**可信家庭局域网、短时间开启**下做，完成后点「关闭局域网服务」；不要在公共 Wi-Fi、端口转发/ngrok 下配对。真机通过 ≠ 配对安全验收；正式版前按 `formal-release-plan.md` §1.7 修复并复验。详见 `.tmp/alpha3/security-pairing.md`。

## 0. 已知基线（2027-01-01 21:20–21:30 只读核查）

| 项 | 值 |
|---|---|
| 手机 | HUAWEI ANG-AN00，Android 12（API 31） |
| 手机现有应用 | `com.fairyai.assistant`，`versionName=3.0.0-alpha.2`，`versionCode=3000002`，`apkSigningVersion=3` |
| 手机现有签名 | `CN=ProjectARK`，SHA-256 `540651f744cefa788c9cbef3926839cede83ae7e4cd79fab3c0abd211ea78b82`（与 alpha.3 同证书，可直接覆盖升级，**不要卸载**） |
| 手机连接 | 21:24 曾在 `adb devices` 中为 `device`；21:30 已断开。明早需重连、解锁并确认 USB 调试授权 |
| PC 安装 | `C:\Users\l1763\AppData\Local\Programs\仙灵\`，199 文件 / 243,952,439 B；`MyAiAssistant.exe` ProductVersion `仙灵  alpha 3`，FileVersion `3.0.0.0`；卸载 `DisplayVersion` 同显示名 |
| PC 当前数据 | 默认安装目录尚无 `config.json` / `fairy.log`（首启尚未完成）；`~/.pi/agent/auth.json` 存在（527 B，2026-12-20，**不要打印内容**） |
| 网络 | PC WLAN IP `192.168.3.64/24`，SSID `HUAWEI-R1G7GX`，网络类别 **Private** |
| 防火墙 | 已有两条 `MyAiAssistant` 入站 Allow / Private 规则；如被删除需在首次提示或设置中放行 |
| 配对端口 | `9877`；PC 应用未启动/未生成配对码前不会监听 |
| Android 包 | `.tmp/alpha3/FairyAI-Android-3.0.0-alpha.3.apk`，62,719,903 B，SHA-256 `e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe` |

> 以上值可能变化；以步骤 0 的实测为准。PC 上另有 VMware 虚拟网卡（192.168.85.1 / 192.168.13.1），**配对只用 WLAN 地址**。

## 1. 明早准备（约 5 分钟）

1. 手机充电、解锁、保持亮屏；USB 连接电脑，手机上允许「USB 调试」授权；`adb devices` 应显示 `device`（不是 `unauthorized`）。
2. 手机与电脑连同一个 Wi-Fi（PC 上确认 `WLAN` 的 IP 是 `192.168.3.x`、网络类别 Private）。
3. 若手机开启省电/休眠限制，测试期间临时保持仙灵在前台。
4. 确认 PC 上没有残留的测试实例（`Get-Process MyAiAssistant`）；本次用默认安装目录的真实 alpha.3。
5. 测试用**标记文本**（不要用真实敏感笔记作为同步素材）；如需截图/录屏，先想好哪些窗口会露出配对码或设备令牌，证据里要遮挡。

> 华为系统可能弹出「纯净模式 / 外部来源应用」拦截。**不要擅自关闭系统安全设置**；先把拦截原文和界面记录下来，由用户决定是否放行。若只能走 `adb install -r`，必须在记录里写明“走了 adb，未验证系统安装器 UI”，不能算作系统安装器/未知来源验收通过。

## 2. 步骤 0：基线（只读，2 分钟）

```powershell
# 手机：在线状态、型号、系统、当前版本
adb devices
adb -s <序列号> shell getprop ro.product.model
adb -s <序列号> shell getprop ro.build.version.release
adb -s <序列号> shell dumpsys package com.fairyai.assistant | Select-String 'versionName|versionCode|firstInstallTime|lastUpdateTime|apkSigningVersion'

# PC：安装、版本、网络、监听、防火墙
$exe = 'C:\Users\l1763\AppData\Local\Programs\仙灵\MyAiAssistant.exe'
[System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe) | Select-Object ProductVersion,FileVersion
(Get-NetIPAddress -InterfaceAlias WLAN -AddressFamily IPv4).IPAddress
Get-NetConnectionProfile -InterfaceAlias WLAN | Select-Object Name,NetworkCategory
Get-NetTCPConnection -LocalPort 9877 -State Listen -ErrorAction SilentlyContinue
Get-NetFirewallRule | Where-Object { $_.DisplayName -match 'MyAiAssistant' } | Select-Object DisplayName,Enabled,Direction,Action,Profile
Test-Path (Join-Path (Split-Path $exe) 'config.json')
```

把输出保存到 `.tmp/alpha3/phone-acceptance/<时间戳>/00-preflight.txt`。确认：
- 手机还是 alpha.2（若已不是，记录实际版本；若已卸载或换了手机，先停下来重新判断基线）。
- PC 的 WLAN IP 与手机同一网段；防火墙规则仍在。

## 3. 步骤 A：手机升级 alpha.2 → alpha.3

### A1 推荐：走真实系统安装器（验证“安装未知应用”）

```powershell
adb -s <序列号> push .tmp\alpha3\FairyAI-Android-3.0.0-alpha.3.apk /sdcard/Download/FairyAI-Android-3.0.0-alpha.3.apk
```

在手机上：
1. 打开「文件管理」→「下载」→ 点 `FairyAI-Android-3.0.0-alpha.3.apk`。
2. 系统安装器出现；若提示“不允许安装未知应用”，按提示给文件管理/浏览器开启「安装未知应用」权限（记录具体路径与界面），回到安装器。
3. 确认安装（应显示为**更新/升级**，不是全新安装；同签名可覆盖，数据保留）。
4. 安装完成后点「打开」；观察启动/首启/主界面，并截屏。

证据：安装器升级界面、未知来源授权界面（如有）、安装完成界面、启动后界面；`adb` 版本查询（步骤 A2）。

> 如果华为「纯净模式」或安全策略直接阻止安装：停止，截图/记录原文与系统提示，问用户是否允许调整；不要绕过系统安全机制。备用路径 `adb install -r <apk>` 只用于验证升级与签名，**不替代**系统安装器验收。

### A2 升级后核对

```powershell
adb -s <序列号> shell dumpsys package com.fairyai.assistant | Select-String 'versionName|versionCode|lastUpdateTime'
adb -s <序列号> shell pm path com.fairyai.assistant
```

期望：`versionName=仙灵  alpha 3`、`versionCode=3000003`、`lastUpdateTime` 更新、数据保留（已有对话/笔记/设置还在）。若出现首启向导或数据丢失，记录为异常（升级不应丢数据）。

### A3 Android 更新入口（只验证“当前已是最新”）

手机底部「设置」→「软件更新」卡片：
- 版本应显示 `仙灵  alpha 3`；自动更新开关存在；点「检查更新」应判定为当前/已是最新（线上清单 sequence 6 的 Android 版本是 alpha.3）。
- **不要**把这一步当作自动下载/系统安装器验收：alpha.3 目前是最新版本，没有更高版本可下载；真正的 Android 自动下载 + 系统安装器需要下一个版本（alpha.4）作为目标。alpha.2 只提示、不会自动下载，所以“alpha.2 → alpha.3 自动安装”不存在。

## 4. 步骤 B：PC 启动、生成配对码、手机配对

### B0 启动 PC 真实 alpha.3

1. 从开始菜单或安装目录启动 `MyAiAssistant.exe`（若 SmartScreen/火绒提示，记录提示并放行；安装包未签名是已知边界）。
2. 首次启动应进入「仙灵 - 首次配置」向导：完成主模型配置。主模型 API Key 可以留空——应用会从本机 Pi 登录凭据 `~/.pi/agent/auth.json` 读取与当前服务商匹配的 key（不会写回 `config.json`）；也可输入自己的 key。点「测试」确认连通，再完成向导。语音/视觉等可跳过。
3. 启动后确认托盘图标、药丸/停靠条；`fairy.log` 应出现 `Approval gate connected to the shared pending queue`、`Fairy AI ready`。打开控制中心 `http://127.0.0.1:8080/`。
4. 证据：首次配置窗口、主界面、控制中心、`fairy.log`（保存副本，**不要保存/分享 `config.json` 与 `auth.json`**）。

### B1 PC 生成配对码

1. 托盘菜单 →「设备互联配对」，窗口标题 `设备互联（Android 手机配对）- 仙灵`。
2. 点「生成新配对码」。窗口应显示 6 位配对码、`http://192.168.3.64:9877`（以实际 WLAN IP 为准）、防火墙提示与已配对设备列表。
3. 确认监听：

```powershell
Get-NetTCPConnection -LocalPort 9877 -State Listen | Select-Object LocalAddress,LocalPort,State,OwningProcess
```

期望 `0.0.0.0:9877`（`EnableLan=true` 时监听局域网）。若只有 `127.0.0.1`，配对窗口会提示“仅本机监听”，应停下检查 `config.json` 的 `Sync.EnableLan`。

证据：配对窗口（**遮挡 6 位配对码**，或只留前两位）、监听输出。配对码是临时秘密，不要写进最终验收记录。

### B2 手机配对

1. 手机底部「看板」→「设备连接」→「连接到电脑」。
2. 设备名称填一个唯一名字（如 `HUAWEI-ANG-AN00`）；多台手机必须不同名。
3. 先走手动添加（更可控）：在「手动添加设备」填 `192.168.3.64:9877` → 点「添加」→ 在列表选中该电脑。
4. 输入 PC 窗口的 6 位配对码 → 点「配对」。
5. 期望：提示配对成功；设备条目显示「已配对」；PC 配对窗口「已配对设备」出现该设备名；控制中心「手机任务摘要」的已配对设备表出现该设备。
6. 再试发现路径（可选）：点「启动发现服务」→「搜索设备」；能发现则记录，失败但手动添加可用也如实记录（§1.1 允许“发现/手动添加”）。

证据：手机配对前后界面、PC 配对窗口已配对设备、控制中心设备表、`fairy.log` 的配对日志（不要露令牌）。

### B3 持久化

- 手机关掉仙灵再打开（`adb shell am force-stop com.fairyai.assistant` 后重新启动），PC 重启应用；不重新配对，手机「任务」页刷新应仍可用，PC 控制中心仍列出该设备。
- 如时间允许，重启手机与电脑各一次再检查（这是 §1.1 第 1 条的要求；只做应用重启的，记录里写清“未重启整机”）。

## 5. 步骤 C：开关与功能（核心）

### C1 打开两边开关

1. PC 控制中心 `http://127.0.0.1:8080/` →「手机任务摘要」区块，勾选：
   - `允许已配对设备读取任务摘要`
   - `允许已配对手机查看任务并回答待审批`
   - `允许已配对手机与这里同步笔记`
   然后点「保存」。
2. 手机「看板 → 设备连接」：打开「电脑任务摘要」开关 → 点「立即检查一次」；打开「笔记同步」开关 → 点「立即同步」。
3. 这些开关默认都关、彼此独立；只开其中一部分时验证对应功能不串（可选）。

### C2 任务摘要 + 待审批（共用队列）

要产生一个“任务 + 待审批”，最简单的是在 PC 主对话（`Alt+Space` 或药丸）用真实模型请求一次 `clipboard_copy`（与真实模型审批验收同型）：

- 提示词示例：`请只调用一次 clipboard_copy 工具，把文本 PHONE-ACCEPT-<时间戳> 写入系统剪贴板，然后简短回复我结果。这是普通聊天里的工具调用测试，不要操作屏幕。`
- PC 岛窗口应出现审批块；同时手机「任务」页应出现该任务与「待审批」项。
- 在**手机**上点「允许」：PC 剪贴板应变为该文本；PC 岛/控制中心待审批应消失；`fairy.log` 与审计日志应有记录。
- 再来一轮，在**手机**上点「拒绝」（或 PC 端允许、手机端拒绝交叉一次）：工具不得执行，剪贴板保持基线；PC 与手机都看到已回答。
- 任一处回答后另一处立即/刷新后消失，证明是同一队列。

> 如果模型/网络不可用，任务摘要和待审批无法用真实对话生成；可先用其他会入队的行为（如 Fairy Code 任务）验证任务列表，但待审批仍需一次真实风险工具调用，记录实际覆盖范围。不要用假数据冒充实机通过。

证据：PC 审批块、手机任务/待审批界面（允许与拒绝各一次）、剪贴板前后、PC `fairy.log`、审计 `operations.jsonl`（若写到 `%APPDATA%\FairyAI\audit` 被拦截，按回退到应用目录 `audit\operations.jsonl` 记录）。

### C3 笔记同步

1. PC 对话里让仙灵创建一条笔记：`请调用 create_note 创建一条标题为「PHONE-ACCEPT-<时间戳>」、正文为「来自电脑」的笔记，然后告诉我结果。`（或先在手机「看板 → 笔记」新建，再同步到 PC）。
2. 手机先到「看板 → 笔记与提醒」查看/新建一条带标记的笔记；再回到「看板 → 设备连接」→「笔记同步」点「立即同步」，应看到 PC 的笔记，并把手机笔记推到 PC。
3. PC 对话里让仙灵 `search_notes` 查该标记，应能读到手机写入的内容。
4. 在手机上删除一条测试笔记并同步；PC 端 `search_notes` 不应再返回它（墓碑同步）。哪边后改以哪边为准。
5. 只动测试笔记，不要删除用户真实笔记。

证据：手机笔记列表/同步结果文案、PC `search_notes` 结果、`/notes/sync` 相关日志（不露令牌）。

### C4 撤销与改名（放在最后）

- 控制中心「手机任务摘要」→ 对设备点「撤销」→ 手机刷新「任务」页应失败/提示无权限（403 语义），不能再看任务；重新配对后才能恢复。
- 手机改设备名（设备连接页改名并保存）→ 旧令牌失效，提示重新配对；重新生成配对码并配对。
- 证据：撤销后的手机提示、PC 设备列表变化、日志。

## 6. 步骤 D：失败路径（避免锁死主线）

按顺序做，做一项记一项；网络/防火墙类如无把握可标“未测”，不要假通过。

1. **错码**：输入一个错误 6 位码一次 → 提示「配对码不正确，或电脑已重新生成配对码。」；随后用正确码仍可配对。
2. **限流**：代码为**每个设备名 10 分钟内最多 5 次配对尝试**。可用一个临时设备名（如 `RATE-TEST`）连续错 5 次，第 6 次应提示「配对尝试过多，请 10 分钟后再试」；随后把设备名改回真实名继续（不同名不共享计数）。不要在真实设备名上把 5 次用完，否则要等 10 分钟。
3. **电脑未启动服务**：PC 配对窗口点「关闭局域网服务」→ 手机配对/刷新失败并按提示重试；再点「生成新配对码」恢复（旧码失效、旧令牌在新码生成后是否仍有效需按实现核对；以实际为准）。
4. **IP/端口错误**：手动添加一个错误端口（如 `192.168.3.64:9999`）→ 应给出连接失败/超时提示，不崩溃。
5. **防火墙**：不擅自关闭安全软件/防火墙规则；若用户同意，可临时禁用 `MyAiAssistant` 入站规则验证“被拦截”提示，再恢复。未做就记“未测”。
6. **改名**：见 C4。
7. **多台手机**：本轮只有一台手机，无法验证；记录为未测。
8. **无配对码**：若能在不破坏已配对状态的前提下复现（例如清掉配对码但保留服务），验证 `no_code` 提示；否则记为未测。

## 7. 证据、命令与命名

统一放在 `.tmp/alpha3/phone-acceptance/<YYYYMMDD-HHmm>/`（已被 git 忽略；不要把 `config.json`、`auth.json`、设备令牌、配对码原文、真实聊天/笔记内容提交进仓库）。建议命名：

- `00-preflight.txt`、`01-android-installer.png`、`02-android-after-install.png`、`03-android-update-page.png`
- `04-pc-wizard.png`、`05-pc-pairing-window-redacted.png`、`06-pc-listener.txt`
- `07-android-paired.png`、`08-pc-control-center.png`、`09-phone-tasks-pending.png`、`10-phone-allow.png`、`11-phone-deny.png`
- `12-phone-notes-sync.png`、`13-pc-search-notes.txt`、`14-phone-revoked.png`、`15-phone-update-page.png`
- `fairy.log`（PC 副本）、`operations.jsonl`（若存在）、`logcat.txt`、`summary.md`（当天填写）

手机截图（避免 PowerShell 重定向破坏 PNG）：

```powershell
adb -s <序列号> shell screencap -p /sdcard/fairy-evi.png
adb -s <序列号> pull /sdcard/fairy-evi.png .tmp\alpha3\phone-acceptance\<时间戳>\07-android-paired.png
```

PC 截图可用 `Win+Shift+S` 或 PowerShell `System.Drawing` 抓屏；手机/PC 的配对码与令牌要遮挡。PC 证据：复制安装目录 `fairy.log` 与存在的审计文件；`Get-Content` 仅用于检查，不要分享原始 `config.json`。

## 8. 判定与回写

“通过”的每一项都要有对应证据（截图/日志/命令输出），并在 `formal-release-plan.md` §1.1 与 §1.5 逐条勾选/写明：

- [ ] alpha.2 → alpha.3 真机升级（系统安装器路径，或注明只走 adb）
- [ ] 首启/启动正常，版本显示 `仙灵  alpha 3`
- [ ] 手机发现或手动添加 → 配对成功，两边都显示已配对
- [ ] 重启应用（及整机，若做）后配对仍有效
- [ ] PC 三个开关 + 手机两个开关后：任务摘要可见
- [ ] 手机回答真实待审批（允许/拒绝至少各一次），PC 同步消失，审计记录完整
- [ ] 笔记双向同步与删除墓碑
- [ ] 撤销/改名后旧令牌失效（以及错码/限流/服务关闭等失败路径中实际测过的项）
- [ ] Android 更新页显示当前 `仙灵  alpha 3` 且检查为最新；**自动下载/系统安装器更新本轮未测（需 alpha.4）**

本轮**不**覆盖、不要写进通过项：Linux 真机、多台手机、防火墙拦截（若没做）、alpha.3→alpha.4 真实自动更新全链路、Windows 安装包签名、SignPath。

跑完后回写：`docs/checklists/formal-release-plan.md`（§1.1、§1.5、§2 顺序）、`site/DEPLOYMENT.md`、`site/docs/guide.html` 与 `docs/` 中“真机未验收”的表述（只在证据足够时改），以及 `site/check.mjs`（若改了站点文案，跑 `node site/check.mjs`）。证据关键文件在 `.tmp` 下，文档只引用路径/结论，不把密钥、令牌、配对码原文带进仓库。

## 9. 回滚与止损

- 不要为了“重来”卸载 alpha.3：同签名覆盖升级保留数据；降级安装会被 Android 拒绝（versionCode 更低），不要尝试。
- 配对异常：先看 PC 配对窗口「局域网服务」状态、`Get-NetTCPConnection -LocalPort 9877`、防火墙与同 Wi-Fi；必要时「关闭局域网服务」后重新「生成新配对码」；控制中心可撤销令牌。
- 出现崩溃/数据异常/安全疑虑：停止后续步骤，保留现场（日志、截图、`adb bugreport` 可选），按实际记录，不继续“补通过”。
