# 独立产品站部署（2026-12-26 更新）

本目录是纯静态产品站与账号门户；账号认证由独立的 Supabase Auth 提供。只发布 `dist`，不发布检查脚本、配置、凭据、`keepalive` Worker 源码或其他仓库目录。

## 构建与发布

```powershell
cd site
node check.mjs
node build.mjs
npx wrangler pages deploy dist --project-name fairyai-site --branch main
```

- 构建复制 15 个公开资源：`index.html`、`site.css`、`app.js`、`i18n.js`、`site.webmanifest`、`favicon.ico`、`favicon-32.png`、`favicon-16.png`、`apple-touch-icon.png`、`icon-192.png`、`icon-512.png`、`og-image.png`，以及 `_headers`、`update-manifest.json`、`release/index.html`；`node check.mjs` 全部通过。
- 线上地址：<https://projectark-fairy.de5.net/>（自定义域名，2026-12-25 激活）
- Pages 默认域名：<https://fairyai-site.pages.dev/>
- 2026-12-26 本轮部署：<https://a570b47c.fairyai-site.pages.dev>（首屏轨道构图、下载区三平台、发布中心 `/release/`、签名更新清单 sequence 2 与新的 Windows 安装包；源码见本轮提交）
- 回滚：Cloudflare Pages 项目 `fairyai-site` 的 Deployments 历史里选择旧部署回滚；用 `npx wrangler pages deployment list --project-name fairyai-site` 查看记录。
- 缓存：`_headers` 让 `/index.html`、`/site.css`、`/app.js`、`/i18n.js`、`/update-manifest.json`、`/release/index.html` 返回 `Cache-Control: public, max-age=0, must-revalidate`；CSS/JS 链接带 `?v=20261226-1`。页面源码里品牌图标写 `width/height="26"`、首屏图标写 `280`，即使旧 CSS 被缓存也不至于把图标放大成整屏——本次“界面突兀”的根因就是新 HTML 配到了旧 CSS。

2026-12-26 公网验证：`https://projectark-fairy.de5.net/`、`https://fairyai-site.pages.dev/`、`/release/` 均返回 200；`/site.css?v=20261226-1`（28771 B）、`/app.js?v=20261226-1`（28460 B）、`/update-manifest.json`（`application/json`，1620 B）、`/icon-512.png`、`/og-image.png`、`/site.webmanifest` 均 200。`update-manifest.json` 的 signature 已用编译进客户端的 P-256 公钥独立验签通过。

> 本机访问 `api.cloudflare.com` 时 IPv6 不通，wrangler 会报 `fetch failed`；用 `$env:NODE_OPTIONS='--dns-result-order=ipv4first'` 后 `whoami` 与部署均恢复正常。

## 域名与 DNS

- `projectark-fairy.de5.net` 已加入 Pages 项目 `fairyai-site` 的自定义域名；Pages API 返回 `status=active`、`validation=active`、`verification=active`。
- 2026-12-26：`www.projectark-fairy.de5.net` 已通过 Pages API 加入同一个项目（域名 id `e305a72b-da2b-41c9-9b6b-452bc2021340`），但 Pages 状态为 `pending`，`verification_data.error_message = "CNAME record not set"`。**还差一条 DNS 记录**：`www` CNAME → `fairyai-site.pages.dev`（Proxied）。加完后证书会自动签发，`https://www.projectark-fairy.de5.net/` 生效。
- Cloudflare 的 Pages 自定义域名接口不会自动创建 DNS 记录；当前 wrangler OAuth 令牌只有 `zone:read`，调用 `/zones/{zone}/dns_records` 的 GET/POST 都返回 403（`Authentication error`）。因此这一条记录需要账号持有人在 Cloudflare 后台手工添加，或另配带 `DNS:Edit` 权限的 API Token；本轮没有绕过 OAuth 权限。
- 所需 apex 记录为 CNAME：`@` → `fairyai-site.pages.dev`（Proxied），由账号持有人手工添加。
- `forallteammates.dpdns.org`、`projectfangzhou.dpdns.org` 的服务未改动。

## 下载与安装包（GitHub Releases）

产品站自带「下载」区，并上线了发布中心 `/release/`（同一 Pages 项目内的独立静态页，带当前版本、三个平台的包、SHA-256、改动说明、已知边界与签名更新说明；不是独立 Worker 或独立域名）。安装包由 GitHub Releases 托管，页面直接给出平台、版本、体积、构建日期、SHA-256 与发布页：

