// 仙灵产品站 · 语言切换。
// 中文是 index.html 里的原文，脚本先把它们抓成快照，再按需换成英文；切回中文时还原快照。
// 选择存在 localStorage，首次访问跟随浏览器语言。

import { I18N } from './i18n.js';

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
}

for (const button of document.querySelectorAll('[data-lang]')) {
  button.addEventListener('click', () => {
    const lang = button.dataset.lang === 'en' ? 'en' : 'zh';
    applyLang(lang);
    saveLang(lang);
  });
}

applyLang(preferredLang());
