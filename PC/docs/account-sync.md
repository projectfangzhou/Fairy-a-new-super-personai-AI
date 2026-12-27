# 账号与用户自有存储同步

这份文档说明账号系统、端到端加密保险库和跨设备同步**为什么这么做、验证到哪一步、哪些没做**。

## 一句话

账号只做一件事：证明"这是同一个人"。存储只做一件事：把用户的加密记录放进**用户自己的**网盘或目录。仙灵既不托管会话内容，也不持有能解开它们的那把钥匙。

## 代码在哪

| 文件 | 管什么 |
| --- | --- |
| `PC/Services/Account/AccountRules.cs` | 邮箱验证门禁与拒绝话术。唯一的判据，同步引擎在排队前问它。 |
| `PC/Services/Account/AccountSessionClient.cs` | 登录/注册/刷新/注销/重置/删号，以及把 HTTP 错误翻译成人话。 |
| `PC/Services/Account/AccountTransport.cs` | 传输层接口、`AccountSettings`（从 config.json 读项目地址与 publishable key）、https/回环判定。 |
| `PC/Services/Account/SupabaseAccountTransport.cs` | 真实的 Supabase Auth 请求（四种形状）。 |
| `PC/Services/Account/AccountPkce.cs` | PKCE（RFC 7636）与回跳解析。 |
| `PC/Services/Account/AccountTokenStore.cs` | 登录状态加密存盘（复用 `ApiKeyProtector`）。 |
| `PC/Services/Sync/SyncEngine.cs` | 记录封包/解包、索引、三态比较（本地改过/远端改过/都改过）。 |
| `PC/Services/Sync/StorageConnectors.cs` | 本地目录与 WebDAV 两个连接器，只碰 `fairyai/` 一个命名空间。 |
| `PC/Services/Sync/VaultSyncService.cs` | 本机加密缓存的读写、索引加密、导出、删远端、清缓存。 |
| `PC/Services/Dashboard/AccountControl.cs` | 把上面几样收成一个对象。**注意：控制中心目前只通过 `IAccountControl` 暴露账号状态与登录/退出/刷新；保险库、存储连接、同步、导出、清缓存与删远端方法只存在于具体类，未接 API/UI。** |

## 必须知道的三条硬规则

1. **邮箱没验证就不能同步。** 这不是界面上灰掉一个开关：`VaultSyncService.RunAsync` 先问 `_maySync()`，不成立时逐条返回"没有向你的存储发送任何内容"，一个字节都不发。**但当前 `SyncWanted` 全仓无赋值且不持久化，生产里即使已验证也不会同步；连接存储也没有单独校验验证状态（只有创建保险库和同步发送时校验）。**
2. **冲突不静默覆盖。** 三态比较的基准是索引里"上次同步成的版本"。本地改、远端没动 → 上传；本地没动、远端改 → 下载；两边都改 → 保留本地，把远端那份另存为 `*.conflict-remote.fairy`，并把两边的时间与版本写进报告。
3. **离线不丢东西。** 上传失败只报告，本地内容与索引都不动；索引本身也是加密存的，坏了按"从未同步"处理，于是下一次会报冲突而不是覆盖。

## 加密形态

每条记录 = `{ Format, Item, Revision, Modified, Nonce, Tag, Ciphertext, Sha256 }`，JSON 明文外壳 + AES-256-GCM 密文。

- **元数据未加密**：`Item`、`Modified`、`Revision`（明文 SHA-256 前 32 位）与 `Sha256`（明文完整 SHA-256）在记录外壳中明文可见；内容本身是密文。低熵内容可被存储方离线确认，路径也会暴露有哪些条目。正式版前应修复或明确披露（当前隐私说明/账号文档已披露）。
- 密钥是保险库主密钥（PBKDF2-SHA256，默认 60 万次迭代，下限 10 万次）。
- 关联数据 = `vaultId|itemPath|revision`：把记录挪到别的条目、改版本号、换保险库，都会验签失败，而不是解出错误内容。
- 本机缓存同样加密，所以"退出登录"只锁保险库、保留缓存，清缓存是另一个动作。

## 配置

`config.json` 里：

```json
{
  "Account": {
    "AuthBaseUrl": "https://<项目>.supabase.co",
    "PublishableKey": "<publishable / anon key>"
  }
}
```

