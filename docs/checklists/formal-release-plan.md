# 正式版发布计划（截至 2027-01-02，基线 仙灵  alpha 3 / 内部 3.0.0-alpha.3）

> 用途：把"alpha 3 已发布"与"正式版还需要什么"分开。`new-version-checklist.md`（59/40）和
> `v2.0-checklist.md`（49/75）记录需求条目；本文件只列**正式版阻断项**、**验收标准**与**顺序**。
>
> 状态：`✅ 已验收` / `🟡 源码与离线测试通过，未真机或未接入口` / `⬜ 未完成或未开始`。
> 单维护者项目，不给日历日期；每项完成以可复跑的证据为准。

## 0. 当前基线（不要重复宣称）

- 当前版本 **`仙灵  alpha 3`**（内部更新号 `3.0.0-alpha.3`；旧 V3.0.0 为测试代号，2027-01-01）三平台包已发布。
  三端包与清单 sequence 6 的哈希见 README 与 `site/DEPLOYMENT.md`。alpha.2（2026-12-27）的历史验收仍有效：
  Windows 正式包在 GitHub 托管 Windows Server 2025 runner 上 21/21 通过（`Verify Windows Install`），真实模型
  `clipboard_copy` 允许/拒绝 22/22 ×2（`.tmp/real-approval/REPORT.md`）。
  **alpha.3 已补做干净机安装验收**：2027-01-01 在 `windows-latest`（image `win25-vs2026`）runner 上对发布资产
  `FairyAI_Setup_3.0.0-alpha.3.exe`（SHA-256 `38a7a925…`）跑 `Verify Windows Install`，**21/21 PASS**
  （run `53144675849`；下载哈希、静默安装 199 文件、ProductVersion `仙灵  alpha 3`、首启向导、注入配置后
  看板/审批门/托盘/ready、静默卸载、卸载键移除均通过；证据 `.tmp/alpha3/clean-runner/`）。**2027-01-02 在本机 Windows 11 实体机完成 alpha.3 首次配置向导、真实模型待审批与手机-PC 真机功能验收**（HUAWEI ANG-AN00 / Android 12；详见 §1.1 与 `.tmp/alpha3/phone-acceptance/20270102-1223/summary.md`）；alpha.3 仍**未**重跑脚本化真实模型 22/22（alpha.2 的 22/22 为历史证据），手机-PC 配对**安全**未验收。
- 账号：注册 → 验证邮件 → 回跳 `/login/` → 登录已用真实邮箱走通；生产 SMTP 与 QQ／163／Outlook
  送达已测；找回密码、限流、更广邮箱未确认。
- 同步：**引擎/服务层可测，应用内不可用**（无 UI、无数据桥、`SyncWanted` 不持久化、无自动同步、
  新设备无法加入、真实 WebDAV 未验收）。
- 手机-PC 配对：修复（PC 按 `EnableLan` 监听局域网、Android 允许局域网明文、`LanPairing` 52 项）**已包含在
  alpha 3 发布包**；2027-01-02 已完成**真机功能验收**（升级、配对、摘要、真实待审批允许/拒绝、笔记双向与墓碑、撤销、改名/错码/限流/服务关闭，见 §1.1）。**配对安全仍未验收**（明文 HTTP、无服务端认证、旧限流可换名绕过等，§1.7.1）。
- Android 文件互传：**Android 端 LocalSend 发送入口与接收服务未接出**，当前不能互传文件；官网与 README 已按实际说明。
- Android/Linux：2027-01-02 在 HUAWEI ANG-AN00 / Android 12 上完成 **alpha.2→alpha.3 系统安装器覆盖升级**（文件管理→下载→APK→华为安装器/应用备案风险提示→锁屏密码由用户输入）、版本/数据保留、更新页显示当前 `仙灵  alpha 3` 且检查为最新，以及配对/摘要/审批/笔记/撤销/改名/错码/限流/服务关闭功能验收（见 §1.1）。**未测**：应用或整机重启后配对保持、Android 自动下载/系统安装器更新（需 alpha.4）、多台手机、防火墙、错误端口、无码、Shizuku/通知/语音/视觉/性能；Linux 未真机启动。
- 自动更新（**已随 alpha 3 发布**）：PC / Android / Linux 三端均内置更新配置；离线测试通过（PC `SignedUpdates` 118、
  `Startup` 19、Linux 121、Android 124；更新助手假安装器 smoke 17）；真实清单联网检查 PASS（alpha.3=current；
  alpha.2/alpha.1=available 并通知 alpha.3）、真实公网下载线上清单与哈希一致、真实从 GitHub 下载 Windows 安装包
  121,432,007 B 且 SHA-256 一致；Android Release 签名构建成功——APK 62,719,903 B / SHA-256 `e241b86a…`，
  `versionName=仙灵  alpha 3`/`versionCode=3000003`，`apksigner` v2+v3 通过、发布证书 CN=ProjectARK，见
  `PC/docs/auto-update.md`。**alpha.2 只提示、不会自动下载**：从 alpha.2 升级到 alpha 3 需手动下载；
  “alpha.2 → alpha.3 自动安装”不是存在的路径。**本版之后的真实自动更新全链路**（已安装 alpha.3 发现更高版本 →
  真实下载 → 退出/重启安装）、Android 真机自动下载/系统安装器更新（需下一版；2027-01-02 仅验证了手动 System Installer 升级 alpha.2→alpha.3）、Linux 真机仍未验收（见 §1.5）；**手机-PC 配对功能**已于 2027-01-02 真机验收（安全未验收，§1.1/§1.7.1）；Windows 安装包仍未签名。
