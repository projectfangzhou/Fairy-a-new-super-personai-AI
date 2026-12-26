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
const i18nSrc = await read('i18n.js');
const releaseHtml = await read('release/index.html');
const updateManifestSrc = await read('update-manifest.json');

// i18n.js 是 ESM，用 data: URL 直接导入，避免写临时文件
const i18nModule = await import('data:text/javascript;base64,' + Buffer.from(i18nSrc, 'utf8').toString('base64'));
const en = i18nModule.I18N.en;

/* ------------------------------------------------------------------ */
info('\n== 1. 双语键集合 ==');

// 本站所有 data-i18n 元素内部都是纯文本，可以直接取文本
const textPairs = [...html.matchAll(/<[a-zA-Z][^>]*\sdata-i18n="([^"]+)"[^>]*>([^<]*)</g)]
  .map((m) => [m[1], m[2]]);

// aria 文案用同一套键
const tags = [...html.matchAll(/<[a-zA-Z][^>]*>/g)].map((m) => m[0]);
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
check(releaseHtml.includes('发布中心') && releaseHtml.includes('v3.0.0-alpha.1'), '发布中心页面存在且对应当前版本');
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

const releaseVersion = /data-release-version>([^<]+)</.exec(html)?.[1] || '';
check(/^v\d/.test(releaseVersion) && !!releasePageUrl && releasePageUrl.pathname.endsWith('/' + releaseVersion)
  && parsedDownloads.every((u) => u && u.pathname.includes('/releases/download/' + releaseVersion + '/')),
  '下载地址、发布页与页面版本一致', releaseVersion || '(无)');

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
check(releases.every((release) => 'v' + release.version === releaseVersion), '清单条目版本与页面版本一致', releaseVersion);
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
const unpublished = assetList.filter((name) => !buildSrc.includes(name));
check(unpublished.length === 0, 'build.mjs 会发布全部图标与分享资源', unpublished.join(', ') || 'n/a');
const requiredPublic = ['_headers', 'update-manifest.json', 'release/index.html'];
const missingPublic = requiredPublic.filter((name) => !buildSrc.includes(name));
check(missingPublic.length === 0, 'build.mjs 会发布缓存规则、更新清单与发布中心', missingPublic.join(', ') || requiredPublic.join(', '));
check(/_headers/.test(buildSrc) && /max-age=0, must-revalidate/.test(await read('_headers')) && /\/release\/index\.html/.test(await read('_headers')),
  '缓存规则让 HTML/CSS/JS/清单在部署后立即重新校验');
const manifest = JSON.parse(await read('site.webmanifest'));
check(Array.isArray(manifest.icons) && manifest.icons.length === 2
  && manifest.icons.every((icon) => /\.png$/.test(icon.src) && icon.sizes), 'webmanifest 声明了 192 与 512 图标');
check(/rel="icon" href="favicon\.ico"/.test(html) && /rel="apple-touch-icon"/.test(html)
  && /rel="manifest"/.test(html) && /property="og:image"/.test(html), 'favicon / apple-touch-icon / manifest / og:image 均已声明');

check(/id="download"/.test(html) && /id="account"/.test(html), '页面含下载区与账号区', '#download #account');
check(/id="auth-form"/.test(html), '账号门户包含认证表单', 'auth-form');
const authActions = [...new Set([...html.matchAll(/data-auth-action="([^"]+)"/g)].map((m) => m[1]))];
check(['signin', 'signup', 'reset', 'resend', 'signout', 'cancel-recovery'].every((a) => authActions.includes(a)),
  '账号门户包含登录、注册、重置、重发验证、注销与取消恢复操作', authActions.join(' / '));
check(/id="auth-signed"/.test(html) && /id="auth-status"/.test(html) && /id="auth-verified-badge"/.test(html),
  '账号门户包含已登录状态、验证标记与状态播报');
check(/Supabase Auth|认证服务/.test(html + i18nSrc), '账号门户说明认证服务已接入');
check(/控制中心/.test(html) && /Control Center/.test(i18nSrc), '页面写清网页与桌面端共用账号的入口');
check(/projectark-fairy\.de5\.net/.test(app), '网页账号跳转回固定站点地址', 'AUTH_REDIRECT');
check(/localStorage\.getItem\(SESSION_KEY\)/.test(app) && /sessionStorage\.getItem\(SESSION_KEY\)/.test(app),
  '账号会话保存在浏览器，并迁移旧的 sessionStorage 会话');

/* ------------------------------------------------------------------ */
info('\n== 3. 赞助邮箱与付款关键字 ==');

const siteFiles = { 'index.html': html, 'site.css': css, 'app.js': app, 'i18n.js': i18nSrc, 'release/index.html': releaseHtml };
const email = 'projectark-xingyan@outlook.com';
const emailHits = Object.fromEntries(Object.entries(siteFiles).map(([name, body]) => [name, body.split(email).length - 1]));
check(emailHits['index.html'] > 0, '赞助邮箱出现在页面上', `${emailHits['index.html']} 处`);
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
check(!/(src|url\()\s*=?\s*["']?https?:\/\//i.test(html + css), '不加载任何外部资源（无 CDN / 外部字体）');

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
check(entryNodes.length > 0 && STATES.every((s) => count(entryStates, s) > 0), '三种状态都真的被用到');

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
