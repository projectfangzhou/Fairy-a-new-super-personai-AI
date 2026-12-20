# 独立产品站部署

本目录是纯静态产品站，账号门户尚未接入认证服务。只发布 `dist`，不发布检查脚本、配置、凭据或其他仓库目录。

```powershell
node check.mjs
node build.mjs
npx wrangler pages deploy dist --project-name fairyai-site --branch main
```

构建仅复制 index.html、site.css、app.js、i18n.js、favicon.svg。Cloudflare Pages 项目 `fairyai-site` 的 API 返回默认域名为 `fairyai-site.pages.dev`。每次发布后仍需确认部署阶段成功并检查公开 HTTP 响应。

2026-12-12 核查发现 `projectark-fairy.de5.net` Zone active，但 DNS 记录、Worker 路由、自定义域名绑定均为空；公开请求返回 ENOTFOUND。页面的发布中心与账号 URL 因而尚不可用。`forallteammates.dpdns.org` 已绑定 holy-sun-cab7，`projectfangzhou.dpdns.org` 已绑定 openauth-template，不覆盖这些服务。独立产品站可另行绑定 www.projectark-fairy.de5.net；该子域尚未配置。

## Supabase 接入缺项

Supabase 客户端项目 URL 应为 https://vsqczgvirrundhxeuhoo.supabase.co，认证端点位于 /auth/v1/；提供的 /rest/v1/ 是数据库 REST API。

尚缺浏览器可用的 publishable key（sb_publishable_ 前缀）或 legacy anon key。sb_secret 属于服务端密钥，不能放进前端、localStorage 或构建输出，也不能替代浏览器公开密钥。本轮没有读取聊天凭据文件、没有把 Supabase secret 写入任何文件。

接入还需确认 Email Auth/注册、邮箱验证设置、生产邮件发送与限流；把 Site URL 与 Redirect URLs 配为最终站点及准确的邮箱确认/密码恢复回调地址。随后实现注册、登录、会话刷新、注销、邮箱确认与密码恢复，并使用测试账号完整验收。账号删除等 Admin API 如有需要应另外设计受保护的服务端接口。

常规静态站 Supabase Auth 登录无需服务端 secret。数据库 RLS 与同步能力需要单独验收，不能因为登录可用就宣称同步上线。当前静态自检通过不代表认证已接通，也不代表页面外链已上线。
