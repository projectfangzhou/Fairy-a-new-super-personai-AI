#!/usr/bin/env node
// 仙灵产品站自检。不引第三方依赖：只读文件 + 静态分析。
// 用法： node check.mjs   （在 site/ 目录下运行，退出码 0 表示全部通过）

import { access, readFile } from 'node:fs/promises';
import { createPublicKey, verify as verifySignature } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const here = dirname(fileURLToPath(import.meta.url));
const read = (name) => readFile(join(here, name), 'utf8');

const failures = [];
const info = (...args) => console.log(...args);

function check(ok, label, detail = '') {
  const line = detail ? `${label} — ${detail}` : label;
  if (ok) info(`  ✓ ${line}`);
  else {
    info(`  ✗ ${line}`);
    failures.push(label);
  }
  return ok;
}

const html = await read('index.html');
const css = await read('site.css');
const app = await read('app.js');
const auth = await read('auth.js');
const i18nSrc = await read('i18n.js');
const releaseHtml = await read('release/index.html');
const loginHtml = await read('login/index.html');
const loginJs = await read('login/login.js');
const docsHub = await read('docs/index.html');
const docsCss = await read('docs/docs.css');
const guideHtml = await read('docs/guide.html');
const privacyHtml = await read('docs/privacy.html');
const accountSyncHtml = await read('docs/account-sync.html');
const updatesHtml = await read('docs/updates.html');
const platformsHtml = await read('docs/platforms.html');
const redirects = await read('_redirects');
const updateManifestSrc = await read('update-manifest.json');

const REPO_HOME = 'https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI';
const REPO_RELEASES = REPO_HOME + '/releases';
// 可见文本（去掉标签、压空白），用于核对带 <a> 的固定署名与政策区块。
const visibleText = (source) => source.replace(/<[^>]+>/g, '').replace(/\s+/g, ' ').trim();
const SIGN_ATTRIBUTION = 'Free code signing provided by SignPath.io, certificate by SignPath Foundation.';
const SIGN_POLICY_PAGES = [
  ['首页', html, 'docs/privacy.html', 'docs/updates.html#code-signing-policy'],
  ['发布中心', releaseHtml, '../docs/privacy.html', '../docs/updates.html#code-signing-policy'],
  ['更新与签名', updatesHtml, 'privacy.html', '../index.html#code-signing-policy'],
];

// i18n.js 是 ESM，用 data: URL 直接导入，避免写临时文件
const i18nModule = await import('data:text/javascript;base64,' + Buffer.from(i18nSrc, 'utf8').toString('base64'));
const en = i18nModule.I18N.en;

/* ------------------------------------------------------------------ */
info('\n== 1. 双语键集合 ==');

// 本站所有 data-i18n 元素内部都是纯文本，可以直接取文本。
// 首页与独立登录页共用一套词典；文档页是中文静态页，不参与 i18n。
const textPairs = [html, loginHtml].flatMap((source) =>
  [...source.matchAll(/<[a-zA-Z][^>]*\sdata-i18n="([^"]+)"[^>]*>([^<]*)</g)].map((m) => [m[1], m[2]]));

// aria 文案用同一套键
const tags = [html, loginHtml].flatMap((source) => [...source.matchAll(/<[a-zA-Z][^>]*>/g)].map((m) => m[0]));
const ariaNodes = tags
  .filter((t) => t.includes('data-i18n-aria='))
  .map((t) => ({
    key: /data-i18n-aria="([^"]+)"/.exec(t)[1],
    label: (/aria-label="([^"]*)"/.exec(t) || [, ''])[1],
  }));

const zhKeys = new Set([...textPairs.map(([k]) => k), ...ariaNodes.map((n) => n.key)]);
const enKeys = new Set(Object.keys(en));
const emptyZh = textPairs.filter(([, t]) => !t.trim()).map(([k]) => k);
const emptyEn = Object.keys(en).filter((k) => typeof en[k] !== 'string' || !en[k].trim());

info(`  data-i18n ${textPairs.length} 处 + data-i18n-aria ${ariaNodes.length} 处；唯一中文键 ${zhKeys.size} 个，英文键 ${enKeys.size} 个`);
check(emptyZh.length === 0, '中文文案均非空', emptyZh.join(', ') || 'n/a');
check(emptyEn.length === 0, '英文文案均非空', emptyEn.join(', ') || 'n/a');

const missingEn = [...zhKeys].filter((k) => !enKeys.has(k));
const extraEn = [...enKeys].filter((k) => !zhKeys.has(k));
check(missingEn.length === 0, '每个中文键都有英文', missingEn.join(', ') || 'n/a');
check(extraEn.length === 0, '英文没有多余键', extraEn.join(', ') || 'n/a');

const ariaEmpty = ariaNodes.filter((n) => !n.label.trim() || !enKeys.has(n.key));
check(ariaNodes.length > 0 && ariaEmpty.length === 0, 'aria 文案中英齐备', ariaEmpty.map((n) => n.key).join(', ') || 'n/a');

/* ------------------------------------------------------------------ */
info('\n== 2. 锚点、下载与账号 ==');

