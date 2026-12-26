// 仙灵 FairyAI · 独立登录页：页面语言切换 + 启动账号认证。
// 语言选择与首页共用同一个 localStorage 键（fairyai-site-lang）；中文快照取自 login/index.html，
// 英文来自 i18n.js。认证逻辑全部在 ../auth.js，这里只负责把当前语言与语言切换事件接过去。

import { I18N } from '../i18n.js?v=20261226-1';
import { initAuth } from '../auth.js?v=20261226-1';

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

const afterLanguage = [];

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

  for (const callback of afterLanguage) callback(lang);
}

for (const button of document.querySelectorAll('[data-lang]')) {
  button.addEventListener('click', () => {
    const lang = button.dataset.lang === 'en' ? 'en' : 'zh';
    applyLang(lang);
    saveLang(lang);
  });
}

applyLang(preferredLang());

// 认证模块只在存在 #auth-form 时初始化；语言切换时由它重渲染模式与状态消息。
initAuth({
  currentLang,
  subscribeLanguage: (callback) => { afterLanguage.push(callback); }
});
