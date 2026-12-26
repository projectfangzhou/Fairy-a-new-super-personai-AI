// 仙灵产品站：语言切换 + 旧邮件回跳兼容 + 下载校验和复制。
// 认证逻辑在独立登录页（site/auth.js + site/login/），首页不加载、也不发起任何认证请求。
// 中文是 index.html 里的原文，脚本先把它们抓成快照，再按需换成英文；切回中文时还原快照。
// 选择存在 localStorage，首次访问跟随浏览器语言。

import { I18N } from './i18n.js?v=20261226-1';

// ---------------------------------------------------------------------------
// 旧邮件回跳兼容（Supabase 隐式流程）。
// 邮件链接可能仍然回到站点根路径：`#access_token=…&type=recovery`、`#error=…`，
// 或 `?error=…&error_code=…&error_description=…`。首页没有认证表单，这里把它们
// 原样转发到独立登录页（保留 query 与 hash），由 login/ 侧处理；用 replace 不堆历史。
// 只认认证参数，`#download`、`#account` 这类正常锚点不受影响。

const AUTH_HASH_KEYS = ['access_token', 'error', 'error_description', 'error_code'];
const AUTH_QUERY_KEYS = ['error', 'error_description', 'error_code'];

function forwardLegacyAuthCallback() {
  if (document.querySelector('#auth-form')) return false;
  const hash = new URLSearchParams(location.hash.slice(1));
  const query = new URLSearchParams(location.search);
  const hasAuthHash = AUTH_HASH_KEYS.some((key) => hash.has(key));
  const hasAuthQuery = AUTH_QUERY_KEYS.some((key) => query.has(key));
  if (!hasAuthHash && !hasAuthQuery) return false;
  const target = new URL('login/', location.href);
  target.search = location.search;
  target.hash = location.hash;
  location.replace(target.pathname + target.search + target.hash);
  return true;
}

forwardLegacyAuthCallback();

const STORAGE_KEY = 'fairyai-site-lang';
const TEXT_SELECTOR = '[data-i18n]';
const ARIA_SELECTOR = '[data-i18n-aria]';

const zhText = new Map();
const zhAria = new Map();

for (const el of document.querySelectorAll(TEXT_SELECTOR)) {
  zhText.set(el.getAttribute('data-i18n'), el.textContent);
}
for (const el of document.querySelectorAll(ARIA_SELECTOR)) {
  zhAria.set(el.getAttribute('data-i18n-aria'), el.getAttribute('aria-label') || '');
}

let afterLanguage = null;

function storedLang() {
  try {
    const value = localStorage.getItem(STORAGE_KEY);
    return value === 'zh' || value === 'en' ? value : null;
  } catch {
    return null;
  }
}

function saveLang(lang) {
  try {
    localStorage.setItem(STORAGE_KEY, lang);
  } catch {
    /* 存储被禁用时仍然切换，只是记不住 */
  }
}

function preferredLang() {
  const stored = storedLang();
  if (stored) return stored;
  const tags = navigator.languages && navigator.languages.length ? navigator.languages : [navigator.language || ''];
  return tags.some((tag) => /^zh/i.test(tag)) ? 'zh' : 'en';
}

function currentLang() {
  return document.documentElement.lang === 'en' ? 'en' : 'zh';
}

function applyLang(lang) {
  const dict = lang === 'en' ? I18N.en : null;

  for (const el of document.querySelectorAll(TEXT_SELECTOR)) {
    const key = el.getAttribute('data-i18n');
    const value = dict ? dict[key] : zhText.get(key);
    if (typeof value === 'string' && value.length) {
      el.textContent = value;
    } else if (dict) {
      console.warn('[i18n] 缺少英文文案：', key);
    }
  }

  for (const el of document.querySelectorAll(ARIA_SELECTOR)) {
    const key = el.getAttribute('data-i18n-aria');
    const value = dict ? dict[key] : zhAria.get(key);
    if (typeof value === 'string' && value.length) {
      el.setAttribute('aria-label', value);
    }
  }

  document.documentElement.lang = lang === 'zh' ? 'zh-CN' : 'en';

  for (const button of document.querySelectorAll('[data-lang]')) {
    button.setAttribute('aria-pressed', String(button.dataset.lang === lang));
  }

  afterLanguage?.(lang);
}

for (const button of document.querySelectorAll('[data-lang]')) {
  button.addEventListener('click', () => {
    const lang = button.dataset.lang === 'en' ? 'en' : 'zh';
    applyLang(lang);
    saveLang(lang);
  });
}

applyLang(preferredLang());

// ---------------------------------------------------------------------------
// 下载区：SHA-256 复制。按钮的文案跟着站点语言走，反馈放在按钮旁边，
// 不改按钮宽度；剪贴板不可用时退回选中文本，让用户自己复制。

const COPY_TEXT = {
  zh: { done: '已复制 SHA-256。', failed: '复制失败，请在选中后按 Ctrl+C。' },
  en: { done: 'SHA-256 copied.', failed: 'Copy failed. Press Ctrl+C with the text selected.' }
};

document.addEventListener('click', async (event) => {
  const button = event.target instanceof Element ? event.target.closest('[data-copy-target]') : null;
  if (!button) return;
  const target = document.getElementById(button.dataset.copyTarget);
  if (!target) return;
  const text = (target.textContent || '').trim();
  const scope = button.closest('.download-actions');
  const status = scope ? scope.querySelector('[data-copy-status]') : null;
  let ok = false;
  try {
    await navigator.clipboard.writeText(text);
    ok = true;
  } catch {
    try {
      const range = document.createRange();
      range.selectNodeContents(target);
      const selection = window.getSelection();
      selection.removeAllRanges();
      selection.addRange(range);
      ok = document.execCommand('copy');
    } catch {
      ok = false;
    }
  }
  if (status) {
    const copy = COPY_TEXT[currentLang()];
    status.textContent = ok ? copy.done : copy.failed;
    clearTimeout(status._timer);
    status._timer = setTimeout(() => { status.textContent = ''; }, 3200);
  }
});