const ids = new Set([...html.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1]));
const anchors = [...new Set([...html.matchAll(/href="#([^"]+)"/g)].map((m) => m[1]))];
const brokenAnchors = anchors.filter((a) => !ids.has(a));
info(`  页内 id ${ids.size} 个，页内锚点 ${anchors.length} 个：${anchors.map((a) => '#' + a).join(' ')}`);
check(brokenAnchors.length === 0, '所有 #锚点都有对应 id', brokenAnchors.join(', ') || 'n/a');

// 独立发布中心已经上线；产品站下载区必须同时通向发布中心与 GitHub 发布页。
// 三个平台的包由 GitHub Releases 托管；页面必须给出真实可下载的地址、体积与 SHA-256。
check(/data-release-center[^>]*href="release\/"/.test(html), '产品站下载区指向独立的发布中心');
check((html.match(/href="release\/"/g) || []).length >= 2, '顶栏与页脚都能到达发布中心');
check(releaseHtml.includes('发布中心') && releaseHtml.includes('仙灵  alpha 3') && releaseHtml.includes('3.0.0-alpha.3'),
  '发布中心页面存在且对应当前版本仙灵  alpha 3（内部更新号 3.0.0-alpha.3）');
const downloadLinks = [...new Set([...html.matchAll(/data-download[^>]*href="([^"]+)"/g)].map((m) => m[1]))];
const downloadCount = [...html.matchAll(/data-download/g)].length;
check(downloadCount === 3 && downloadLinks.length === 3, '下载区有 Windows、Android 与 Linux 三个真实安装包链接', downloadLinks.length ? `${downloadCount} 处 / ${downloadLinks.length} 个地址` : '(无)');
const parsedDownloads = downloadLinks.map((u) => { try { return new URL(u); } catch { return null; } });
check(parsedDownloads.length === 3 && parsedDownloads.every((u) => u && u.protocol === 'https:' && u.hostname === 'github.com'), '安装包由 GitHub Releases 的 https 地址托管');
check(parsedDownloads.filter((u) => u && /\.exe$/i.test(u.pathname)).length === 1
  && parsedDownloads.filter((u) => u && /\.apk$/i.test(u.pathname)).length === 1
  && parsedDownloads.filter((u) => u && /\.tar\.gz$/i.test(u.pathname)).length === 1, '一个 Windows 安装包 + 一个 Android APK + 一个 Linux tar.gz');

const releasePage = /data-release-page[^>]*href="([^"]+)"/.exec(html)?.[1] || '';
let releasePageUrl = null;
try { releasePageUrl = new URL(releasePage); } catch { /* 由下面的断言报出 */ }
check(!!releasePageUrl && releasePageUrl.protocol === 'https:' && releasePageUrl.hostname === 'github.com'
  && /\/releases\/tag\//.test(releasePageUrl.pathname), '下载区有对应的 GitHub 发布页', releasePage || '(无)');

// The public label is 仙灵  alpha 3 (two spaces); the tag and asset paths keep the technical
// SemVer so alpha.2 clients and the signed manifest schema still work.
const releaseVersion = /data-release-version>([^<]+)</.exec(html)?.[1] || '';
const releaseTag = releasePageUrl ? releasePageUrl.pathname.split('/').pop() : '';
check(releaseVersion === '仙灵  alpha 3' && releaseTag === 'v3.0.0-alpha.3'
  && parsedDownloads.every((u) => u && u.pathname.includes('/releases/download/' + releaseTag + '/')),
  '下载地址、发布页与技术标签一致，页面显示名为仙灵  alpha 3', `${releaseVersion} / ${releaseTag}`);

const releaseSizes = [...html.matchAll(/data-release-size>([^<]+)</g)].map((m) => m[1]);
check(releaseSizes.length === 3 && releaseSizes.every((s) => /^\d+(\.\d+)? MB$/.test(s)), '三个安装包都标注了体积', releaseSizes.join(' / ') || '(无)');

const hashes = [...html.matchAll(/data-release-hash>([^<]+)</g)].map((m) => m[1]);
check(hashes.length === 3 && hashes.every((h) => /^[a-f0-9]{64}$/.test(h)), '三个 SHA-256 都是 64 位小写十六进制', hashes.map((h) => h.slice(0, 12) + '…').join(' / ') || '(无)');
const copyTargets = [...html.matchAll(/data-copy-target="([^"]+)"/g)].map((m) => m[1]);
check(copyTargets.length === 3 && copyTargets.every((id) => ids.has(id)), '复制按钮各自指向真实的 SHA-256 节点', copyTargets.join(', ') || '(无)');

check(parsedDownloads.every((u) => releaseHtml.includes(u.href)) && hashes.every((h) => releaseHtml.includes(h)),
  '发布中心列出三个真实下载地址与各自的 SHA-256');

// 签名更新清单：克隆客户端的规范 JSON（键按 UTF-16 序、去空白、原文非 ASCII）并独立验签。
// 公钥必须与桌面端/Android 端 PinnedUpdateKey 一致；私钥从不进入仓库或站点。
const PINNED_UPDATE_KEY = 'BOC16NmPzF7hwqzYd/N3zuLxxZ73WgnXg9jRhXfNJaKJRgtoqbXnDn2Qsfd3UXB43UAXjrdra8fviS8VAV8LMG4=';
const canonicalJson = (value, omit) => {
  if (Array.isArray(value)) return '[' + value.map((item) => canonicalJson(item)).join(',') + ']';
  if (value && typeof value === 'object') {
    return '{' + Object.keys(value).filter((key) => key !== omit).sort()
      .map((key) => JSON.stringify(key) + ':' + canonicalJson(value[key])).join(',') + '}';
  }
  return JSON.stringify(value);
};
let envelope = null;
try { envelope = JSON.parse(updateManifestSrc); } catch { /* 由下面的断言报出 */ }
const updateManifest = envelope?.manifest || {};
const releases = Array.isArray(updateManifest.releases) ? updateManifest.releases : [];
check(updateManifest.schemaVersion === 1 && updateManifest.sequence >= 1 && releases.length === 3,
  '签名更新清单含 Windows / Android / Ubuntu 三个平台条目', `sequence=${updateManifest.sequence} releases=${releases.length}`);
let manifestKey = null;
let manifestKeyError = '';
try {
  manifestKey = createPublicKey({
    key: Buffer.concat([
      Buffer.from('3059301306072a8648ce3d020106082a8648ce3d030107034200', 'hex'),
      Buffer.from(PINNED_UPDATE_KEY, 'base64')
    ]),
    format: 'der', type: 'spki'
  });
} catch (error) { manifestKeyError = String(error); }
const signatureOk = (signature, value, omit) => {
  if (!manifestKey || typeof signature !== 'string') return false;
  try {
    return verifySignature('sha256', Buffer.from(canonicalJson(value, omit), 'utf8'),
      { key: manifestKey, dsaEncoding: 'ieee-p1363' }, Buffer.from(signature, 'base64'));
  } catch { return false; }
};
check(manifestKey !== null, '更新公钥可构造为 P-256 公钥', manifestKeyError || 'P-256 SPKI');
check(signatureOk(envelope?.signature, updateManifest), '更新清单外层签名可由编译进客户端的公钥验证');
check(releases.every((release) => signatureOk(release.signature, release, 'signature')), '三个平台条目的签名都可验证');
const manifestByPlatform = Object.fromEntries(releases.map((release) => [release.platform, release]));
check(manifestByPlatform.windows?.sha256 === hashes[0] && manifestByPlatform.android?.sha256 === hashes[1]
  && manifestByPlatform.ubuntu?.sha256 === hashes[2], '清单哈希与页面三个包的 SHA-256 一致');
check(new Set(releases.map((release) => release.url)).size === 3
  && releases.every((release) => downloadLinks.includes(release.url)), '清单地址与页面三个下载地址一致');
check(updateManifest.sequence === 6 && releases.every((release) => release.version === '3.0.0-alpha.3'),
  '清单为 sequence 6，三个平台条目均为内部更新号 3.0.0-alpha.3', `sequence=${updateManifest.sequence}`);
check(/^(?:v\d|仙灵)/.test(releaseVersion) && releaseHtml.includes(releaseVersion) && releaseHtml.includes('仙灵  alpha 3'),
  '页面显示的对外版本名与发布中心一致', releaseVersion);
check(releaseHtml.includes('update-manifest.json') && releaseHtml.includes('签名'), '发布中心说明签名更新与清单地址');
check(Date.parse(updateManifest.expiresAt) > Date.now(), '更新清单尚未过期', updateManifest.expiresAt || '(无)');

// 图标、分享图与清单是真实文件，也会被 build.mjs 发布；否则 Pages 上会 404。
const assetList = ['favicon.ico', 'favicon-32.png', 'favicon-16.png', 'apple-touch-icon.png', 'icon-192.png', 'icon-512.png', 'og-image.png', 'site.webmanifest'];
const missingAssets = [];
for (const name of assetList) {
  try { await access(join(here, name)); } catch { missingAssets.push(name); }
}
check(missingAssets.length === 0, '图标、分享图与 manifest 文件齐全', missingAssets.join(', ') || `${assetList.length} 个`);
const buildSrc = await read('build.mjs');
const headersSrc = await read('_headers');
const unpublished = assetList.filter((name) => !buildSrc.includes(name));
check(unpublished.length === 0, 'build.mjs 会发布全部图标与分享资源', unpublished.join(', ') || 'n/a');
const requiredPublic = [
  '_headers', '_redirects', 'update-manifest.json', 'release/index.html',
  'auth.js', 'login/index.html', 'login/login.js', 'login/login.css',
  'docs/index.html', 'docs/docs.css', 'docs/guide.html', 'docs/privacy.html', 'docs/account-sync.html', 'docs/updates.html', 'docs/platforms.html'
];
const missingPublic = requiredPublic.filter((name) => !buildSrc.includes(name));
check(missingPublic.length === 0, 'build.mjs 会发布缓存规则、更新清单、发布中心、登录页与文档中心', missingPublic.join(', ') || `${requiredPublic.length} 项`);
check(/_headers/.test(buildSrc) && /max-age=0, must-revalidate/.test(headersSrc)
  && /\/release\/index\.html/.test(headersSrc) && /\/docs\/\*/.test(headersSrc) && /\/login\/\*/.test(headersSrc)
  && /\/auth\.js/.test(headersSrc), '缓存规则让 HTML/CSS/JS/清单/文档/登录页在部署后立即重新校验');
check(/_redirects/.test(buildSrc) && /\/login\s+\/login\/\s+301/.test(redirects) && /\/docs\s+\/docs\/\s+301/.test(redirects),
  '_redirects 把 /login 与 /docs 规范化到目录页', '/login → /login/ · /docs → /docs/');
const manifest = JSON.parse(await read('site.webmanifest'));
check(Array.isArray(manifest.icons) && manifest.icons.length === 2
  && manifest.icons.every((icon) => /\.png$/.test(icon.src) && icon.sizes), 'webmanifest 声明了 192 与 512 图标');
check(!/每次工具调用都要过审批|每次工具调用都需批准|每次工具调用都需你批准/.test(manifest.description || ''),
  'webmanifest 描述不再声称“每次工具调用都要过审批”');
check(/rel="icon" href="favicon\.ico"/.test(html) && /rel="apple-touch-icon"/.test(html)
  && /rel="manifest"/.test(html) && /property="og:image"/.test(html), 'favicon / apple-touch-icon / manifest / og:image 均已声明');

check(/id="download"/.test(html) && /id="account"/.test(html), '页面含下载区与账号区', '#download #account');
check(!/id="auth-form"|data-auth-action=/.test(html), '首页不再内嵌登录表单', '认证表单只在 /login/');
check(/href="login\/"/.test(html) && /href="docs\/"/.test(html) && /href="docs\/privacy\.html"/.test(html)
  && /href="docs\/account-sync\.html"/.test(html), '首页把登录、文档中心、隐私说明与账号文档接到独立页面');
check(!/href="#account"/.test(html + releaseHtml), '首页与发布中心的登录入口不再指向页内表单');

check(/id="auth-form"/.test(loginHtml), '独立登录页包含认证表单', '/login/');
const authActions = [...new Set([...loginHtml.matchAll(/data-auth-action="([^"]+)"/g)].map((m) => m[1]))];
check(['signin', 'signup', 'reset', 'resend', 'signout', 'cancel-recovery'].every((a) => authActions.includes(a)),
  '登录页包含登录、注册、重置、重发验证、退出与取消恢复操作', authActions.join(' / '));
check(/id="auth-signed"/.test(loginHtml) && /id="auth-status"/.test(loginHtml) && /id="auth-verified-badge"/.test(loginHtml),
  '登录页包含已登录状态、验证标记与状态播报');
check(/Supabase Auth|认证服务/.test(loginHtml + i18nSrc), '登录页说明认证服务已接入');
check(/控制中心/.test(html) && /Control Center/.test(i18nSrc), '页面写清网页与桌面端共用账号的入口');
check(/projectark-fairy\.de5\.net\/login\//.test(auth), '登录页的邮件回跳固定到 /login/', 'AUTH_REDIRECT');
check(/localStorage\.getItem\(SESSION_KEY\)/.test(auth) && /sessionStorage\.getItem\(SESSION_KEY\)/.test(auth),
  '登录会话保存在浏览器，并迁移旧的 sessionStorage 会话');
check(!/auth\/v1|SUPABASE_URL|authRequest|AUTH_REDIRECT/.test(app), '首页不加载认证逻辑，也不请求认证接口');
check(/AUTH_HASH_KEYS/.test(app) && /location\.replace/.test(app) && /login\//.test(app),
  '首页把旧邮件回跳参数转发到 /login/，且不劫持普通锚点');
check(/from '\.\.\/auth\.js/.test(loginJs) && /from '\.\.\/i18n\.js/.test(loginJs), '独立登录页加载认证模块与词典');
check(/access_token/.test(auth) && /error_description/.test(auth) && /recovery/.test(auth),
  '登录页处理验证、恢复与错误回跳');
check(/data-lang="zh"/.test(loginHtml) && /data-lang="en"/.test(loginHtml), '登录页保留中英切换');
check(/href="\.\.\/docs\/"/.test(loginHtml) && /href="\.\.\/docs\/privacy\.html"/.test(loginHtml)
  && /href="\.\.\/docs\/account-sync\.html"/.test(loginHtml), '登录页链接文档中心、隐私说明与账号同步');
check(/href="\.\.\/docs\/guide\.html"/.test(loginHtml)
  && /href="https:\/\/github\.com\/projectfangzhou\/Fairy-a-new-super-personai-AI"/.test(loginHtml),
  '登录页也有使用指南与 GitHub 仓库入口');
check(/href="\.\.\/docs\/"/.test(releaseHtml) && /href="\.\.\/docs\/privacy\.html"/.test(releaseHtml)
  && /href="\.\.\/login\/"/.test(releaseHtml), '发布中心接入文档中心、隐私说明与独立登录页');

/* ------------------------------------------------------------------ */
info('\n== 2b. 文档中心与隐私说明 ==');

const docPages = {
  'docs/guide.html': guideHtml,
  'docs/privacy.html': privacyHtml,
  'docs/account-sync.html': accountSyncHtml,
  'docs/updates.html': updatesHtml,
  'docs/platforms.html': platformsHtml,
};
const docsAll = docsHub + Object.values(docPages).join('\n');
check(docsHub.includes('href="guide.html"') && docsHub.includes('href="privacy.html"') && docsHub.includes('href="account-sync.html"')
  && docsHub.includes('href="updates.html"') && docsHub.includes('href="platforms.html"'),
  '文档中心链接到使用指南、隐私、账号同步、更新签名与平台支持五篇文档');
check(docsHub.includes('href="../login/"') && docsHub.includes('href="../release/"') && docsHub.includes('href="../index.html#faq"'),
  '文档中心给出登录、发布中心与 FAQ 入口');
check(docsHub.includes('5 篇文档 · 3 个入口') && docsHub.includes('使用指南'),
  '文档中心计数与使用指南入口同步为 5 篇文档');
check((docsHub.match(/class="doc-card"/g) || []).length === 7, '文档中心有七张入口卡（4 篇文档 + 3 个入口；隐私说明为头图）', `${(docsHub.match(/class="doc-card"/g) || []).length} 张`);
check(/docs-hero/.test(docsHub) && /docs-featured/.test(docsHub) && /docs-reading/.test(docsHub), '文档中心包含 hero、隐私重点与阅读约定区');
check(docsCss.length > 2000 && /\.docs-layout/.test(docsCss) && /\.doc-body h2/.test(docsCss) && /@media \(max-width: 700px\)/.test(docsCss)
  && /\.doc-table td::before/.test(docsCss), 'docs.css 提供正文版式、响应式与移动端堆叠表格');

for (const [name, body] of Object.entries(docPages)) {
  const base = name.split('/').pop();
  check(/<html lang="zh-CN"/.test(body) && /<meta name="viewport"[^>]*width=device-width/.test(body)
    && /href="\.\.\/site\.css\?v=20261226-1"/.test(body) && /href="\.\/docs\.css\?v=20261226-1"/.test(body),
    `${base} 有完整文档页头与样式引用`);
  check(/class="topbar"/.test(body) && /class="foot"/.test(body) && /class="[^"]*\bdocs-layout\b/.test(body)
    && /class="docs-side"/.test(body) && /class="doc-main"/.test(body), `${base} 使用统一的文档布局`);
  const current = [...body.matchAll(/class="docs-nav"[\s\S]*?<\/nav>/g)][0]?.[0] || '';
  check(/aria-current="page"/.test(current) && current.includes(`href="${base}"`), `${base} 的侧栏高亮当前文档`, base);
  check(current.includes('href="guide.html"'), `${base} 的侧栏包含使用指南`);
  const topNav = /<nav class="nav"[\s\S]*?<\/nav>/.exec(body)?.[0] || '';
  check(topNav.includes('href="guide.html"'), `${base} 的顶栏包含使用指南`);
  check(new RegExp(`<a class="tools-gh" href="${REPO_HOME.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}" rel="noopener"`).test(body),
    `${base} 的顶栏有 GitHub 仓库入口`);
  check(/class="doc-prevnext"/.test(body) && /class="doc-prev"/.test(body) && /class="doc-next"/.test(body), `${base} 有上一篇/下一篇`);
  check(/href="\.\.\/release\/"/.test(body) && /href="\.\.\/login\/"/.test(body) && /href="\.\.\/docs\/"|href="\.\/"/.test(body),
    `${base} 能回到文档中心、发布中心与登录页`);
}
check(/id="overview"/.test(privacyHtml) && /class="docs-toc"/.test(privacyHtml) && /class="doc-table"/.test(privacyHtml),
  '隐私说明提供一页速览与页内目录');
for (const topic of [
  ['默认留在本机的数据', /默认留在本机的数据/],
  ['本机密钥加密', /AES-256-GCM/],
  ['Supabase 只做身份', /Supabase Auth/],
  ['同步只写用户自有存储', /WebDAV/],
  ['当前版本已启用三端自动更新', /当前版本 仙灵  alpha 3（内部更新号 3\.0\.0-alpha\.3）已启用三端自动更新/],
  ['alpha.2 旧客户端只提示', /alpha\.2 旧客户端只读取清单并提示新版本，不会自动下载或安装/],
  ['Android 与配对', /Android 伴侣端/],
  ['不训练、不卖数据', /不把你的对话内容用于训练/],
  ['账号注销需联系', /没有在网页或桌面端提供自助的账号注销/],
  ['第三方 Cloudflare / GitHub', /Cloudflare Pages/],
  ['联系邮箱', /projectark-xingyan@outlook\.com/],
  ['适用版本与日期', /最后更新 2027-01-01.*仙灵  alpha 3/s],
]) {
  check(topic[1].test(privacyHtml), `隐私说明覆盖：${topic[0]}`);
}
check(/下载安装包到 <code>%LOCALAPPDATA%\\FairyAI\\Updates\\<\/code>/.test(privacyHtml)
  && /自动下载 APK 到应用本机目录/.test(privacyHtml)
  && /自动下载 tar\.gz 到 <code>~\/\.local\/share\/fairyai\/updates\/<\/code>/.test(privacyHtml),
  '隐私说明写明本版三端自动下载的落盘位置（Windows / Android / Linux）');
check(/自动更新下载不会上传任何会话内容/.test(privacyHtml)
  && /下载请求不附带对话、密钥、账号身份或设备标识/.test(privacyHtml)
  && /alpha\.2 旧客户端只读取清单并提示新版本/.test(privacyHtml),
  '隐私说明同时覆盖“alpha.2 只提示”“本版自动下载”“不上传会话内容”');
check(/用户控制/.test(privacyHtml) && /自动更新开关默认开启，可关闭/.test(privacyHtml)
  && /关闭后不再自动下载，退出时也不安装/.test(privacyHtml),
  '隐私说明写明自动更新开关与关闭后的行为');
check(/同步内容不会发送给 Supabase/.test(privacyHtml) && /Android 端不直接连接 Supabase/.test(privacyHtml)
  && /WebDAV 同步只由 Windows 桌面端提供/.test(privacyHtml), '隐私说明写清同步与 Android 的真实边界（无跨端 WebDAV/WebRTC 远程同步）');
const privacyText = visibleText(privacyHtml);
const guideText = visibleText(guideHtml);
const APPROVAL_RISKY_TOOLS = ['delete_note', 'cancel_reminder', 'take_screenshot', 'clipboard_copy', 'translate', 'run_skill', 'fairy_code', 'open_office_document', 'convert_image_to_3d'];
const APPROVAL_LOW_RISK_TOOLS = ['get_current_time', 'calculate', 'get_system_info', 'create_note', 'search_notes', 'list_notes', 'set_reminder', 'list_reminders', 'list_shortcuts', 'create_shortcut', 'list_skills', 'get_token_usage', 'set_token_limit', 'get_office_info', 'fairy_code_status'];
check(/主对话内置工具调用统一经过审批门与审计/.test(privacyText)
  && /低风险工具由规则放行，但仍写入审计/.test(privacyText)
  && /风险类别必须由你在界面中明确批准/.test(privacyText)
  && /未分类的新工具默认按未知风险要求批准/.test(privacyText)
  && /没有可用的审批界面、被拒绝、取消或超时时，工具不执行/.test(privacyText),
  '隐私说明按实际审批分级描述：主对话内置工具统一接入审批门，低风险规则放行仍审计、风险类别需批准、拒绝/取消/超时不执行');
check(/低风险操作可以由规则自动放行/.test(privacyText) && /直接拒绝，不能通过审批绕过/.test(privacyText),
  '隐私说明保留低风险规则放行与硬拒绝目标不可绕过的说明');
check(APPROVAL_RISKY_TOOLS.every((t) => privacyHtml.includes(t)) && APPROVAL_LOW_RISK_TOOLS.every((t) => privacyHtml.includes(t)),
  '隐私说明列出代码中核实的风险工具与低风险工具名单', `${APPROVAL_RISKY_TOOLS.length} 风险 / ${APPROVAL_LOW_RISK_TOOLS.length} 低风险`);
check(/工具名、参数与结果前 200 字符仍会进入本机/.test(privacyText) && /审计记录的是审批决策，不是完整调用内容/.test(privacyText),
  '隐私说明写清审计只记审批决策，工具参数与结果仍进入 fairy.log');
const AUDIT_FAIL_CLOSED = '两处都不可写时，审批门无法记录决策，所有经审批门的工具调用（包括低风险工具）都会被拒绝执行';
check(/默认在 %APPDATA%\\FairyAI\\audit/.test(privacyText) && /回退到应用目录的 audit\\/.test(privacyText)
  && privacyText.split(AUDIT_FAIL_CLOSED).length - 1 >= 2 && privacyText.includes('未执行：审批门不可用'),
  '隐私说明写清审计位置回退到应用目录 audit\\，两处都不可写时审批门拒绝包括低风险在内的所有受管调用');
check(/回退到应用目录的 audit\\operations\.jsonl/.test(guideText) && guideText.split(AUDIT_FAIL_CLOSED).length - 1 >= 2
  && guideText.includes('未执行：审批门不可用'),
  '使用指南写清审计回退，两处都不可写时审批门拒绝包括低风险在内的所有受管调用');
check(/回退到应用目录/.test(visibleText(platformsHtml)) && visibleText(platformsHtml).includes(AUDIT_FAIL_CLOSED),
  '平台文档写清审计回退与失败关闭（含低风险工具）');
check(!/主对话[^。；]{0,30}(?:部分内置工具|内置工具)[^。；]{0,20}(?:尚未|没有)接入|尚未接入同一(?:个)?审批门|未接入审批门|部分内置工具尚未接入|并非所有工具调用都会进入审计/.test(html + releaseHtml + guideHtml + docsAll + i18nSrc),
  '全站不再出现“主对话内置工具尚未接入审批门/审计”的旧缺口表述');
check(!/Some built-in tools in the main chat are not yet wired|not yet wired through the same gate/.test(i18nSrc),
  '英文文案不再保留“主对话内置工具未接入”的旧缺口表述');
check(!/自定义的 HTTP 端点|自定义 HTTP|not standard MCP|custom HTTP endpoints/.test(html + i18nSrc + guideHtml),
  'MCP 后端不再被描述为“自定义 HTTP 端点/不是标准 MCP”');
check(/标准 MCP（JSON-RPC 2\.0，stdio）/.test(visibleText(html)) && /标准 MCP（JSON-RPC 2\.0，stdio）/.test(visibleText(guideHtml))
  && /默认关闭/.test(visibleText(guideHtml)) && /Windows-MCP/.test(visibleText(guideHtml)),
  '首页与使用指南写明 MCP 为标准 MCP（JSON-RPC 2.0，stdio）、默认关闭且未实测真实 Windows-MCP');
check(!/所有授权决策都会写入本机审计日志|每次工具调用都进审计|每次工具调用都留审计|风险动作必须过审批|每次工具调用都要过审批|每次工具调用都需你批准|所有工具调用都进审计|所有工具调用都会进入审计/.test(html + releaseHtml + docsAll + loginHtml + i18nSrc),
  '全站不再出现“每次工具调用都必须批准/都进审计”的过度表述');
check(!/不用你的对话训练模型/.test(privacyHtml + html + docsAll), '训练表述统一限定为“仙灵自己的模型”，不替第三方服务商作承诺');
check(!/加密同步已能对本地目录|Encrypted sync works against a local folder/.test(html + i18nSrc + docsAll + releaseHtml),
  '全站不再声称加密同步已能对本地目录/WebDAV 工作');
check(/当前 alpha 还没有把保险库、存储连接和同步开关接进界面/.test(html)
  && /does not yet expose the vault, storage connection or sync switch/.test(i18nSrc)
  && /应用数据也尚未接入同步/.test(html) && /app data is not wired into sync/.test(i18nSrc),
  '首页中英文都写明同步无 UI 入口且应用数据未接入');
check(/端到端加密同步仍为实验且<strong>不可用<\/strong>/.test(releaseHtml)
  && /应用数据尚未写入保险库/.test(accountSyncHtml) && /新设备也无法从存储导入保险库头/.test(accountSyncHtml)
  && /记录外壳（JSON）以明文包含条目路径/.test(accountSyncHtml) && /记录外壳中的条目路径、修改时间与内容 SHA-256\/Revision 是明文/.test(privacyHtml),
  '发布中心/账号文档/隐私说明如实写明同步不可用、无数据桥、无新设备加入与元数据明文');
check(!/随时停用同步|停用同步/.test(privacyHtml + accountSyncHtml), '同步文案不暗示界面可开启/停用');
check(/删除账号只删除登录身份，不会删除你自有存储里的加密同步文件，也不会删除本机数据/.test(privacyHtml),
  '隐私说明写清删除账号不删除用户自有数据');
check(/本机文件的保护边界/.test(privacyHtml) && /不是端到端加密的/.test(privacyHtml), '隐私说明披露本机文件未端到端加密的边界');
check(/Android 系统自带的语音识别可能由系统或设备厂商的服务处理/.test(privacyHtml), '隐私说明披露 Android 系统语音识别可能使用系统服务');
check(/不包含遥测或使用统计上传/.test(privacyHtml) && /不把你的对话内容用于训练/.test(privacyHtml)
  && /不出售、不出租你的数据/.test(privacyHtml), '隐私说明写明不卖数据、不做未告知遥测、不训练');
check(/账号注销当前需要发邮件联系，不能自助完成/.test(privacyHtml), '隐私说明在结尾再次说明账号注销方式');

check(/AES-256-GCM/.test(accountSyncHtml) && /PBKDF2-SHA256/.test(accountSyncHtml) && /WebDAV/.test(accountSyncHtml)
  && /没有可用的自助注销按钮/.test(accountSyncHtml)
  && /注册 → 收验证邮件 → 回跳/.test(accountSyncHtml) && /找回密码邮件、限流/.test(accountSyncHtml)
  && /应用数据尚未写入保险库/.test(accountSyncHtml) && /新设备也无法从存储导入保险库头/.test(accountSyncHtml),
  '账号与同步文档覆盖加密、WebDAV、真实边界、真实邮箱范围与同步缺口');
check(/update-manifest\.json/.test(updatesHtml) && /sequence 6/.test(updatesHtml) && /ECDSA P-256/.test(updatesHtml)
  && /SmartScreen/.test(updatesHtml) && /2027-03-31/.test(updatesHtml) && /同一 sequence/.test(updatesHtml),
  '更新与签名文档覆盖清单、序列、验签、有效期与安装包未签名');
check(updatesHtml.includes(hashes[0]) && updatesHtml.includes(hashes[1]) && updatesHtml.includes(hashes[2]),
  '更新与签名文档列出三个真实 SHA-256');
check(/SmartScreen/.test(platformsHtml) && /未在真机验收/.test(platformsHtml) && /没有数字代码签名/.test(platformsHtml)
  && platformsHtml.includes(hashes[0]) && platformsHtml.includes(hashes[1]) && platformsHtml.includes(hashes[2]),
  '平台文档列出三个真实 SHA-256 与 Windows/Android/Linux 的边界');
check(/Windows 安装验收与签名/.test(platformsHtml) && /干净机验收通过/.test(platformsHtml) && /验证构建/.test(platformsHtml) && /回滚/.test(platformsHtml),
  '平台文档如实说明干净机验收通过与火绒环境限制');

// 自动更新口径（2027-01-01）：alpha 3 已启用三端自动更新；alpha.2 只提示；
// 本版之后的真实全链路、Android/Linux 真机与手机-PC 真机配对仍未验收。
check(/仙灵  alpha 3<\/span><\/strong>（内部更新号 <code>3\.0\.0-alpha\.3<\/code>）/.test(updatesHtml)
  && /已启用三端自动更新/.test(updatesHtml)
  && /alpha\.2 不会自动下载本版/.test(updatesHtml)
  && /本版之后的真实自动更新全链路/.test(updatesHtml),
  '更新与签名文档写清“alpha 3 已启用自动更新、alpha.2 只提示、真实链路未验收”');
check(/退出仙灵时静默安装/.test(updatesHtml) && /立即重启并安装/.test(updatesHtml)
  && /Android 不允许静默安装/.test(updatesHtml)
  && /不自动安装、不解压、不覆盖/.test(updatesHtml)
  && /不依赖 SmartScreen/.test(updatesHtml)
  && /60 秒响应头超时/.test(updatesHtml) && /15 分钟总超时/.test(updatesHtml),
  '更新与签名文档写清 Windows/Android/Linux 的自动更新流程、安全边界与超时');
check(/本版之后的真实自动更新全链路/.test(updatesHtml)
  && /Android 自动下载\/系统安装器更新/.test(updatesHtml) && /Linux 真机/.test(updatesHtml)
  && /手机-PC 配对功能已于 2027-01-02 真机验收/.test(updatesHtml)
  && /不要把“测试通过”写成“自动更新已验收可用”/.test(updatesHtml),
  '更新与签名文档保留真实全链路、Android 自动更新/Linux 真机未验收与配对功能已验收（安全未验收）边界');
check(/PC <code>SignedUpdates<\/code> 118 项/.test(updatesHtml) && /Startup<\/code> 19 项/.test(updatesHtml)
  && /Linux 套件 121 项/.test(updatesHtml) && /Android <code>SignedUpdates<\/code> 124 项/.test(updatesHtml)
  && /smoke 17 项/.test(updatesHtml),
  '更新与签名文档列出当前测试计数（PC 118 / Startup 19 / Linux 121 / Android 124 / smoke 17）');
check(/Release 签名构建成功/.test(updatesHtml)
  && /e241b86ab146510462d86fd68a2809376a5731d70299fddead3ab0c4a4f1fbfe/.test(updatesHtml)
  && /apksigner/.test(updatesHtml) && /CN=ProjectARK/.test(updatesHtml)
  && /62,719,903 B/.test(updatesHtml),
  '更新与签名文档如实写明 Android Release 签名构建、apksigner、发布证书与新 APK 哈希/体积');
check(/本版启用三端自动更新/.test(releaseHtml)
  && /alpha\.2 不会自动下载本版/.test(releaseHtml)
  && /本版之后的真实自动更新全链路/.test(releaseHtml)
  && /手机-PC 配对修复已包含/.test(releaseHtml)
  && /Android 真机：升级\/配对等已验收，自动更新未测/.test(releaseHtml)
  && /Linux 真机未验收/.test(releaseHtml) && /配对安全未验收/.test(releaseHtml),
  '发布中心写明自动更新已启用、alpha.2 只提示、配对修复已包含、Android 手动升级/配对功能已验收与自动更新未验收边界');
check(/当前 alpha 3 已启用自动更新/.test(html)
  && /当前 alpha 3 三端均已内置更新配置/.test(html)
  && /plat\.n4\.t/.test(html)
  && /Current alpha 3 has auto-update enabled/i.test(i18nSrc)
  && /Current alpha 3 bundles the update config/i.test(i18nSrc),
  '首页中英文与平台矩阵说明当前 alpha 3 已启用三端自动更新');
check(/本版已启用自动更新/.test(platformsHtml)
  && /本版已内置更新配置并启用自动下载/.test(platformsHtml)
  && /自动下载暂存|下载暂存|不自动安装/.test(platformsHtml)
  && /alpha\.2 旧客户端只提示/.test(platformsHtml),
  '平台文档按本版与 alpha.2 旧客户端分别说明三端更新能力与边界');
check(!/Android 与 Linux 的更新清单配置尚未内置|两端的更新清单配置未随包内置|Android 与 Linux 目前没有内置更新清单配置|下一版（alpha\.3，源码已实现、尚未发布）/.test(html + releaseHtml + i18nSrc + docsAll),
  '全站不再保留“Android/Linux 未内置配置/未发布下一版”的过期表述');
check(!/D:\\Dev\\|\.tmp[\\/]|ghp_[A-Za-z0-9]|sb_secret_|BEGIN PRIVATE KEY/.test(docsAll + loginHtml + auth + releaseHtml),
  '文档、发布中心与登录页不含本机路径、私钥或服务端密钥');

/* ------------------------------------------------------------------ */
info('\n== 2c. 代码签名政策、使用指南与 GitHub 入口 ==');

// SignPath Foundation 要求：首页与下载/发布页必须有可见的 "Code signing policy"、
// 固定署名、Authors / Reviewers / Approvers 三个角色，以及隐私说明链接。
check(/<h2[^>]*>\s*Code signing policy/.test(html) && /<h2[^>]*>\s*Code signing policy/.test(releaseHtml)
  && /<h3[^>]*>\s*Code signing policy/.test(updatesHtml),
  '首页、发布中心与更新文档都有可见的 Code signing policy 标题');
for (const [label, body, privacyHref, updatesHref] of SIGN_POLICY_PAGES) {
  const block = /<div class="sign-policy"[^>]*>([\s\S]*?)<\/div>/.exec(body)?.[1] || '';
  const blockText = visibleText(block);
  check(block.length > 0, `${label} 有代码签名政策区块`);
  check(blockText.includes(SIGN_ATTRIBUTION), `${label} 含 SignPath 固定署名`, SIGN_ATTRIBUTION);
  check(block.includes('href="https://about.signpath.io"') && block.includes('href="https://signpath.org"')
    && block.includes('href="https://signpath.org/terms.html"'), `${label} 的政策区块链接 SignPath.io、SignPath Foundation 与条款`);
  check(/Authors/.test(block) && /Reviewers/.test(block) && /Approvers/.test(block) && /@projectfangzhou/.test(block)
    && (block.match(/href="https:\/\/github\.com\/projectfangzhou"/g) || []).length >= 3,
    `${label} 列出 Authors / Reviewers / Approvers，三个角色都链接到 @projectfangzhou`);
  check(blockText.includes('单维护者项目') && blockText.includes('仓库所有者')
    && /尚未获得 SignPath Foundation 的批准/.test(blockText) && /尚未签名/.test(blockText),
    `${label} 如实说明单维护者现状与“尚未获批、尚未签名”`);
  check(block.includes(`href="${privacyHref}"`), `${label} 的政策区块链接隐私说明`, privacyHref);
  check(block.includes(`href="${updatesHref}"`), `${label} 的政策区块链接更新文档/政策锚点`, updatesHref);
  check(block.includes(`href="${REPO_HOME}"`) && /更新清单的 ECDSA P-256 签名只用于更新校验，不是安装包代码签名/.test(blockText),
    `${label} 的政策区块链接仓库并写清更新清单签名 ≠ 安装包代码签名`);
  check(new RegExp(`id="code-signing-policy"`).test(body), `${label} 有 #code-signing-policy 锚点`);
}
check(updatesHtml.includes('href="../index.html#code-signing-policy"') && updatesHtml.includes('href="../release/#code-signing-policy"'),
  '更新文档链接到产品站与发布中心的代码签名政策锚点');
check(updatesHtml.includes('href="privacy.html"') && guideHtml.includes('href="../index.html#code-signing-policy"')
  && guideHtml.includes('href="../release/#code-signing-policy"'),
  '更新文档与使用指南都能到达隐私说明与代码签名政策');
check(html.includes('href="#code-signing-policy"') && releaseHtml.includes('href="#code-signing-policy"')
  && updatesHtml.includes('href="#code-signing-policy"'),
  '首页下载区、发布中心导航与更新文档页脚都有政策锚点路由');
check(/已公布.*签名尚未生效|代码签名政策已公布，但签名尚未生效/.test(visibleText(html)) && /代码签名政策已公布，但签名尚未生效/.test(visibleText(releaseHtml))
  && /代码签名政策已公布，但签名尚未生效/.test(visibleText(platformsHtml)),
  '首页、发布中心与平台文档都写明“政策已公布但签名尚未生效”');
check(platformsHtml.includes('Code signing policy') && /没有数字代码签名/.test(platformsHtml),
  '平台文档保留未签名提示并提到代码签名政策');

// 使用指南：模板、章节、关键事实与入口。
const guideTopics = [
  ['先选对你的平台', /先选对你的平台/],
  ['下载与核对', /下载与核对/],
  ['安装与首次启动', /安装与首次启动/],
  ['配置模型', /配置模型/],
  ['日常使用', /日常使用/],
  ['账号、登录与同步', /账号、登录与同步/],
  ['更新', /<h2 id="update">更新<\/h2>/],
  ['常见故障排查', /常见故障排查/],
  ['数据与隐私', /数据与隐私/],
  ['获取帮助', /获取帮助/],
];
for (const [label, re] of guideTopics) check(re.test(guideHtml), `使用指南包含章节：${label}`);
for (const anchor of ['platform', 'download', 'install', 'model', 'daily', 'account', 'update', 'troubleshoot', 'privacy', 'help']) {
  check(new RegExp(`id="${anchor}"`).test(guideHtml) && guideHtml.includes(`href="#${anchor}"`), `使用指南目录锚点可用：#${anchor}`);
}
check(/仙灵  alpha 3/.test(guideHtml) && /最后更新 2027-01-01/.test(guideHtml), '使用指南标注当前版本与更新日期');
check(guideHtml.includes('fairy.log') && /%APPDATA%\\FairyAI\\audit/.test(guideHtml) && guideHtml.includes('projectark-xingyan@outlook.com')
  && /SmartScreen/.test(guideHtml) && /SHA-256/.test(guideHtml) && /Ollama/.test(guideHtml) && /Blender 3\.6\+/.test(guideHtml),
  '使用指南覆盖日志位置、联系邮箱、SmartScreen、SHA-256、Ollama 与 Blender 前提');
check(/控制中心 → 账号与同步/.test(guideText) && /\/login\//.test(guideHtml)
  && /WebDAV/.test(guideHtml) && /注册 → 收验证邮件 → 点链接回跳/.test(guideHtml)
  && /应用数据也尚未写入保险库/.test(guideHtml) && /新设备无法从存储导入保险库头/.test(guideHtml),
  '使用指南写清账号入口、/login/、真实邮箱范围与同步当前边界');
check(APPROVAL_RISKY_TOOLS.every((t) => guideHtml.includes(t)) && APPROVAL_LOW_RISK_TOOLS.every((t) => guideHtml.includes(t)),
  '使用指南列出与隐私说明一致的风险/低风险工具名单');
check(guideHtml.includes('Code signing policy') && /未签名/.test(guideHtml) && /更新清单签名 ≠ 安装包代码签名/.test(guideText),
  '使用指南写清未签名现状与更新清单签名边界');

// 使用指南的入口：首页（顶栏/首屏/页脚）、发布中心（顶栏/首屏/页脚）、文档中心。
check((html.match(/href="docs\/guide\.html"/g) || []).length >= 3, '首页在顶栏、首屏与页脚链接使用指南', `${(html.match(/href="docs\/guide\.html"/g) || []).length} 处`);
check((releaseHtml.match(/href="\.\.\/docs\/guide\.html"/g) || []).length >= 3, '发布中心在顶栏、首屏与页脚链接使用指南', `${(releaseHtml.match(/href="\.\.\/docs\/guide\.html"/g) || []).length} 处`);
check(docsHub.includes('href="guide.html"') && (guideHtml.includes('href="./"') || guideHtml.includes('href="../docs/"')), '文档中心与使用指南互相可达');

// GitHub 仓库首页入口（不是 Releases）：真实 anchor + rel="noopener"；原有 Releases 链接保留。
const repoHomePattern = new RegExp(`<a[^>]*href="${REPO_HOME.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}"[^>]*rel="noopener"`);
check(repoHomePattern.test(html) && repoHomePattern.test(releaseHtml) && repoHomePattern.test(docsHub)
  && repoHomePattern.test(guideHtml) && repoHomePattern.test(loginHtml),
  '首页、发布中心、文档中心、使用指南与登录页都有指向 GitHub 仓库首页的真实链接（rel="noopener"）');
check(html.includes(REPO_RELEASES) && releaseHtml.includes(REPO_RELEASES), 'GitHub Releases 链接保留（未被仓库首页替换）');
check(/class="tools-gh"[\s\S]{0,700}?<svg class="gh-mark"[^>]*aria-hidden="true"/.test(html)
  && /class="tools-gh"[\s\S]{0,700}?<svg class="gh-mark"[^>]*aria-hidden="true"/.test(releaseHtml)
  && /class="tools-gh"[\s\S]{0,700}?<svg class="gh-mark"[^>]*aria-hidden="true"/.test(guideHtml),
  '顶栏 GitHub 按钮带装饰性 SVG 标记（aria-hidden）');
const newEnKeys = ['nav.guide', 'tools.github', 'tools.github.label', 'hero.cta3', 'foot.guide', 'foot.repo', 'foot.signing', 'dl.signing',
  'faq.q9', 'faq.a9', 'faq.a9.link', 'sign.tag', 'sign.h2', 'sign.state', 'sign.intro', 'sign.attrib.zh', 'sign.status.h', 'sign.status.p',
  'sign.roles.h', 'sign.roles.intro', 'sign.role.authors', 'sign.role.reviewers', 'sign.role.approvers', 'sign.manifest',
  'sign.link.privacy', 'sign.link.updates', 'sign.link.release', 'sign.link.repo', 'sign.link.terms', 'sign.after'];
const missingNewEn = newEnKeys.filter((key) => typeof en[key] !== 'string' || !en[key].trim());
check(missingNewEn.length === 0, '新增的指南、GitHub 与代码签名政策英文键齐全', missingNewEn.join(', ') || `${newEnKeys.length} 个键`);
check(/Code signing policy/.test(en['sign.h2'] + en['sign.tag']) && /SignPath Foundation/.test(en['sign.intro'])
  && /SignPath Foundation/.test(en['sign.link.terms']) && /single-maintainer/.test(en['sign.roles.intro']),
  '英文代码签名政策文案保留 SignPath Foundation 与单维护者事实');

// 站内相对链接与页内锚点：文档/登录页上线前必须自洽，不能出现死链。
const docLinkSources = ['index.html', 'release/index.html', 'login/index.html', 'docs/index.html', ...Object.keys(docPages)];
const htmlIds = new Map(await Promise.all(docLinkSources.map(async (name) => {
  const body = name === 'index.html' ? html : name === 'release/index.html' ? releaseHtml : name === 'login/index.html' ? loginHtml
    : name === 'docs/index.html' ? docsHub : docPages[name];
  return [name, new Set([...body.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1]))];
})));
const brokenLocal = [];
let localLinkCount = 0;
for (const name of docLinkSources) {
  const body = name === 'index.html' ? html : name === 'release/index.html' ? releaseHtml : name === 'login/index.html' ? loginHtml
    : name === 'docs/index.html' ? docsHub : docPages[name];
  for (const match of body.matchAll(/(?:href|src)="([^"]+)"/g)) {
    const raw = match[1];
    if (/^(https?:|mailto:|data:|javascript:)/i.test(raw)) continue;
    localLinkCount += 1;
    const [beforeHash, hash] = raw.split('#');
    const pathPart = beforeHash.split('?')[0];
    let target;
    if (pathPart === '') target = name;
    else if (pathPart.endsWith('/')) target = (name.includes('/') ? name.slice(0, name.lastIndexOf('/') + 1) : '') + pathPart + 'index.html';
    else target = (name.includes('/') ? name.slice(0, name.lastIndexOf('/') + 1) : '') + pathPart;
    target = target.replace(/^\.\//, '').replace(/\/\.\//g, '/');
    const normalized = [];
    for (const part of target.split('/')) {
      if (part === '..') normalized.pop();
      else if (part && part !== '.') normalized.push(part);
    }
    const resolved = normalized.join('/');
    let ok = true;
    try { await access(join(here, resolved)); } catch { ok = false; }
    if (ok && hash && resolved.endsWith('.html')) {
      const ids = htmlIds.get(resolved);
      if (!ids || !ids.has(hash)) ok = false;
    }
    if (!ok) brokenLocal.push(`${name} → ${raw}`);
  }
}
check(brokenLocal.length === 0, '文档、登录页、发布中心与首页的站内链接和锚点全部可达', `${localLinkCount} 个本地链接` + (brokenLocal.length ? `；坏链：${brokenLocal.join(' | ')}` : ''));

/* ------------------------------------------------------------------ */
info('\n== 3. 赞助邮箱与付款关键字 ==');

const siteFiles = {
  'index.html': html, 'site.css': css, 'app.js': app, 'auth.js': auth, 'i18n.js': i18nSrc,
  'release/index.html': releaseHtml, 'login/index.html': loginHtml,
  'docs/index.html': docsHub, 'docs/guide.html': guideHtml, 'docs/privacy.html': privacyHtml, 'docs/account-sync.html': accountSyncHtml,
  'docs/updates.html': updatesHtml, 'docs/platforms.html': platformsHtml,
};
const email = 'projectark-xingyan@outlook.com';
const emailHits = Object.fromEntries(Object.entries(siteFiles).map(([name, body]) => [name, body.split(email).length - 1]));
check(emailHits['index.html'] > 0, '赞助邮箱出现在页面上', `${emailHits['index.html']} 处`);
check(emailHits['docs/privacy.html'] > 0 && emailHits['docs/account-sync.html'] > 0, '隐私与账号文档给出账号注销/联系邮箱',
  `privacy ${emailHits['docs/privacy.html']} 处 / account-sync ${emailHits['docs/account-sync.html']} 处`);
check(/mailto:projectark-xingyan@outlook\.com/.test(html), '邮箱是可点击的 mailto 链接');

const banned = [
  [/\bpay(?:pal|ment|ments|ing)?\b/i, 'pay / payment'],
  [/\bcheckout\b/i, 'checkout'],
  [/\bbuy\b/i, 'buy'],
  [/\bpurchase\b/i, 'purchase'],
  [/\bshopping\b/i, 'shopping'],
  [/支付宝/, '支付宝'],
  [/微信支付/, '微信支付'],
  [/收款码/, '收款码'],
  [/付款码/, '付款码'],
];
const bannedHits = [];
for (const [name, body] of Object.entries(siteFiles)) {
  for (const [re, label] of banned) {
    const m = body.match(re);
    if (m) bannedHits.push(`${name}: ${label} → "${m[0]}"`);
  }
}
check(bannedHits.length === 0, '没有付款相关关键字', bannedHits.join(' | ') || `已扫描 ${Object.keys(siteFiles).length} 个文件`);
check(!/(src|url\()\s*=?\s*["']?https?:\/\//i.test(html + loginHtml + docsAll + css + docsCss),
  '不加载任何外部资源（无 CDN / 外部字体 / 分析脚本）');

/* ------------------------------------------------------------------ */
info('\n== 4. 能力状态标注 ==');

const STATES = ['shipped', 'experimental', 'planned'];

// 轻量元素扫描：只为知道「谁是谁的后代」，够用且不引依赖
const VOID = new Set(['area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'source', 'track', 'wbr']);
const openElements = [];
const entryNodes = [];
const statusNodes = [];
const stampNodes = [];

for (const m of html.matchAll(/<(\/?)([a-zA-Z][a-zA-Z0-9]*)((?:[^>"']|"[^"]*"|'[^']*')*?)(\/?)>/g)) {
  const [, closing, rawName, attrs, selfClose] = m;
  const name = rawName.toLowerCase();
  if (closing) {
    for (let i = openElements.length - 1; i >= 0; i -= 1) {
      if (openElements[i].name === name) {
        openElements.length = i;
        break;
      }
    }
    continue;
  }
  const node = { name, attrs, ancestors: openElements.slice() };
  if (/\sdata-entry\b/.test(attrs)) entryNodes.push(node);
  const status = /data-status="([^"]+)"/.exec(attrs);
  if (status) {
    node.status = status[1];
    statusNodes.push(node);
  }
  const state = /data-state="([^"]+)"/.exec(attrs);
  if (state && /class="stamp/.test(attrs)) {
    node.state = state[1];
    stampNodes.push(node);
  }
  if (!selfClose && !VOID.has(name)) openElements.push(node);
}

const descendants = (list, parent) => list.filter((node) => node.ancestors.includes(parent));

// 台账行把 data-entry 与 data-status 放同一个元素上，平台矩阵放在单元格上，两种都要算
const statusWithin = (entry) => [...(entry.status ? [entry] : []), ...descendants(statusNodes, entry)];
const entryReport = entryNodes.map((entry) => ({ entry, inside: statusWithin(entry) }));
const entriesWithout = entryReport.filter((r) => r.inside.length !== 1);
const entryStates = entryReport.map((r) => r.inside[0]?.status);
const badStatus = statusNodes.filter((s) => !STATES.includes(s.status)).map((s) => s.status);
const stampMismatch = statusNodes
  .filter((s) => {
    const inside = descendants(stampNodes, s);
    return inside.length !== 1 || inside[0].state !== s.status;
  })
  .map((s) => `${s.status} → ${descendants(stampNodes, s).map((x) => x.state).join('/') || '无印章'}`);

const count = (list, s) => list.filter((x) => x === s).length;

info(`  能力条目 data-entry ${entryNodes.length} 个；状态标记 data-status ${statusNodes.length} 个；可见印章 ${stampNodes.length} 个（其中 ${stampNodes.length - statusNodes.length} 个是图例/阶段/横幅）`);
check(entriesWithout.length === 0, '每个能力条目带且只带一个状态', entriesWithout.length ? `${entriesWithout.length} 条不合格` : `${entryNodes.length}/${entryNodes.length}`);
check(badStatus.length === 0, '状态值只有 shipped / experimental / planned', badStatus.join(', ') || 'n/a');
check(stampMismatch.length === 0, '标记的圆点与文字跟状态一一对应', stampMismatch.join(' | ') || 'n/a');

info('  能力条目分类：');
for (const s of STATES) info(`    ${s.padEnd(13)} ${count(entryStates, s)} 条`);
info('  全部状态标记（含平台矩阵单元格）：');
for (const s of STATES) info(`    ${s.padEnd(13)} ${count(statusNodes.map((x) => x.status), s)} 个`);
// 能力台账与平台矩阵共用同一套状态值；Android 本机屏幕操作改为“实验中”后，
// “规划中”仍由平台矩阵的 Linux / Sandbox E 等单元格承担，因此按整页状态标记核对三种状态都被用到。
const statusStates = statusNodes.map((x) => x.status);
check(entryNodes.length > 0 && STATES.every((s) => count(statusStates, s) > 0), '三种状态都真的被用到（台账或平台矩阵）');

for (const k of ['status.shipped', 'status.experimental', 'status.planned']) {
  check(typeof en[k] === 'string' && en[k].trim().length > 0, `状态文案有英文：${k}`, en[k]);
}

/* ------------------------------------------------------------------ */
info('\n== 5. 对比度（WCAG 2.1 相对亮度） ==');

const tokens = Object.fromEntries([...css.matchAll(/--([a-z-]+):\s*(#[0-9a-fA-F]{6})/g)].map((m) => [m[1], m[2].toLowerCase()]));
const lum = (hex) => {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255);
  const channel = (v) => (v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4));
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
};
const ratio = (fg, bg) => {
  const [a, b] = [lum(fg), lum(bg)].sort((x, y) => y - x);
  return (a + 0.05) / (b + 0.05);
};

const pairs = [
  ['正文 / 纸背景', tokens.ink, tokens.paper],
  ['正文 / 面板背景', tokens.ink, tokens.surface],
  ['次要文本 / 纸背景', tokens.muted, tokens.paper],
  ['次要文本 / 面板背景', tokens.muted, tokens.surface],
  ['正文 / 深色带头部', tokens['band-ink'], tokens.band],
  ['次要文本 / 深色带头部', tokens['band-muted'], tokens.band],
  ['强调色（链接）/ 纸背景', tokens.accent, tokens.paper],
  ['强调色（链接）/ 面板背景', tokens.accent, tokens.surface],
  ['深色区强调文本 / 带头部', tokens.bright, tokens.band],
];

for (const [label, fg, bg] of pairs) {
  if (!fg || !bg) {
    check(false, label, '缺色值');
    continue;
  }
  check(ratio(fg, bg) >= 4.5, label, `${fg} on ${bg} = ${ratio(fg, bg).toFixed(2)}:1`);
}

// 非文本对比（焦点环）：WCAG 2.1 SC 1.4.11 要求 ≥ 3:1
info('  焦点环（非文本，阈值 3:1）：');
for (const [label, fg, bg] of [
  ['焦点环 / 纸背景', tokens.focus, tokens.paper],
  ['焦点环 / 深色带头部', tokens['focus-band'], tokens.band],
]) {
  check(ratio(fg, bg) >= 3, label, `${fg} on ${bg} = ${ratio(fg, bg).toFixed(2)}:1`);
}

/* ------------------------------------------------------------------ */
info('\n== 6. 体量与其它 ==');

const zhChars = textPairs.reduce((n, [, t]) => n + t.trim().length, 0) + ariaNodes.reduce((n, a) => n + a.label.trim().length, 0);
const enChars = Object.values(en).reduce((n, v) => n + v.trim().length, 0);
info(`  中文 ${zhChars} 字符 / ${zhKeys.size} 条`);
info(`  英文 ${enChars} 字符 / ${enKeys.size} 条`);
info(`  英文/中文字符比 ${(enChars / zhChars).toFixed(2)}（中文信息密度高，同一份内容 2–3.5 属正常）`);
check(enChars > 0 && zhChars > 0, '两种语言都有实际内容');

check(/<html lang="zh-CN"[\s>]/.test(html), '默认 language 标记为 zh-CN');
check(/<meta name="viewport"[^>]*width=device-width/.test(html), 'viewport 已声明（移动端布局）');
check(/class="skip"[^>]*href="#main"/.test(html) && ids.has('main'), '有 skip link 且指向真实 id');
check((html.match(/data-lang="(zh|en)"/g) || []).length === 2, '语言切换是两个真实按钮');
check(/aria-pressed/.test(html), '语言按钮有 aria-pressed 状态');
check((css.match(/prefers-reduced-motion/g) || []).length >= 2, 'prefers-reduced-motion 有对应规则', `${(css.match(/prefers-reduced-motion/g) || []).length} 处`);
check(/animation-duration:\s*\.001ms !important/.test(css), '减少动效时取消动画与过渡');
check(/:focus-visible\s*\{[\s\S]{0,160}outline:/.test(css), '有可见 focus 环');
check(/localStorage/.test(app) && /navigator\.languages/.test(app), '语言选择存 localStorage 且默认跟随浏览器语言');
check(/max-width: 620px/.test(css), '有移动端断点');
check(/localStorage/.test(loginJs) && /navigator\.languages/.test(loginJs), '登录页沿用同一语言选择与浏览器语言默认值');
check(/@media \(max-width: 980px\)/.test(docsCss) && /\.docs-nav/.test(docsCss) && /\.docs-side/.test(docsCss),
  '文档页在窄屏把侧栏改为顶部导航');
check(/prefers-reduced-motion/.test(docsCss) && /prefers-reduced-motion/.test(css), '文档与产品站都尊重减少动效设置');

const bytes = Object.fromEntries(await Promise.all(
  Object.keys(siteFiles).map(async (name) => [name, Buffer.byteLength(await read(name), 'utf8')])
));
info('\n  文件体量：');
for (const [name, size] of Object.entries(bytes)) info(`    ${name.padEnd(12)} ${size} B`);
info(`    合计         ${Object.values(bytes).reduce((a, b) => a + b, 0)} B`);

/* ------------------------------------------------------------------ */
info('');
if (failures.length) {
  console.log(`✗ 自检未通过：${failures.length} 项失败`);
  for (const f of failures) console.log(`   - ${f}`);
  process.exit(1);
}
console.log('✓ 自检全部通过');