两项都空时，客户端默认使用与产品站相同的公开 Supabase 项目：`AuthBaseUrl = https://vsqczgvirrundhxeuhoo.supabase.co`、`PublishableKey = sb_publishable_…`（publishable key 是公开标识，不是服务端密钥，见 `AccountDefaults`）。因此桌面端控制中心的账号面板与网页账号门户开箱即用、共用同一个邮箱身份。把 `AuthBaseUrl` / `PublishableKey` 写进 `config.json` 会覆盖默认值；损坏或空字段回退到默认项目。账号仍是可选的，不登录或服务不可达不影响本地功能。

## 已验证

- `PC/Tests/Account`（105 项）：验证门禁、登录四种失败、离线≠撤销、注销范围、重置不泄露账号是否存在、删除账号只删身份、令牌静态加密、PKCE，以及默认项目/显式覆盖/空值与损坏配置的回退。
- 2026-12-26：产品站账号门户独立为 `/login/`（首页不再内嵌表单、不加载认证脚本、不发认证请求）；对同一个 Supabase 项目实测了 `GET /auth/v1/settings`（200，邮箱注册启用）、错误密码登录（`invalid_credentials`）以及「未验证/已验证/密码恢复/重发验证」的界面状态（后几项用模拟响应验证 UI；真实邮件链路见下）。登录页模拟测试 134/134、首页入口与旧邮件回跳 78/78（`.tmp/ui-login/`）。桌面端控制中心账号面板使用同一默认项目，`AccountSettings.Read` 有测试覆盖。
- 2026-12-26 真实窗口复验（验证包 `23b8f213…`，仅用于验收、未发布）：首次打开控制中心不再停在令牌登录页；账号面板加载「没有登录。不登录也能用本地功能。」；刷新登录、退出当前会话、注册空密码/非法邮箱的反馈均可见；8 秒后回到干净状态。正式包在本机被火绒拦截（HKCU 卸载注册表写入），仍待在放行环境复验。动态壁纸开关因未签名应用写 `%LOCALAPPDATA%` 被拦截，未真正生效。详见 `.tmp/win-verify/REPORT.md` §0 与 `site/DEPLOYMENT.md`。
- 2026-12-27：真实邮箱链路由维护者走通「注册 → 收验证邮件 → 点链接回跳 `/login/` → 登录」；生产 SMTP 已配置并实测送达，QQ／163／Outlook 已测。找回密码邮件、限流与更广泛邮箱覆盖尚未确认。
- 2026-12-27：干净 Windows runner（GitHub 托管 Windows Server 2025，无火绒）安装 alpha.1 正式包：静默安装 exit 0 / 199 文件 / 卸载键写入成功；首启向导正常；注入测试配置后 Web 看板、审批门、托盘与 ready 启动；静默卸载 exit 0，卸载键与 exe 移除，5 个运行时生成文件保留（config.json、fairy.log、chat_history.db、audit_log.jsonl、shortcuts.json）。证据 `.tmp/clean-install/alpha1b/`。
- 2026-12-27：真实模型（DeepSeek `deepseek-chat`→服务端 `deepseek-flash`）主对话审批在安装后的应用（alpha.1 验证构建；与正式包只差卸载注册表项）上通过：`clipboard_copy` 允许/拒绝、剪贴板、审计、最终回复；详见 `.tmp/real-approval/REPORT.md`。拒绝轮真实模型常在首条 prompt 不调用工具，显式重试后才真正调用——这是模型行为，不是审批门问题。
- `PC/Tests/Sync`（62 项）：服务层端到端（测试直接 `WriteLocal`，不经过 `AccountControl`/UI/真实应用数据）、冲突保留双方、离线不动索引、未验证零上传、路径越界拒绝、WebDAV 方法/地址、导出与删除分离；2026-12-27 起 WebDAV 测试按 RFC 4918 要求父集合存在，连接器逐级 MKCOL，另验证失败摘要与 `HasProblems`。
- **同步完整性审计（`.tmp/sync-verify/REPORT.md`，2026-12-27）**：账号会话/同步引擎在服务层可用，但产品态**不可用/不完整**——`WriteLocal` 无生产调用方（聊天/设置/主题不进入同步）、无保险库/存储/同步 UI/API、`SyncWanted` 不持久化无赋值、无自动同步、新设备无法导入保险库头、WebDAV 规范服务器曾 409（本轮已修本地严格服务器）、记录元数据明文；`AccountControl` 层此前无测试。
- **真实账号测试（2026-12-27）**：用维护者提供的已验证测试账号走生产 Supabase 登录成功（第 1 次尝试；`State=Verified`）；`AccountControl.ReadAccount` 默认 `MaySync=false`，置 `SyncWanted=true` 后 `MaySync=true`，创建保险库后在**严格 RFC 4918 loopback WebDAV** 上上传 1 条记录成功（逐级 MKCOL + PUT 201，原 409 未复现；宽松服务器同样通过）；随后 `SignOutAsync(false)` 成功，令牌文件与临时数据清理，未在 `.tmp/sync-verify/` 外留下文件。后续两次重连出现 Supabase 不可达（非凭据拒绝），提示网络偶发不稳定。凭据未写入任何文件/日志。
- **新缺陷 D3e（已修）**：过期/未登录的同步运行现在返回 `Ok=false` 并显示“未执行”，但原 `VaultSyncService` 对所有 `_maySync()==false` 都用“邮箱未验证”文案；已改为“账号未登录、登录已过期或邮箱未验证”，避免误导。签名/WebDAV 严格测试 62 项通过。
- `PC/Tests/Dashboard` 中的账号/壁纸部分：接口要令牌、不泄漏凭据、登出范围被区分。