- SignPath：未申请、未获批、未签名；账号自助注销：明确不做（人工邮件）。

## 1. 正式版阻断项（P0）

### 1.1 手机-PC 配对：先修复再真机验收

**2026-12-31 已完成的源码修复（已随 `仙灵  alpha 3` 发布，2027-01-01）：**
- PC `LanSyncService` 从 `HttpListener`（非管理员只能绑 localhost；`http://+:9877` 实测 Access denied）
  改为原始 `TcpListener` HTTP/1.1 服务；`EnableLan=true` 时监听 `0.0.0.0`。
- 配对窗口「生成新配对码」同时持久化 `Sync.Enabled=true` / `EnableLan=true` 并启动局域网服务；
  窗口显示真实端点、防火墙提示与已配对令牌（来自持久化 `PairedDeviceTokens`），并提供「关闭局域网服务」。
- Android `AndroidManifest.xml` 增加 `android:usesCleartextTraffic="true"`（targetSdk 36 默认禁止
  `http://<局域网IP>:9877`）；设备名在配对前保存；改名会清除旧令牌并提示重新配对；配对失败按
  `no_code` / `bad_code` / `rate_limited` / 连接失败分别提示；配对开关要求已有令牌。
- 新增 `PC/Tests/LanPairing`（52 项）：经本机 LAN 地址走真实 TCP 服务验证 `/announce`、`/pair`
  （错码 403、无码 409、限流 429）、`/summary`、`/desk`、`/desk/answer`、`/notes/sync`、`/send`、
  `/sync/config`；并验证 `ConnectivityManager.StartLanAsync/StopLanAsync`。`node site/check.mjs` 通过。

**验收步骤与证据清单见 [`real-device-acceptance-runbook.md`](real-device-acceptance-runbook.md)。**

**2027-01-02 真机功能验收（HUAWEI ANG-AN00 / Android 12 + Windows 11；完整记录与证据索引 `.tmp/alpha3/phone-acceptance/20270102-1223/summary.md`、`fairy.log`、`operations.jsonl`）：**
- ✅ **升级**：通过华为系统安装器从 alpha.2 覆盖升级到 alpha.3（文件管理→下载→APK→应用备案风险提示→「继续安装」→**锁屏密码由用户在手机上输入**）；`versionName=仙灵  alpha 3`、`versionCode=3000003`，`firstInstallTime` 不变、数据保留；未走 adb 回退、未卸载。更新页显示当前 `仙灵  alpha 3`，检查更新为「已是最新版本」。
- ✅ **PC 首启**：真实安装目录启动，13 步向导完成（DeepSeek `deepseek-chat`、API Key 留空走 Pi 凭据）；`fairy.log` 的 `Approval gate connected…`/`Web dashboard listening…`/`Fairy AI ready`，8080 监听、托盘气泡回退（UDA 不可用）。证据 `fairy-after-wizard.log`、`config-final.json`。
- ✅ **配对与持久化入口**：手机设备名 `HUAWEI-ANG-AN00`，手动添加 `192.168.3.65:9877`（当日 WLAN IP 变为 .65）→ 选中 `FairyAI-PC` → 6 位码 → 手机「已配对」，PC 日志 `Pairing verification: True`。
- ✅ **摘要与真实待审批**：PC 三开关启用后（见偏差），手机「电脑任务摘要」检查成功；真实 DeepSeek 调用 `clipboard_copy`：
  - **允许**：手机点「允许」→ 剪贴板变为 `PHONE-ACCEPT-ALLOW-20270102A`、PC `Copied 28 characters`、最终回复确认、审计 `allowed/用户已批准/user`（`DurationMs=123514`）。首轮主请求曾遇一次网络错误，重试成功。
  - **拒绝（真实点击）**：第二轮手机点「拒绝」→ 审计 `user-denied/用户拒绝/user`（`DurationMs=32424`，非超时）、剪贴板保持基线、PC `未执行：用户拒绝`、最终回复说明未写入。此前模型多次未调用工具却虚构结果（“写入成功”等），显式要求“必须实际调用”后以日志/审计为准。
