#!/usr/bin/env node
// 仙灵产品站自检。不引第三方依赖：只读文件 + 静态分析。
// 用法： node check.mjs   （在 site/ 目录下运行，退出码 0 表示全部通过）

import { readFile } from 'node:fs/promises';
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
info('\n== 2. 锚点与发布中心链接 ==');

const ids = new Set([...html.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1]));
const anchors = [...new Set([...html.matchAll(/href="#([^"]+)"/g)].map((m) => m[1]))];
const brokenAnchors = anchors.filter((a) => !ids.has(a));
info(`  页内 id ${ids.size} 个，页内锚点 ${anchors.length} 个：${anchors.map((a) => '#' + a).join(' ')}`);
check(brokenAnchors.length === 0, '所有 #锚点都有对应 id', brokenAnchors.join(', ') || 'n/a');

const releaseLinks = [...new Set([...html.matchAll(/data-release-center[^>]*href="([^"]+)"/g)].map((m) => m[1]))];
const releaseHrefCount = [...html.matchAll(/data-release-center/g)].length;
info(`  data-release-center 链接 ${releaseHrefCount} 处，去重后 ${releaseLinks.length} 个地址`);
check(releaseLinks.length === 1 && releaseHrefCount >= 2, '全站只指向一个发布中心地址', releaseLinks[0] || '(无)');

let releaseUrl = null;
try {
  releaseUrl = new URL(releaseLinks[0]);
} catch {
  /* 由下面的断言报出 */
}
check(!!releaseUrl && releaseUrl.protocol === 'https:', '发布中心地址是 https', releaseUrl ? releaseUrl.href : '(无法解析)');
check(!!releaseUrl && !/\.(exe|apk|msi|zip)$/i.test(releaseUrl.pathname), '产品站不直链安装包（不复制下载流程）', releaseUrl ? releaseUrl.pathname : 'n/a');

// 与发布中心源码一致：锚点要真的存在于 D:\Dev\index.html，接口路径要真的存在于 D:\Dev\site.js
let centerHtml = '';
let centerJs = '';
try {
  centerHtml = await readFile('D:/Dev/index.html', 'utf8');
  centerJs = await readFile('D:/Dev/site.js', 'utf8');
} catch (error) {
  info(`  ! 读不到发布中心源码：${error.message}`);
}
if (centerHtml && releaseUrl) {
  const fragment = releaseUrl.hash.replace('#', '');
  const centerIds = new Set([...centerHtml.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1]));
  check(centerIds.has(fragment), `发布中心源码确有 #${fragment} 这个分区`, `${centerIds.size} 个 id`);
  check(centerJs.includes('/api/releases'), '发布中心 site.js 确有 /api/releases 接口', '一致');
  check(releaseUrl.origin === 'https://projectark-fairy.de5.net', '域名取自项目自有 zone', releaseUrl.origin);
}

const accountLinks = [...new Set([...html.matchAll(/data-account-portal[^>]*href="([^"]+)"/g)].map((m) => m[1]))];
check(accountLinks.length === 1, '只有一个账号门户入口', accountLinks[0] || '(无)');
const portalBadges = (html.match(/data-account-portal[\s\S]{0,400}?data-i18n="status\.(shipped|experimental|planned)"/g) || []).length;
check(portalBadges >= 1, '账号门户带状态标注', `${portalBadges} 处`);
check(/账号门户：入口在这里，状态是未启用/.test(html) && /account portal: the entry point is here, the status is not live/i.test(i18nSrc), '账号门户状态写明“未启用”');

/* ------------------------------------------------------------------ */
info('\n== 3. 赞助邮箱与付款关键字 ==');

const siteFiles = { 'index.html': html, 'site.css': css, 'app.js': app, 'i18n.js': i18nSrc };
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

check(/<html lang="zh-CN">/.test(html), '默认 language 标记为 zh-CN');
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