## 没有做 / 没有验证

- **同步不能称为可用或完整（2026-12-27 审计结论）。** 用户侧没有接通：① 应用数据不进入同步——`VaultSyncService.WriteLocal` 在生产代码中 0 个调用方，聊天 `chat_history.db`、`config.json`、主题、笔记没有任何 bridge；② `IAccountControl` 只有 5 个账号会话方法，`DashboardApi` 只路由 signin/signup/signout/refresh，控制中心没有保险库/存储/同步开关/立即同步/导出/清缓存/删远端；③ `SyncWanted` 全仓 0 赋值、不持久化，`SyncNowAsync` 无生产调用方，没有自动同步；④ 新设备无法加入已有保险库——`vault.header.json` 只写本地，从不上传/导入；⑤ 真实 WebDAV 只在本机 loopback 严格服务器验证过（本轮修复中间集合 MKCOL），未对接真实 Nextcloud/NAS；⑥ 记录外壳明文暴露路径/时间/内容 SHA-256；⑦ 冲突只有计数、无解决界面；失败摘要与 `Ok` 本轮已修，清缓存/删远端仍无确认与 UI。详见 `.tmp/sync-verify/REPORT.md`；这些缺口不阻断 alpha.2 发布，但正式版前必须补齐或明确砍掉同步范围。
- **真实邮箱只覆盖部分链路。** 注册 → 验证邮件 → 回跳 → 登录已走通；生产 SMTP 与 QQ／163／Outlook 已测。找回密码邮件、限流、更多邮箱与 Supabase Redirect URLs 的控制台复核仍待确认（用户称已完成注册/验证/SMTP/大陆送达；密码重置未在确认范围内）。
- **没有可用的自助注销（本轮按决定不做）。** 网页与桌面端都没有自助删除账号按钮；`AccountSessionClient.DeleteAccountAsync` 无调用方，且其 `DELETE /auth/v1/admin/user?id=…` 形状与 Supabase Admin API 不符（需 service_role），测试只覆盖 fake transport 的 200 分支。当前对外口径是注册邮箱发邮件人工核验处理，不承诺时限；只删 Supabase 身份，不删本机/用户存储密文。
- **跨端不是自动单点登录。** 网页与桌面端共用同一个邮箱身份，但各自登录、各自保存会话；网页登录不会把令牌交给桌面端。Android 端是已配对电脑的伴侣端，不单独登录网页账号；Linux 端账号入口尚未接。
- **浏览器回跳只在网站侧有。** 网站的邮箱验证/恢复回调（hash token）已按 Supabase 隐式流程实现；桌面客户端里的浏览器 PKCE 回跳仍未接进 UI。
- **没有设备列表与逐台撤销。** 只有"退出当前会话"和"全局退出"两个范围，这与清单里"不承诺逐台设备列表"的措辞一致。
- **S3 / OneDrive / Google Drive / Dropbox / 百度网盘 / 夸克**：未接入，界面上也没有假的可连接状态。
- **其他未做**：存储配额/`ProbeAsync` 未接 UI；连接存储不校验邮箱验证；删除远端不校验登录；保险库未绑定账号；旧 `VaultStorage`/`VaultConflictResolver` 是死代码；`Revoked` 状态不可达。
- **本轮未做**：不把同步入口/数据桥接补齐（用户决定保持“实验/未上线”，正式版前再补）。