- ✅ **笔记同步**：手机→PC（`PHONE-ACCEPT-NOTE-20270102A` 同步进 PC `notes.json`）、PC→手机（`create_note` 的 `PC-ACCEPT-NOTE-20270102A`，手机“接收 1 条”）、删除墓碑（手机删除并同步后 PC `IsDeleted=true`，PC `search_notes` 实际调用返回 `No notes found.`）均通过；手机端两条笔记均可见。
- ✅ **撤销**：控制中心 API（会话令牌来自「Agent 控制中心」访问窗口）返回“已撤销 HUAWEI-ANG-AN00 的令牌，它需要重新配对”；设备数 1→0；手机任务页显示“令牌已失效，需要重新配对”且刷新仍失败；PC 日志 `Desk/Summary request rejected (unpaired)`。
- ✅ **改名**：手机 `HUAWEI-ANG-AN00→HUAWEI-ANG-RENAMED` 保存后提示“旧配对令牌已清除，请重新配对”；**但 PC 仍保留旧名 `HUAWEI-ANG-AN00` 的令牌并列为已配对**（`pairedDeviceCount=1`，`paired-tokens.json` 仅含旧名键）——§1.7.1 第 2 条缺口复现。
- ✅ **失败路径**：错码 →“配对码不正确，或电脑已重新生成配对码。”；`RATE-TEST` 连续 5 次错码后第 6 次 →“配对失败次数过多，请 10 分钟后再试。”（PC `Pair rate limited`）；关闭局域网服务 → 9877 停止、手机“连接电脑超时：请确认手机和电脑在同一个 Wi-Fi，并核对电脑 IP 与端口（默认 9877）。”；重新生成码 → 9877 恢复并最终重配成功（PC 设备列表仅 `HUAWEI-ANG-AN00`）。
- ⚠️ **未测**：应用/整机重启后不重配直接读取、多台手机、防火墙拦截、错误端口、无配对码（no_code）、Android 自动下载/系统安装器更新（需 alpha.4）、Shizuku/通知专项/性能；本轮仅一台真机。
- ⚠️ **操作偏差**：华为「多屏协同」窗口一度占据前台并拦截脚本鼠标输入（后由用户关闭）；PC 控制中心的**三只复选框/“撤销”按钮没有在网页上实际点选**——三个开关用写入 `config.json` 同一组 `Sync` 字段的方式启用（运行时每次现读，等价），撤销用同一控制中心 API + 访问窗口会话令牌执行；配对窗口「已配对设备」在配对成功后仍显示“暂无已配对设备”（不自动刷新，需重开窗口）。详细记录见 `summary.md` §3。
- ⚠️ **本轮新发现 bug（main 已修，未随 alpha.3 发布）**：审批 5 分钟超时被 `PendingQueueApprover.AskAsync` 捕获取消并返回 `false`，`ApprovalGate` 因此误记为 `user-denied/用户拒绝`（应为 `timeout/审批超时，按失败关闭拒绝`）；第一次“拒绝”轮即 `DurationMs=300220` 的超时自动拒绝，手机并未点到拒绝。**修复（2027-01-02，main）**：`ApprovalGate.AskUserAsync` 在审批器返回 `false` 时先按调用方取消→`cancelled`、审批超时→`timeout` 归因，否则才记 `user-denied`；`PC/Tests/Permissions` 新增“审批器吞掉超时/调用方取消”两条用例，**31 项通过**；审批相关 7 个套件（Permissions、AgentControl、HomeAssistant、ToolCalling、Dashboard、FairyCode、Startup）全部通过。**alpha.3 发布包仍是旧行为**，需由下一版（alpha.4）带入并复验。

**2027-01-01 发布后自查（安全项，仍未解决）**：alpha.3 的配对限流可被换名绕过（main 已修、未发布）、局域网明文且无服务端认证、配对码无有效期、重新生成码/改名不撤销旧令牌；2027-01-02 的真机功能验收只在可信家庭局域网短时开启，**用完已点「关闭局域网服务」**（`EnableLan=false`，9877 不监听）。**真机功能通过 ≠ 配对安全验收**，正式版前仍须完成 §1.7.1。

