# 仙灵（FairyAI）产品真相

这份文件只写能验证的事实，不写愿景。设计改版（DESIGN.md）只能在这里陈述的能力范围内表达。

## 是什么

一个本地优先的个人 AI：一个人在自己的电脑和手机上用。两端在同一个仓库里：

| 端 | 目录 | 技术 | 形态 |
|---|---|---|---|
| Windows 桌面端 | `PC/` | .NET WPF | 桌面药丸（点开或收到内容时自动长成对话面板，可下拉全屏、上拉隐藏；待审批直接显示在面板里） + 若干独立窗口（控制中心、剪贴板、设备配对、模型库、Fairy Code、设置） |
| Android 手机端 | `Android/` | .NET MAUI（net10.0-android，minSdk 24） | 单 Activity + 底部标签（对话 / 看板 / 任务 / 设置；设备连接、笔记从「看板」进入）+ 首次启动向导 |

两端靠「配对 + 局域网」协作：电脑下发 6 位配对码与每设备令牌（配对码不是一次性的，重新生成新配对码后旧码才失效），之后手机可以读任务摘要、回复待审批、与电脑互相同步笔记。手机本机屏幕操作（Shizuku：点击 / 滑动 / 输入 / 读屏 / 截屏）已接入代码但默认关闭，每一项能力都要单独授权、每一次操作都要先确认，尚未在真机验收，无障碍自动操作未实现，不宣称手机能自主操作其他 App。主对话内置工具调用统一经过 `ApprovalGate` 与 `OperationAudit`；凡是涉及屏幕、外部设备、文件传输的动作也过同一个审批闸门，拒绝时不发送任何请求。

鸿蒙端不在这个仓库里。

## 谁在用

一个人，在自己的手机上问东西、在自己的电脑上让它干活。使用场景是**深夜、床头、办公室显示器前**这三种光线下反复切换；不是给会议室投影用的。

## 主要动作（按重要性）

1. 问一句话，拿到回答（流式），能听（TTS）、能看（Markdown 渲染）。
2. 让它替自己在电脑上做事，并逐次审批（风险动作必须显式点「允许」）。
3. 配对一台新设备（6 位配对码 + 每设备令牌；配对码不是一次性的，重新生成后旧码才失效）。
4. 管自己的东西：笔记同步、任务列表、剪贴板历史。
5. 换外观（主题、字体缩放、玻璃开关）。
6. 从聊天派发 Fairy Code 编码任务；运行中继续输入时先选「派给 Fairy Code」还是「开始新对话」；任务结束把改动文件与摘要作为一块带回当前聊天，接着问。

## 硬约束（设计不能违反）

- **凭据只写不读**：任何 UI 都不能回显 API Key / 令牌明文，只能显示「已设置 / 未设置」。
- **没有能力就不许暗示有能力**：未启用的功能必须显式标注，不能画一个假的开关。
- **空状态必须自我解释**：空列表要说明为什么空、下一步做什么，不能只有一个「暂无数据」。
- **错误信息带 provider 自己的话，但绝不回显请求内容**。
- **静默的数据丢失比显眼报错更糟**：同步失败要看得见。
- 中国大陆网络可达性优先：不假设任何境外服务可用。
- 手机上单手可达：主要动作集中在拇指区，触摸目标 ≥48dp。
- 深色不是浅色的简单反相：它是一条独立的设计路径（用户夜里用得多）。

## 当前状态（改版前的基线）

- 主题：四套运行时切换（墨黑 / 素白 / 青 / 翠），深色玻璃 + 天蓝强调为主。
- 主题令牌层已经存在且两端同构：
  - 手机端 `Android/Resources/Styles/Semantic.xaml`（语义别名）+ `Themes/Theme*.xaml`（角色值）+ `Styles.xaml`（控件样式）。
  - 桌面端 `PC/Services/Theme/ThemeCatalog.cs`（palette）+ `ThemeManager.cs`（运行时建字典）+ `PC/Themes/Controls.xaml`（控件基线）。
- 因此**换皮不需要改页面结构**，只需要换角色值 + 控件层样式。

## 不在这份文件里

