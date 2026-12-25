# 独立产品站部署

本目录是纯静态产品站与账号门户；账号认证由独立的 Supabase Auth 提供。只发布 `dist`，不发布检查脚本、配置、凭据、`keepalive` Worker 源码或其他仓库目录。

## 构建与发布

```powershell
node check.mjs
node build.mjs
npx wrangler pages deploy dist --project-name fairyai-site --branch main
```

构建仅复制 `index.html`、`site.css`、`app.js`、`i18n.js`、`favicon.svg`；`node check.mjs` 当前全部通过。

- 线上地址：<https://projectark-fairy.de5.net/>（自定义域名，2026-12-25 激活）
- Pages 默认域名：<https://fairyai-site.pages.dev/>
- 2026-12-25 18:34 +08:00 的部署：<https://3971e63c.fairyai-site.pages.dev>，源码提交 `31d13cf`
- 回滚：Cloudflare Pages 项目 `fairyai-site` 的 Deployments 历史里选择旧部署回滚；用 `npx wrangler pages deployment list --project-name fairyai-site` 查看记录。

2026-12-25 公网验证：`https://projectark-fairy.de5.net/` 与 `https://fairyai-site.pages.dev/` 均返回 200，内容为当前构建（含账号表单与 Supabase 前端代码）。

## 域名与 DNS

- `projectark-fairy.de5.net` 已加入 Pages 项目 `fairyai-site` 的自定义域名；Pages API 返回 `status=active`、`validation=active`、`verification=active`。
- 所需 DNS 记录为 CNAME：`@` → `fairyai-site.pages.dev`（Proxied），由账号持有人在 Cloudflare 后台手工添加；`www.projectark-fairy.de5.net` 没有绑定。
- Cloudflare 的 Pages 自定义域名接口不会自动创建 DNS 记录；当前 wrangler 登录令牌也没有 DNS 写权限。以后修改这条 CNAME 需要账号持有人在 Cloudflare 后台操作，或另配带 `DNS:Edit` 权限的 API Token。
- `forallteammates.dpdns.org`、`projectfangzhou.dpdns.org` 的服务未改动。

## 账号门户（Supabase Auth）

- 项目 URL：`https://vsqczgvirrundhxeuhoo.supabase.co`，认证端点位于 `/auth/v1/`。
- 前端使用浏览器可用的 publishable key（`sb_publishable_...`，已写在 `site/app.js`，是公开密钥，不是 `sb_secret` 或 service_role）；不要把它替换成服务端密钥。
- 已实现：邮箱+密码注册、登录、会话刷新、注销、邮箱验证回调、密码恢复（`app.js`；会话存 `sessionStorage` 的 `fairyai-auth-session`，每 30 秒按需刷新）。
- 2026-12-25 以 `Origin: https://projectark-fairy.de5.net` 实测：
  - `GET /auth/v1/settings` → 200，CORS 回显该 origin 且 `access-control-allow-credentials: true`；此前核查邮箱注册项为启用状态。
  - 错误密码登录 → 400 `invalid_credentials`；非法邮箱注册 → 400 `validation_failed`（未发送邮件）。
  - 预检 `OPTIONS /auth/v1/token?grant_type=password` → 200，`access-control-allow-origin: *`。
- 尚未验证、需要在 Supabase 控制台确认：
  - 用真实邮箱完成“注册 → 验证邮件 → 回调登录”的完整链路，以及密码恢复邮件；生产 SMTP 送达、限流、中国大陆常见邮箱可达性均未验收（本轮没有创建真实账号）。
  - Supabase Auth 的 **Site URL / Redirect URLs** 需要包含 `https://projectark-fairy.de5.net/`（以及 Pages 域名）。`app.js` 的注册与密码恢复把 `location.origin + location.pathname` 作为 `redirect_to` 发给 Supabase；若白名单仍只配了旧域名，验证/恢复邮件会跳回旧地址或报白名单错误。本轮没有 Supabase 控制台/管理 API 权限，未能核实该配置。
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

## 发布中心

产品站的“发布中心”链接指向 `https://projectark-fairy.de5.net/release/#downloads`。当前 Pages 对未知路径会回落到首页：`/release/` 返回 200，但内容是产品站落地页，并没有发布中心页面。`PRODUCT.md` 也记录发布中心 Worker 与域名尚未上线。因此发布中心链接尚未验收，留在 checklist 中未勾选，待独立的发布中心上线后再接上。