**验收标准（全部满足才能把配对标为"已发布"）：**
1. 用修复后的 PC 构建与 Android 构建，在**真实手机 + 真实 Windows 11** 上：生成配对码 → 手机
   发现/手动添加 → 配对成功；重启电脑与手机后配对仍有效。
2. 配对后 PC 控制中心打开三个开关，手机打开「电脑任务摘要」「笔记同步」：手机看到任务摘要、
   能回答一个真实待审批（PC 的待处理项同步消失）、笔记双向同步。
3. 失败路径有可操作提示：无配对码、错码、连续 5 次限流、电脑未启动局域网服务、防火墙拦截、
   IP/端口错误、手机改名后旧令牌失效。
4. 多台手机使用不同设备名可各自配对；同一设备名重新配对使旧令牌失效；控制中心撤销后手机立即 403。
5. 关闭局域网服务后 phone 不可达；再次生成配对码可恢复；Windows 防火墙放行步骤写进指南。
6. 证据：真机截图/录屏、PC `fairy.log` 的配对/请求日志、`LanPairing` 输出、发布说明与指南更新。
7. 明确区分两套配对：托盘「设备互联配对」6 位码（Android 用）；控制中心「配对设备组」10 分钟
   一次性邀请码（设备组/WebRTC，Android 未接入）。指南与产品站已按此修正。

### 1.2 账号与同步

| 项 | 现状 | 验收标准 |
|---|---|---|
| 同步数据桥 | ⬜ `WriteLocal` 无生产调用方 | 聊天记录、设置、主题、笔记中的约定范围真正写入保险库并能跨设备还原；有逐会话排除 |
| 同步入口 | ⬜ 无保险库/存储/同步 UI/API | 控制中心可完成：创建/解锁保险库、连接本地目录/WebDAV、打开/关闭自动同步、立即同步、查看结果 |
| 跨设备加入 | ⬜ 新设备无法导入 `vault.header.json` | 新设备用同一账号 + 保险库密码/恢复密钥加入并读出已有记录 |
| 真实 WebDAV | ⬜ 仅本地严格 loopback；真实账号登录+上传 1 条通过过，后续网络不稳定 | Nextcloud 或 NAS 真机完成上传/下载/冲突/离线恢复 |
| 冲突与确认 | 🟡 保留双方；无解决界面/二次确认 | 冲突双方可见并可选择；清缓存/删远端需二次确认 |
| 凭据存储 | 🟡 仅进程内存 | 外部存储凭据进系统安全凭据库；连接存储校验邮箱验证 |
| 决策 | 用户选择"保持实验、不阻断 alpha.2" | 正式版前二选一：补齐并通过验收，或从正式版范围明确砍掉并停止宣传 |

### 1.3 邮箱闭环

- ⬜ 密码重置邮件真实送达；限流/防滥用；更广邮箱覆盖；Supabase Redirect URLs 控制台复核；
  中国大陆网络稳定性与登录超时恢复。验收：真实邮箱逐项走通并保留脱敏证据。

### 1.4 三端真实环境验收

- **Android 真机**（🟡 部分通过，2027-01-02）：HUAWEI ANG-AN00 / Android 12 上完成系统安装器升级 alpha.2→alpha.3、启动/更新页、配对、任务摘要、真实待审批允许/拒绝（各一次）、笔记双向同步与墓碑、撤销/改名/错码/限流/服务关闭（见 §1.1）。**未做**：整机/应用重启后配对保持、多台手机、Android 自动下载与系统安装器更新（需 alpha.4）、Shizuku（该机无 Shizuku）、通知专项、语音/视觉、性能（帧时间/内存）。
- **Linux 真机**（⬜）：Ubuntu 22.04/24.04、Debian 12 启动；中文字体、输入法、Wayland/X11、TLS；
  安装器/托盘/自启动/账号/配对/屏幕操作/更新等尚未实现项按正式版范围裁决策略。
- **Windows 11 实体机**（🟡）：GitHub 托管 `windows-latest` runner 上 alpha.3 正式包干净安装/首启/启动/卸载
  **21/21 PASS**（2027-01-01，run `53144675849`，`.tmp/alpha3/clean-runner/`）。2027-01-02 在本机 Windows 11 实体机
  （火绒运行）完成真实安装的 alpha.3 **首次配置向导、启动 ready、真实模型对话/待审批、配对、笔记同步、撤销**（见 §1.1）；
  本机未重做 SmartScreen 首次下载提示、账号登录/同步、自动更新全链路、卸载与托盘图标不可见排查。