- 发布中心：产品站已有 `/release/` 静态发布中心页（同一 Pages 项目，不是独立 Worker/域名），下载区、顶栏与页脚都链接到它；安装包仍托管在 GitHub Releases。`www.projectark-fairy.de5.net` 已由用户补上 CNAME，实测 200。
- 文档中心与独立登录页：`/docs/` 提供使用指南、隐私说明、账号与同步、更新与签名、平台支持五篇中文文档；`/login/` 独立承载登录/注册/验证/重置/退出，首页不再内嵌表单。隐私说明按实际实现核查（`.tmp/privacy-audit.md`）后写入，含主对话内置工具统一接入审批门与审计、账号注销人工流程、同步 UI 未接出、Android 无 WebRTC/WebDAV、`fairy.log` 与数据保留边界；详见 `site/DEPLOYMENT.md`。
- 代码签名政策与使用指南：首页、发布中心与更新文档公布 `Code signing policy`（SignPath Foundation 固定署名、Authors / Reviewers / Approvers 均为 `@projectfangzhou` 的单维护者事实、隐私链接），并如实写明 Windows 安装包尚未签名、签名尚未生效；`/docs/guide.html` 覆盖选平台、下载核对、安装、模型配置、审批门、账号同步、更新与故障排查。首页、发布中心、文档中心与使用指南均提供 GitHub 仓库首页入口。
- Sandbox E：只有服务对象、宿主探测与离线测试；App/看板/控制中心没有接线，用户没有管理界面，也没有在 VirtualBox 上端到端跑过；Linux 宿主未实现。
- 账号与云同步（2026-12-27 审计后口径）：Supabase Auth 公共项目已上线（网站 `/login/` 与 Windows 桌面端「控制中心 → 账号与同步」共用同一邮箱身份；publishable key 是公开值）。真实邮箱已走通注册 → 验证 → 回跳 → 登录，生产 SMTP 与 QQ／163／Outlook 送达已测（找回密码未确认）。**端到端加密同步仍为实验且不可用**：`WriteLocal` 无生产调用方（聊天/设置/主题不进入同步）、无保险库/存储/同步 UI 或 API、`SyncWanted` 不持久化且无赋值、无自动同步、新设备无法导入保险库头、记录元数据明文；WebDAV 中间集合 MKCOL、失败摘要与 `Ok=false` 本轮已修，真实 Nextcloud/NAS 未测。Android 端是配对伴侣端，不单独登录网页账号；账号删除当前需邮件人工处理（本批明确不做自助注销）。
- 2027-01-01 发布 **`仙灵  alpha 3`（内部更新号 `3.0.0-alpha.3`，旧 `V3.0.0` 为测试代号）**：三端包重建，对外显示名统一为“仙灵  alpha 3”（两个空格），清单/包名/比较保留 SemVer；Windows `FairyAI_Setup_3.0.0-alpha.3.exe` 121,432,007 B / SHA-256 `38a7a925609b3b9b9d555d83a3689a131864ebe0b690c85f931eeef0c3543bdb`（`NotSigned`）；Android `FairyAI-Android-3.0.0-alpha.3.apk` 62,719,903 B / SHA-256 `e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe`（`versionName=仙灵  alpha 3`、`versionCode=3000003`，发布密钥签名，`apksigner` v2+v3，CN=ProjectARK）；Linux `FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz` 40,604,649 B / SHA-256 `0d427690135fad0f07753501269321bfd4c34d63dc8271294303ff37bd12724c`（217 文件，含 `updates.json`）。清单 sequence 6（2026-12-31 签发，2027-03-31 到期 UTC）。**自动更新已随本版发布**：PC 默认自动下载到 `%LOCALAPPDATA%\FairyAI\Updates\` 并做 SHA-256 校验（HTTPS、手动跟随重定向最多 5 跳逐跳校验、512 MB 上限、60 秒响应头/15 分钟总超时）；退出仙灵时静默安装（`/VERYSILENT`，不重启、下次启动即新版）或更新窗口「立即重启并安装」（`/SILENT` + 重启），不会在运行中安装，关闭自动更新后退出不装、仍可手动检查/下载/重启安装。Android APK 内置 `updates.json`，前台每 6 小时检查并默认自动下载 APK（300 MB 上限），校验后经 FileProvider 调系统安装器由用户确认（无静默安装；Android 8+ 需允许未知来源）。Linux 随包 `updates.json`，检查 + 自动下载 tar.gz 暂存，不自动安装/解压。**手机-PC 配对修复已包含在本版**：PC 按 `EnableLan` 监听局域网、配对窗口生成配对码同时开启服务，Android 允许局域网明文；`LanPairing` 52 项通过。测试：PC `SignedUpdates` 118、`Startup` 19、Linux 121、Android 124、假安装器 smoke 17；Android Release 签名构建成功（`RELEASE_BUILD_EXIT=0`，24 警告/0 错误，9:10，APK `versionName=仙灵  alpha 3`）；三端哈希与清单一致；站点自检通过；真实清单联网检查、公网小文件下载与 121 MB Windows 安装包真实下载通过；干净 Windows runner 安装验收 21/21 PASS（run 53144675849，`.tmp/alpha3/clean-runner/`）。**未验收**：本版之后的真实自动更新全链路（alpha.2 只提示、不会自动下载，不存在“alpha.2 → alpha.3 自动安装”路径）、Android 真机安装器/未知来源/真实 APK 下载、Linux 真机、手机-PC 真机配对；Windows 安装包仍未签名，清单签名 ≠ 代码签名。
- 2027-01-01 发布后自查（**未随 alpha.3 发布**）：配对限流可换 `X-From-Device` 绕过（main 已改按来源地址 + 全局限流，`LanPairing` 59 项）、局域网明文无服务端认证、配对码无 TTL、重新生成码/改名不撤销旧令牌；Android 安装前复算已在 main 补上（`SignedUpdates` 127 项）；自动更新仍有助手/安装包 TOCTOU、回滚状态可重置、静默安装联网下载未固定哈希等 Medium/Low；许可证方面 Linux tar 无任何声明、Windows 实际随包专有 `Everything.exe` 与声明矛盾且缺根 LICENSE/通知、Android 无项目级声明且现有通知含不存在组件、PiAgent 传递依赖未导出。均为正式版阻断，详见 `docs/checklists/formal-release-plan.md` §1.7 与 `.tmp/alpha3/security-pairing.md`、`security-update.md`、`license-inventory.md`。
- 2027-01-02 真机验收（alpha.3，HUAWEI ANG-AN00 / Android 12 + Windows 11）：通过华为系统安装器从 alpha.2 覆盖升级到 `仙灵  alpha 3`（锁屏密码由用户输入，版本/数据正确）；完成 PC 13 步首启（DeepSeek/deepseek-chat，key 走 Pi 凭据）、手动添加 `192.168.3.65:9877` 配对、任务摘要、真实 DeepSeek `clipboard_copy` 待审批（手机点允许；另做一次真实手机点拒绝）、笔记双向同步与删除墓碑（`search_notes` 实际调用确认）、撤销（PC 日志 `unpaired`、手机“令牌已失效，需要重新配对”）、改名、错码、`RATE-TEST` 第 6 次限流、关闭局域网服务后超时提示与重新生成码恢复；**改名只清手机本地、PC 仍保留旧名令牌**已复现。未测：整机/应用重启后配对保持、多台手机、防火墙、错误端口、无码、Android 自动下载/系统安装器更新（需 alpha.4）、Shizuku/通知/语音/视觉/性能。新发现：审批 5 分钟超时被 `PendingQueueApprover` 吞掉取消并返回 false，审计误记为 `user-denied/用户拒绝`（**main 已修**：`ApprovalGate` 先按调用方取消/审批超时归因，`Permissions` 31 项通过；**未随 alpha.3 发布**）。控制中心三开关未在网页点选，用等价配置写入；撤销用同一 API + 会话令牌执行。证据 `.tmp/alpha3/phone-acceptance/20270102-1223/summary.md`。
- 2026-12-27 发布验收：`v3.0.0-alpha.2` 三平台包重建；GitHub 托管干净 Windows Server 2025 runner 上正式包静默安装/启动/卸载通过（21/21，首启向导正常；注入测试配置后 Web 看板、审批门、托盘 ready；卸载保留 5 个运行时文件）；真实 DeepSeek `deepseek-chat` 在安装后的 alpha.2 验证构建上通过 `clipboard_copy` 允许/拒绝/审计（两次运行均 22/22；DLL 哈希与干净机正式包一致，`.tmp/real-approval/REPORT.md`）；`SignedUpdateService` 联网验证 alpha.2 为 current、alpha.1 得到 available 并提示升级；证据 `site/DEPLOYMENT.md`。仍未签名、仍未获 SignPath 批准。
- 工具审批现状：主对话内置工具调用统一经过 `ApprovalGate` 与 `OperationAudit`（`ToolRegistry` 对非自门控工具先授权后执行；`ToolRisk` 是代码级封闭名单：低风险工具按规则放行并仍写入审计，风险类别需用户批准，未分类的新工具默认按未知风险要求批准；没有可用审批界面、被拒绝、取消或超时不执行）。屏幕操作与 MCP 在各自入口内经过同一审批门；Fairy Code 工作区写入与命令仍需逐次批准；Home Assistant 等外部调用也走同一审批门。审批决策写入本机审计（默认 `%APPDATA%\FairyAI\audit`；不可写时回退到应用目录 `audit\`；两处都不可写时审批门无法记录决策，所有经审批门的工具调用（包括低风险工具）都会被拒绝执行，不会绕过审批）；工具名、参数与结果片段仍写入 `fairy.log`，不能说“全部调用内容都进审计”或“每次工具调用都需批准”。
