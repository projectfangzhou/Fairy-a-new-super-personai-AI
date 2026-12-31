# 正式版发布计划（截至 2026-12-31，基线 v3.0.0-alpha.2）

> 用途：把"alpha.2 已发布"与"正式版还需要什么"分开。`new-version-checklist.md`（59/39）和
> `v2.0-checklist.md`（51/73）记录需求条目；本文件只列**正式版阻断项**、**验收标准**与**顺序**。
>
> 状态：`✅ 已验收` / `🟡 源码与离线测试通过，未真机或未接入口` / `⬜ 未完成或未开始`。
> 单维护者项目，不给日历日期；每项完成以可复跑的证据为准。

## 0. 当前基线（不要重复宣称）

- `v3.0.0-alpha.2`（2026-12-27）三平台包已发布；Windows 正式包在 GitHub 托管 Windows Server 2025
  runner 上 21/21 通过（`Verify Windows Install`，证据 `site/DEPLOYMENT.md`）；真实模型 `clipboard_copy`
  允许/拒绝 22/22 ×2（`.tmp/real-approval/REPORT.md`）。
- 账号：注册 → 验证邮件 → 回跳 `/login/` → 登录已用真实邮箱走通；生产 SMTP 与 QQ／163／Outlook
  送达已测；找回密码、限流、更广邮箱未确认。
- 同步：**引擎/服务层可测，应用内不可用**（无 UI、无数据桥、`SyncWanted` 不持久化、无自动同步、
  新设备无法加入、真实 WebDAV 未验收）。
- 手机-PC 配对：**alpha.2 发布包不可用**（根因与源码修复见 §1.1）；修复尚未进入任何发布包，也
  没有真机验收。
- Android 文件互传：**Android 端 LocalSend 发送入口与接收服务未接出**，当前不能互传文件；官网
  与 README 原先的"收发文件"表述已在源码中修正，待随下一次站点部署生效。
- Android/Linux：Android 只有 API 34 模拟器上的图标/启动页/向导第 1 步；Linux 未真机启动。
- SignPath：未申请、未获批、未签名；账号自助注销：明确不做（人工邮件）。

## 1. 正式版阻断项（P0）

### 1.1 手机-PC 配对：先修复再真机验收

**2026-12-31 已完成的源码修复（待发布）：**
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

- **Android 真机**（⬜）：安装/首启向导全流程；对话/工具；配对、任务摘要、待审批、笔记同步；
  Shizuku 开关/逐项授权/每次确认（含拒绝与未授权）；通知；语音/视觉；性能（帧时间/内存）。
- **Linux 真机**（⬜）：Ubuntu 22.04/24.04、Debian 12 启动；中文字体、输入法、Wayland/X11、TLS；
  安装器/托盘/自启动/账号/配对/屏幕操作/更新等尚未实现项按正式版范围裁决策略。
- **Windows 11 实体机**（⬜）：正式包干净安装、SmartScreen/未知发布者提示、首启、账号、配对、
  更新、卸载；本机火绒环境放行步骤；托盘图标不可见需排查或明确说明。
- **真实能力**（⬜）：真实桌面屏幕操作 E2E；Home Assistant 真实实例；Windows-MCP 真实服务器
  （安装包内置隔离 Python 3.14 若启用）；真实 VirtualBox Sandbox E 与客体越权测试；动态壁纸真实
  播放/多显示器/低性能降档；Live2D/MMD 实际渲染；两台真机 WebRTC/LocalSend 传输。
- **Android 文件互传**（⬜）：若正式版保留该能力，实现发送入口 + 接收服务并真机验收；否则保持
  官网/指南"尚未接出"的表述，且不列为正式能力。

### 1.5 代码签名、注销与发布合规

- **SignPath**（⬜，当前按用户决定不做）：申请/获批、签名 workflow、签出安装包、SmartScreen 与
  杀毒软件验证；政策页与实际一致。
- **账号自助注销**（⬜，当前按用户决定不做）：正式版前要么实现，要么确认"邮件人工处理"可作为
  正式版边界并在隐私说明/发布说明保留。
- **许可证**（⬜）：`Linux/THIRD-PARTY-NOTICES.md` 缺失；PiAgent 传递依赖声明待导出；逐组件
  LICENSE/NOTICE/字体/图标/模型权重/服务条款复核；Live2D/MMD 与 OpenClaude 许可按实际决定。
- **版本/构建**（🟡）：三端 alpha.2 已统一；包内 `InformationalVersion` 带 `+1a2888d`（构建时
  HEAD）与 tag 不一致的问题在下次构建消除；正式版去掉 alpha。
- **卸载残留**（🟡）：保留 5 个运行时文件已披露；正式版前决定是否提供清理选项。
- **独立安全审查与发布阻断清零**（⬜）：高风险自动误放零；关键回归零；所有宣称功能有安装、升级、
  正常、失败降级、卸载与数据处理证据。

## 2. 建议顺序

1. **G0**：构建含配对修复的本地 PC + Android 包，真实手机 + Windows 11 完成 §1.1 验收；修复问题后
   再谈发布（建议版本 `v3.0.0-alpha.3`）。
2. **G1**：决定同步与 Android 文件互传的范围（补齐或砍掉）；同步补齐时按 §1.2 逐项验收。
3. **G2**：邮箱剩余项（§1.3）与账号注销/签名政策决定。
4. **G3**：Android 真机、Linux 真机、Windows 11 实体机与真实能力验收（§1.4）。
5. **G4**：许可证/第三方声明、独立安全审查、卸载与文档收口。
6. **G5**：发布 `v3.0.0` 稳定版：更新清单、Release 资产、站点/文档、回滚说明与验收记录。

## 3. 非阻断但必须诚实标注（仍属"未完成"）

- Sandbox E：无管理界面、未接 App、未在真实 VirtualBox E2E、Linux 宿主未实现。
- 主题包：无导入/预览/回退 UI。
- 动态壁纸：控制中心无导入选择器、未真实播放。
- 审核模型：未接真实审核模型、自动放行未接审批链、无月度调度/网页检索。
- Android：帧率/内存未测；`updates.json` 未内置（应用内不检查更新）；Live2D/MMD 渲染未验证；
  声纹 12 维且不匹配放行（不可当安全边界）；RAG 跨端质量未核实。
- Linux：仅文本对话与设置；无安装器/托盘/自启动/账号/配对/LocalSend/HA/Fairy Code/屏幕操作/
  视觉/语音/本地模型/更新；无第三方声明。
- v2.0 路线（档位 Lite/Plus/Ultimate、Fairy Code Pro/Max/双引擎/子代理、Agent-Reach、人格
  Copilot、U 盘便携工作区、本地模型硬件基准、Live2D/MMD 兼容与许可、Linux 系统原型）未开始；
  网站 R2 中转明确不做。

## 4. 复跑入口

```
# PC 全量（含新增 LanPairing；DeskBench 为常驻 bench 不在内）
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1
# 仅配对相关
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1 -Only LanPairing,PairingLan,SummarySync,PairedDesk

# 站点自检（改 site/ 后必跑）
node site\check.mjs
```

真机/真实环境验收结果必须写回本文件与 `site/DEPLOYMENT.md`，不靠"服务层通过"代替。
