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

const SUPABASE_URL = 'https://vsqczgvirrundhxeuhoo.supabase.co';
const SUPABASE_PUBLISHABLE_KEY = 'sb_publishable_aYhTwcTxy4omqEe3RaMJbA_7DRUDdFs';
const authForm = document.querySelector('#auth-form');
const authStatus = document.querySelector('#auth-status');
const emailInput = document.querySelector('#auth-email');
const passwordInput = document.querySelector('#auth-password');
function authMessage(message) { if (authStatus) authStatus.textContent = message; }
async function authRequest(path, options = {}) {
  const response = await fetch(`${SUPABASE_URL}/auth/v1${path}`, { ...options, headers: { apikey: SUPABASE_PUBLISHABLE_KEY, 'Content-Type': 'application/json', ...(options.headers || {}) } });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(body.msg || body.error_description || body.message || `HTTP ${response.status}`);
  return body;
}
async function checkAuthSettings() { try { const data = await authRequest('/settings'); authMessage(data.external?.email ? '认证服务可用。邮箱注册已启用，请完成邮箱验证。' : '认证服务可用；邮箱注册设置请在 Supabase 控制台确认。'); } catch (error) { authMessage(`认证服务暂不可用：${error.message}`); } }
const SESSION_KEY = 'fairyai-auth-session';
let session = null;
let refreshing = null;
let recovery = false;
let busy = false;
try { session = JSON.parse(sessionStorage.getItem(SESSION_KEY) || 'null'); } catch { /* Session storage may be disabled. */ }
function saveSession(data) {
  session = data?.access_token ? { access_token: data.access_token, refresh_token: data.refresh_token, expires_at: data.expires_at || Math.floor(Date.now() / 1000) + (data.expires_in || 3600) } : null;
  try { sessionStorage.removeItem('fairyai-auth-token'); if (session) sessionStorage.setItem(SESSION_KEY, JSON.stringify(session)); else sessionStorage.removeItem(SESSION_KEY); } catch { /* Keep this tab's session in memory. */ }
}
async function refreshSession() {
  if (!session) throw new Error('请先登录。');
  if (session.expires_at > Date.now() / 1000 + 60) return session;
  if (!refreshing) refreshing = authRequest('/token?grant_type=refresh_token', { method: 'POST', body: JSON.stringify({ refresh_token: session.refresh_token }) }).then(data => { saveSession(data); return session; }).catch(error => { saveSession(null); throw error; }).finally(() => { refreshing = null; });
  return refreshing;
}
async function runAuth(action) {
  if (busy) return;
  if (['signin', 'signup'].includes(action) && !authForm.reportValidity()) return;
  if (action === 'reset' && !emailInput.reportValidity()) return;
  busy = true;
  const buttons = [...authForm.querySelectorAll('button')];
  buttons.forEach(button => { button.disabled = true; });
  try {
    if (action === 'signup') {
      const data = await authRequest(`/signup?redirect_to=${encodeURIComponent(location.origin + location.pathname)}`, { method: 'POST', body: JSON.stringify({ email: emailInput.value.trim(), password: passwordInput.value }) });
      if (data.access_token) saveSession(data);
      authMessage(data.access_token ? '注册成功，已登录。' : '请求已提交；若该邮箱可注册，请检查验证邮件。发送次数受服务限流约束。');
    } else if (action === 'signin' && recovery) {
      const current = await refreshSession();
      await authRequest('/user', { method: 'PUT', headers: { Authorization: `Bearer ${current.access_token}` }, body: JSON.stringify({ password: passwordInput.value }) });
      recovery = false;
      emailInput.required = true;
      authMessage('新密码已保存。请注销后用新密码登录。');
    } else if (action === 'signin') {
      saveSession(await authRequest('/token?grant_type=password', { method: 'POST', body: JSON.stringify({ email: emailInput.value.trim(), password: passwordInput.value }) }));
      authMessage('登录成功。登录不会读取或解密你的会话。');
    } else if (action === 'reset') {
      await authRequest(`/recover?redirect_to=${encodeURIComponent(location.origin + location.pathname)}`, { method: 'POST', body: JSON.stringify({ email: emailInput.value.trim() }) });
      authMessage('若邮箱存在，将收到重置邮件；打开邮件回到此页后输入新密码并点击登录完成重置。');
    } else if (action === 'signout') {
      try { if (session) { const current = await refreshSession(); await authRequest('/logout', { method: 'POST', headers: { Authorization: `Bearer ${current.access_token}` } }); } }
      finally { saveSession(null); recovery = false; emailInput.required = true; }
      authMessage('已注销。');
    }
    passwordInput.value = '';
  } catch (error) { authMessage(`操作未完成：${error.message}`); }
  finally { busy = false; buttons.forEach(button => { button.disabled = false; }); }
}
authForm?.addEventListener('submit', event => { event.preventDefault(); runAuth(event.submitter?.dataset.authAction || 'signin'); });
document.querySelectorAll('[data-auth-action]').forEach(button => { if (button.type !== 'submit') button.addEventListener('click', () => runAuth(button.dataset.authAction)); });
async function initializeAuth() {
  const callback = new URLSearchParams(location.hash.slice(1));
  if (callback.has('error_description') || callback.has('access_token')) {
    history.replaceState(null, '', location.pathname + location.search + '#account');
    if (callback.has('error_description')) { authMessage(callback.get('error_description')); return; }
    saveSession({ access_token: callback.get('access_token'), refresh_token: callback.get('refresh_token'), expires_in: Number(callback.get('expires_in')) });
    try { await authRequest('/user', { headers: { Authorization: `Bearer ${session.access_token}` } }); }
    catch (error) { saveSession(null); authMessage(error.message); return; }
    recovery = callback.get('type') === 'recovery';
    emailInput.required = !recovery;
    authMessage(recovery ? '已验证密码恢复链接。输入新密码，然后点击登录保存。' : '邮箱验证已完成，当前已登录。');
    return;
  }
  if (session) { try { await refreshSession(); authMessage('当前已登录。'); } catch (error) { authMessage(`会话已失效：${error.message}`); } }
  else await checkAuthSettings();
}
setInterval(() => { if (session) refreshSession().catch(error => authMessage(`请重新登录：${error.message}`)); }, 30000);
initializeAuth();