- 发布页：<https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/tag/v3.0.0-alpha.1>（标签指向本轮构建提交；2026-12-11 的旧 alpha.1 打包标签此前没有 Release 资产，本次前移到 2026-12-26 构建）
- 2026-12-26 发布验证（第三版安装包）：Release 页 200；三个资产的 API `digest` 与下表 SHA-256 一致；三个下载地址经 `github.com` 302 后均返回 200，`Content-Length` 分别为 121401469 / 62551834 / 40582903 字节。`site/check.mjs` 的版本/地址/哈希断言与页面一致。
- Windows 安装包：`v3.0.0-alpha.1 / FairyAI_Setup_3.0.0-alpha.1.exe`，115.8 MB，SHA-256 `d8a9abf3539b69c10e06133d0582ddbf416532f73a10193332957e7996b18e91`
- Android APK：`v3.0.0-alpha.1 / FairyAI-Android-3.0.0-alpha.1.apk`，59.7 MB，SHA-256 `0ea17af65d5ad70f93f8988774fd476584cf93e012eb073e1d014a5b801adc01`
- Linux 预览包：`v3.0.0-alpha.1 / FairyAI-Linux-3.0.0-alpha.1-linux-x64.tar.gz`，38.7 MB，SHA-256 `960f973b1129ff0621d4123e7fa6768ebf776a272a8f405527de9c3ef668037c`；在 Windows 上交叉发布，未在 Ubuntu/Debian 真机启动过。
- Windows 构建：`dotnet build PC/MyAiAssistant.csproj -c Release`，再用 Inno Setup 7 编译 `PC/Installer/FairyAI_Setup.iss`；安装包当前 **没有** 数字代码签名（`Get-AuthenticodeSignature` 为 `NotSigned`），系统可能提示未知发布者。构建机 8 GB，`Compression` 已从 `lzma2/ultra64` 降到 `lzma2/fast`（ultra64 在浏览器/模拟器并行时 OOM）；因此包体从 103.6 MB 增至 115.8 MB。
- Android 构建：`Android/build-release.ps1`（签名材料在仓库外 `~/.fairyai-keys`）；APK 由发布密钥签名，`apksigner` 证书 DN 为 `CN=ProjectARK, OU=FairyAI, O=ProjectARK`。
- 更新检查（Windows 已启用）：`PC/Installer/updates.json` 安装到 `{app}`（与 `MyAiAssistant.exe` 同级），安装器不写 AppData；`SignedUpdateService` 优先读 `%APPDATA%\FairyAI\updates.json`，没有时回退到应用目录。清单为 <https://projectark-fairy.de5.net/update-manifest.json>（sequence 2，有效期至 2027-03-26）。2026-12-26 用真实网络与真实清单跑通：本版 `3.0.0-alpha.1` 得到 `status=current`；模拟旧版 `3.0.0-alpha.0` 得到 `status=available` 并触发通知；清单外层与三条平台条目均通过签名验证。应用只提示，不自动下载或安装。
- 更新公钥：`PC/Services/PinnedUpdateKey.cs` 原来仍是旧的 32 字节 Ed25519 值（`0snQR6...`，与 Android 和离线密钥不一致，桌面端永远验不过）。本轮已改为与 `Android/Services/PinnedUpdateKey.cs` 一致的 P-256 公钥 `BOC16Nm...`；`UpdateSigner` 还有命令 `Sign` 与辅助函数 `Sign` 重名导致无法编译，已把辅助函数改名 `SignBytes`。签名私钥在仓库外 `D:\Dev\fairyai-keys\update-signing-ecdsa-p256.pem`（未入库）。
- Android 与 Linux 的更新清单配置尚未随包内置；Android 端验签代码与测试存在，Linux 端更新检查路径尚未接通；后续要启用需另行设计，不要当作已启用。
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
- 前端使用浏览器可用的 publishable key（`sb_publishable_...`，已写在 `site/app.js`，是公开密钥，不是 `sb_secret` 或 service_role）；不要把它替换成服务端密钥。
- 2026-12-26 的网站门户：登录状态存 `localStorage` 的 `fairyai-auth-session`（旧 `sessionStorage` 会话会自动迁移）；每 30 秒按需刷新；支持登录、注册、重发验证邮件、密码重置、注销、验证回调与密码恢复设置新密码；20 秒超时，超时/网络错误会把按钮恢复为可用并给出原因。
- 已登录时显示邮箱与「邮箱已验证 / 邮箱待验证」标记；未验证时出现「重发验证邮件」。密码恢复链接进入「新密码」模式，保存后自动退出并要求用新密码登录。
- 2026-12-26 实测（真实 Supabase）：`GET /auth/v1/settings` → 200（邮箱注册启用）；错误密码登录 → `invalid_credentials`，页面显示「邮箱或密码不对。」；`navigator.clipboard` 复制校验和成功；中英文切换无缺失键、无控制台异常。
- 已用模拟响应验证界面状态：已验证登录、未验证登录、登录后重发验证、密码恢复、密码保存后回到未登录。取消恢复按钮已接同一注销路径，但没有单独跑一次界面验证。真实邮件（注册→收信→回调登录、重置邮件）仍未用真实邮箱走通，生产 SMTP 与大陆邮箱送达未验收。
- 重定向：生产环境把 `redirect_to` 固定为 `https://projectark-fairy.de5.net/`（Pages 域名与预览域名也回本站），本地 `127.0.0.1` 才使用当前源。Supabase Auth 的 **Site URL / Redirect URLs** 必须包含 `https://projectark-fairy.de5.net/`；2026-12-26 用户确认已处理，本轮没有控制台/管理 API 权限，未能独立复核。
- 与桌面端的联动（同一身份，不是自动 SSO）：
  - 桌面端 `AccountSettings.Read` 在 `config.json` 没有 Account 配置时回退到与网站相同的公开项目与 publishable key；写自己的 `AuthBaseUrl` / `PublishableKey` 可覆盖，空值或损坏配置回退默认项目。
  - 桌面端「控制中心 → 账号与同步」用同一邮箱和密码登录；账号面板增加了网页门户入口（外部链接由控制中心用系统浏览器打开，不把公网页面载入本地 WebView）。
  - 网站与桌面端各自保存会话，网页登录不会把令牌交给桌面端；Android 端是已配对电脑的伴侣端，不单独登录网页账号。
- 数据库 RLS 与跨设备同步未验收；登录可用不代表同步上线。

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