- **真实能力**（⬜）：真实桌面屏幕操作 E2E；Home Assistant 真实实例；Windows-MCP 真实服务器
  （安装包内置隔离 Python 3.14 若启用）；真实 VirtualBox Sandbox E 与客体越权测试；动态壁纸真实
  播放/多显示器/低性能降档；Live2D/MMD 实际渲染；两台真机 WebRTC/LocalSend 传输。
- **Android 文件互传**（⬜）：若正式版保留该能力，实现发送入口 + 接收服务并真机验收；否则保持
  官网/指南"尚未接出"的表述，且不列为正式能力。

### 1.5 自动更新：已随 `仙灵  alpha 3` 发布（2027-01-01），真实链路与真机验收未完成

**验收标准（全部满足才能把“自动更新”标为“已验收可用”；当前发布的是功能已启用但真实链路未验收的 alpha 3）：**

| 项 | 现状 | 验收标准 |
| --- | --- | --- |
| 清单与下载安全 | 🟡 源码 + 离线测试；真实清单检查、小文件公网下载与 121 MB Windows 安装包真实下载均通过；Android APK 真实下载未完成 | 清单 ECDSA P-256 验签、防回滚、90 天有效期；仅 HTTPS、手动重定向 ≤5 且逐跳公网校验、无凭据；PC 512 MB / Android 300 MB 上限；流式 SHA-256；哈希不符丢弃；安装前重算哈希；未校验文件绝不运行 |
| 本版之后的 Windows 自动更新全链路 | ⬜ 未验收（alpha.2 只提示、不会自动下载，故不存在 alpha.2 → alpha.3 自动安装路径） | 已安装的本版客户端发现更高版本 → 真实下载 121 MB 级安装包 → 校验 → 退出时 `/VERYSILENT` 静默安装不重启 → 下次启动为新版；更新窗口「立即重启并安装」（`/SILENT` + 重启）同样通过 |
| 关闭自动更新与失败路径 | 🟡 单元测试 + 假安装器 smoke；真实网络失败未逐一实测 | 关闭后不自动下载、退出不安装，手动检查/下载/重启安装仍可用；断网、响应头超时、15 分钟总超时、哈希不符、清单过期/回滚、安装器失败、磁盘不可写均有可读提示与可复跑证据；不残留半成品、不循环弹窗 |
| 不静默运行未校验文件 | 🟡 单测 + 安装前重算哈希 | 下载被替换、哈希不符、安装前篡改时拒绝安装；Windows 只允许退出/显式重启时安装；Android 必须系统安装器由用户确认 |
| Android 真机 | 🟡 部分：2027-01-02 经文件管理→华为系统安装器**手动覆盖升级** alpha.2→alpha.3 通过（系统要求锁屏密码，由用户输入；版本/数据正确；风险提示为“应用备案状态未知/未经检测”）；**alpha.3→alpha.4 自动下载与系统安装器更新未测（需下一版）** | 真实下载 APK、系统安装器确认、允许安装未知应用、升级后版本正确、无安装器/失败提示；无静默安装；APK 仍由发布密钥签名并由系统安装器核验 |
| Linux 真机 | ⬜ 已发布、未真机验收 | 真实网络/TLS 检查、下载 tar.gz 暂存与 SHA-256 校验、就绪提示路径、退出后手动解压替换；**不自动安装/不解压/不覆盖/不运行归档** |
| 签名边界与文档口径 | 🟡 已写入站点/文档 | 清单签名 ≠ 安装包/APK 代码签名；Windows 安装包仍未签名（SignPath 未获批）；页面/发布说明保持“alpha 3 已启用自动更新、真实全链路/Android 自动更新真机/Linux 真机未验收；手机-PC 配对功能已于 2027-01-02 真机验收但安全未验收”，不把单测通过写成自动更新已验收可用 |

