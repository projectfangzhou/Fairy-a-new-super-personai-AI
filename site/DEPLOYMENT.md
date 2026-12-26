# 独立产品站部署（2026-12-26 更新）

本目录是纯静态产品站与账号门户；账号认证由独立的 Supabase Auth 提供。只发布 `dist`，不发布检查脚本、配置、凭据、`keepalive` Worker 源码或其他仓库目录。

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
