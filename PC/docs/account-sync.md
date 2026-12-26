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
| `PC/Services/Dashboard/AccountControl.cs` | 把上面几样收成一个对象，控制中心与看板看到同一份状态。 |

## 必须知道的三条硬规则

1. **邮箱没验证就不能同步。** 这不是界面上灰掉一个开关：`VaultSyncService.RunAsync` 先问 `_maySync()`，不成立时逐条返回"没有向你的存储发送任何内容"，一个字节都不发。
2. **冲突不静默覆盖。** 三态比较的基准是索引里"上次同步成的版本"。本地改、远端没动 → 上传；本地没动、远端改 → 下载；两边都改 → 保留本地，把远端那份另存为 `*.conflict-remote.fairy`，并把两边的时间与版本写进报告。
3. **离线不丢东西。** 上传失败只报告，本地内容与索引都不动；索引本身也是加密存的，坏了按"从未同步"处理，于是下一次会报冲突而不是覆盖。

## 加密形态

每条记录 = `{ Format, Item, Revision, Modified, Nonce, Tag, Ciphertext, Sha256 }`，JSON 明文外壳 + AES-256-GCM 密文。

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
- `PC/Tests/Sync`（57 项）：真实写字节的端到端、冲突保留双方、离线不动索引、未验证零上传、路径越界拒绝、WebDAV 方法与地址、导出与删除分离。
- `PC/Tests/Dashboard` 中的账号/壁纸部分：接口要令牌、不泄漏凭据、登出范围被区分。

## 没有做 / 没有验证

- **真实邮箱的完整链路还没跑通。** 网站与客户端都接入了同一个 Supabase 项目，接口形状和错误分支有实测；但「注册 → 收验证邮件 → 点链接回跳 → 登录」与「找回密码邮件」没有用真实邮箱走通过，没有创建真实账号。生产 SMTP、限流和中国大陆常见邮箱的送达都未验收。Supabase Redirect URLs 需包含 `https://projectark-fairy.de5.net/login/`；本轮无控制台权限未能复核，未加入时由首页把旧邮件参数转发到 `/login/` 兜底。
- **没有可用的自助注销。** 网页与桌面端都没有自助删除账号按钮；`AccountSessionClient.DeleteAccountAsync` 无调用方，且其 `DELETE /auth/v1/admin/user?id=…` 形状与 Supabase Admin API 不符（需 service_role），测试只覆盖 fake transport 的 200 分支。当前对外口径是注册邮箱发邮件人工核验处理，不承诺时限；只删 Supabase 身份，不删本机/用户存储密文。
- **跨端不是自动单点登录。** 网页与桌面端共用同一个邮箱身份，但各自登录、各自保存会话；网页登录不会把令牌交给桌面端。Android 端是已配对电脑的伴侣端，不单独登录网页账号；Linux 端账号入口尚未接。
- **浏览器回跳只在网站侧有。** 网站的邮箱验证/恢复回调（hash token）已按 Supabase 隐式流程实现；桌面客户端里的浏览器 PKCE 回跳仍未接进 UI。
- **WebDAV 只测了协议形状**（用记录式 handler），没有对接真实 Nextcloud/NAS。
- **没有设备列表与逐台撤销。** 只有"退出当前会话"和"全局退出"两个范围，这与清单里"不承诺逐台设备列表"的措辞一致。
- **S3 / OneDrive / Google Drive / Dropbox / 百度网盘 / 夸克**：未接入，界面上也没有假的可连接状态。
- **S3 与对象存储**没有连接器。
- 首页/设置里还没有"保险库解锁"的独立窗口（`AccountControl` 已有 `CreateVault`/`UnlockVault`/`ConnectWebDav` 等方法，看板目前暴露的是账号状态与登出；保险库解锁与存储连接还需要一个设置页入口）。