**验证证据（截至 2027-01-01）**：PC `SignedUpdates` 118 项、`Startup` 19 项（更新接线）、Linux 套件 121 项、
Android `SignedUpdates` 124 项、更新助手假安装器 smoke 17 项、真实清单联网检查（alpha.3=current；alpha.2/alpha.1
=available 并通知 alpha.3）、真实小文件公网 HTTPS 下载 + 哈希一致、真实从 GitHub 下载 Windows 安装包
121,432,007 B 且 SHA-256 一致；Android Release 签名构建成功（`RELEASE_BUILD_EXIT=0`，24 警告/0 错误，9:10；
APK 62,719,903 B / SHA-256 `e241b86a…4f1fbfe`，`versionName=仙灵  alpha 3` / `versionCode=3000003`；
`apksigner` v2+v3 通过，发布证书 CN=ProjectARK；含 `updates.json` 与 FileProvider 清单）；三端包与清单
sequence 6 哈希一致；真实更新助手 + 真实安装器对真实暂存的安装包 exit 0（`.tmp/alpha3/helper-install.log`）；
干净 Windows runner 安装验收 21/21（run `53144675849`，`.tmp/alpha3/clean-runner/`）；详见 `PC/docs/auto-update.md`
与 `site/docs/updates.html#maintainers`。
**仍未验收**：本版之后的真实自动更新全链路（已安装 alpha.3 → 更高版本 → 下载 → 退出静默安装 → 重启）、
Android 自动下载/系统安装器更新（alpha.3→alpha.4；2027-01-02 只验证了文件管理→系统安装器的手动覆盖升级）、
Linux 真机。**手机-PC 配对功能已于 2027-01-02 真机验收**（见 §1.1；安全未验收，§1.7.1）。

### 1.6 代码签名、注销与发布合规

- **SignPath**（⬜，当前按用户决定不做）：申请/获批、签名 workflow、签出安装包、SmartScreen 与
  杀毒软件验证；政策页与实际一致。
- **账号自助注销**（⬜，当前按用户决定不做）：正式版前要么实现，要么确认"邮件人工处理"可作为
  正式版边界并在隐私说明/发布说明保留。
- **许可证**（⬜）：`Linux/THIRD-PARTY-NOTICES.md` 缺失；PiAgent 传递依赖声明待导出；逐组件
  LICENSE/NOTICE/字体/图标/模型权重/服务条款复核；Live2D/MMD 与 OpenClaude 许可按实际决定。
- **版本/构建**（🟡）：三端 alpha.3 已统一显示名 `仙灵  alpha 3` / 内部号 `3.0.0-alpha.3`；
  alpha.3 已消除 `InformationalVersion` 追加 `+<HEAD>` 的问题（`IncludeSourceRevisionInInformationalVersion=false`）；
  正式版仍需去掉 alpha 与测试代号（`V3.0.0` 已退役）。
- **卸载残留**（🟡）：alpha.3 干净 runner 静默卸载后保留 5 个运行时文件：`audit_log.jsonl`、`chat_history.db`、
  `config.json`、`fairy.log`、`shortcuts.json`（`.tmp/alpha3/clean-runner/uninstall.json`）；已披露；正式版前
  决定是否提供清理选项。
- **独立安全审查与发布阻断清零**（⬜）：高风险自动误放零；关键回归零；所有宣称功能有安装、升级、
  正常、失败降级、卸载与数据处理证据。

## 1.7 2027-01-01 发布后自查：安全与许可证（新增阻断）

> 触发：alpha 3 发布后对自动更新、局域网配对与三端发布包做独立只读自查。完整报告（含复现思路/证据）在 `.tmp/alpha3/security-update.md`、`.tmp/alpha3/security-pairing.md`、`.tmp/alpha3/license-inventory.md`；以下只列结论与必须处理的项。**这些不是验收通过；alpha 3 已发布包仍包含未修项。**

### 1.7.1 配对安全（P0；正式版阻断）

- **已修（main，未发布）**：配对限流原先按请求头 `X-From-Device` 计数，换名即可重置配额；`/pair` 与 `/sync/config` 各用独立计数且非原子、无源地址/全局上限，6 位码可被无限尝试。现改为按 TCP 来源地址限流（5 次/10 分钟）+ 全局上限（30 次/10 分钟），两端点共享计数、加锁、过期清理；`LanPairing` 52 → **59 项**通过（`.tmp/alpha3/full-suite-after-audit.log`）。**alpha.3 的 PC 安装包/Android APK 仍含旧限流**，需下一版发布才生效。
- **未修，正式版前必须处理**：
  1. 局域网配对/同步仍是**明文 HTTP + 无服务端身份认证**（Android 全局 `usesCleartextTraffic=true`）；同网段嗅探/ARP 中间人/伪造发现可截获配对码、令牌、审批与笔记。`privacy.html` 已承认“局域网 HTTP，不是端到端加密”，但 `v2.0-checklist.md` 的“链路认证并加密”已改回未勾选；正式版前需 TLS + 证书指纹固定或 PAKE + AEAD，并收窄 Android 明文范围。
  2. 6 位配对码**无有效期**、成功配对后不轮换；“生成新配对码”不撤销旧令牌，手机改名只清本地、PC 上旧名令牌仍有效（控制中心可逐台撤销）。需加 TTL/一次性或成功即失效策略、重新生成码时的旧令牌处置（撤销全部或明确提示）、改名联动撤销。
  3. Android `同步配置` 信任未认证响应并用其改写 `LLM/TTS BaseUrl`（保留 API key），配合明文/伪造电脑可把后续 key/提示词导向攻击者；需绑定已配对令牌/服务器身份校验后再应用。
  4. `/send` 文件名（保留名、尾点）、无总量/磁盘上限、慢连接/并发 DoS、NAT 开启时 `0.0.0.0:9877` 经 ngrok 暴露公网等 P1 项；详见配对报告。
- **真机验收口径**：2027-01-02 的真机功能验收只在**可信家庭局域网、短时间开启**下做；测试完点「关闭局域网服务」，不要做端口转发/公网暴露，不在公共 Wi-Fi 下配对。真机通过 ≠ 配对安全验收；正式版前还要按上表修复并复验。

### 1.7.2 自动更新安全（未发现 Critical/High；有 Medium/Low 待处理）

- **无远程可利用的 Critical/High**：清单签名信任锚、覆盖范围、规范化 JSON、HTTPS 逐跳校验、流式 SHA-256、原子改名、安装器参数引用、Android FileProvider、Linux 只暂存不安装均成立；`sequence 6` 清单与三端产物哈希一致、站点离线验签通过。
- **待处理**：① 更新助手脚本与暂存安装包在 `%LOCALAPPDATA%\FairyAI\Updates` 用户可写目录，`TryStartInstall` 复算哈希后到助手安装之间不再校验（TOCTOU；应用以管理员运行条件性 High）；② `updates-state.json` 可被删除/重置，旧签名清单在有效期内可重放；③ Android alpha.3 点安装前不复算（**已在 main 源码补 `VerifyReadyAsync` + `DiscardReady`，Android 测试 124 → 127，未发布**）；④ 静默安装会联网下载并执行未固定哈希的 .NET 10 / WebView2 安装包；⑤ `.part` 残留、安装失败无回滚、时钟回拨等 Low/Info。详见 `.tmp/alpha3/security-update.md`。

### 1.7.3 第三方许可证与声明（P0；正式版阻断）

- **Linux**：tar 内没有任何 `LICENSE`/`THIRD-PARTY-NOTICES.md`/许可文本；随包 Avalonia 11.2.3、SkiaSharp 2.88.9、HarfBuzzSharp 7.3.0.3、Inter 字体（OFL-1.1）、Tmds.DBus.Protocol、MicroCom.Runtime、System.IO.Pipelines、.NET 8.0.31 自包含运行时全部未声明；需新建 `Linux/THIRD-PARTY-NOTICES.md` + `LICENSES/` 并打进归档（本地 NuGet 缓存已有全部文本，见报告 §4.1）。
- **Windows**：安装目录无根 `LICENSE` 与 `PC/THIRD-PARTY-NOTICES.md`；**实际安装 voidtools 专有的 `Everything\Everything.exe`（5.1 MB），而通知写“NOT distributed … No part of Everything's binary is bundled”**；代码并不使用随包 exe（`EverythingService.cs` 硬编码 `D:\Dev\Everything\SDK\es.exe`）；通知称随包的 `uda_ffi.dll` 实际未安装（因此通知通道回退托盘气泡）；PiAgent 传递依赖未导出（vendor 为 highlight.js 11.9.0 BSD-3-Clause、marked 18.0.5 MIT）；Windows 包还携带约 70 MB 跨平台 `runtimes/`（ONNX AAR/xcframework、Linux/macOS 原生库）；安装器联网安装 .NET 10 Desktop Runtime/WebView2 未披露。
- **Android**：APK 无项目级声明；现有 `Android/THIRD-PARTY-NOTICES.md` 含 APK 中不存在的组件（Markdig/Markdig.Wpf、WebView2、SQLitePCLRaw、Everything、Live2D 等），而 MAUI 10.0.20、AndroidX/Kotlin/Material/Glide/Gson/Tink、Shizuku 13.1.5、ONNX Runtime、.NET 10 Android 运行时、OpenSans、bge 模型未完整声明。
- **需用户/法务决定**（报告 §5）：Everything 去留（建议移除）、UDA 是否随包、PiAgent 传递依赖与稳定版是否随包、Live2D/MMD 与 OpenClaude 口径、字体/图标/模型权属、.NET/WebView2 在线安装披露。**上述未处理前不能发稳定版**；alpha.3 已发布事实不变，但发布说明/文档不得声称许可证已合规。

## 2. 建议顺序

0. **G-1（2027-01-01 发布后自查新增，正式版前优先）**：配对安全加固（限流已修待发布；TLS/PAKE、配对码 TTL、令牌撤销/改名联动、Android 同步配置信任）与许可证合规（Everything 处置、UDA 一致、Linux/Windows/Android 通知、PiAgent 传递依赖、跨平台 runtimes），审批超时误标 `user-denied` 已于 main 修复（`ApprovalGate` 先按调用方取消/审批超时归因，`Permissions` 31 项通过）但**未随 alpha.3 发布** → 构建下一版（alpha.4）带入并复验。**2027-01-02 已在可信局域网完成 alpha.3 真机功能验收**（`.tmp/alpha3/phone-acceptance/20270102-1223/summary.md`，§1.1），但它不能替代本项。
1. **G0**：构建含配对修复与自动更新的本地 PC + Android 包，真实手机 + Windows 11 完成 §1.1 验收。
   2027-01-01：`仙灵  alpha 3`（内部 `3.0.0-alpha.3`）已构建并发布；干净 Windows runner 安装验收 21/21 PASS
   （`.tmp/alpha3/clean-runner/`）；自动更新真实全链路验收按 §1.5 在本版之后补做（alpha.2 只提示，无法作为自动更新起点）。
   2027-01-02：**alpha.3 真机功能验收通过**（系统安装器升级、首启、配对、摘要、真实待审批允许/真实点击拒绝、笔记双向与墓碑、撤销、改名、错码/限流/服务关闭；记录 `summary.md`）；未测项与安全加固见 §1.1/§1.7.1。
2. **G1**：决定同步与 Android 文件互传的范围（补齐或砍掉）；同步补齐时按 §1.2 逐项验收。
3. **G2**：邮箱剩余项（§1.3）与账号注销/签名政策决定。
4. **G3**：Android 真机、Linux 真机、Windows 11 实体机与真实能力验收（§1.4）。Android 真机与 Windows 11 实体机首启/配对/审批/笔记已于 2027-01-02 部分完成（§1.1/§1.4）；Linux、Shizuku/通知/语音/视觉/性能、自动更新全链路与其余真实能力未做。
5. **G4**：许可证/第三方声明、独立安全审查、卸载与文档收口。
6. **G5**：发布 `v3.0.0` 稳定版：更新清单、Release 资产、站点/文档、回滚说明与验收记录。

## 3. 非阻断但必须诚实标注（仍属"未完成"）

- Sandbox E：无管理界面、未接 App、未在真实 VirtualBox E2E、Linux 宿主未实现。
- 主题包：无导入/预览/回退 UI。
- 动态壁纸：控制中心无导入选择器、未真实播放。
- 审核模型：未接真实审核模型、自动放行未接审批链、无月度调度/网页检索。
- Android：帧率/内存未测；2027-01-02 已真机验证系统安装器手动升级 alpha.2→alpha.3、启动、更新页、配对/摘要/审批/笔记/撤销/改名/错码/限流/服务关闭（见 §1.1）；alpha 3 内置的自动下载 + 系统安装器更新**尚未真机验收**（需 alpha.4，见 §1.5）；Shizuku 未装、通知/语音/视觉/性能未测；Live2D/MMD 渲染未验证；声纹 12 维且不匹配放行（不可当安全边界）；RAG 跨端质量未核实。
- Linux：仅文本对话与设置；无安装器/托盘/自启动/账号/配对/LocalSend/HA/Fairy Code/屏幕操作/
  视觉/语音/本地模型；alpha 3 已随包携带 `updates.json` 并接通检查+下载暂存（不自动安装/不解压），
  Linux 真机未验收（见 §1.5）；无第三方声明。
- v2.0 路线（档位 Lite/Plus/Ultimate、Fairy Code Pro/Max/双引擎/子代理、Agent-Reach、人格
  Copilot、U 盘便携工作区、本地模型硬件基准、Live2D/MMD 兼容与许可、Linux 系统原型）未开始；
  网站 R2 中转明确不做。

## 4. 复跑入口

```
# PC 全量（含新增 LanPairing；DeskBench 为常驻 bench 不在内）
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1
# 仅配对相关
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1 -Only LanPairing,PairingLan,SummarySync,PairedDesk
# 自动更新相关（PC SignedUpdates / Startup、Linux 套件、文档索引）
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1 -Only SignedUpdates,Startup,Linux,Docs

# 站点自检（改 site/ 后必跑）
node site\check.mjs
```

真机验收：先按 [`real-device-acceptance-runbook.md`](real-device-acceptance-runbook.md) 执行并留存证据，再回写本文件与 `site/DEPLOYMENT.md`。

真机/真实环境验收结果必须写回本文件与 `site/DEPLOYMENT.md`，不靠"服务层通过"代替。
