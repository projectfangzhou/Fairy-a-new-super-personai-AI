// 仙灵产品站：语言切换 + 账号门户 + 下载校验和复制。
// 中文是 index.html 里的原文，脚本先把它们抓成快照，再按需换成英文；切回中文时还原快照。
// 选择存在 localStorage，首次访问跟随浏览器语言。

import { I18N } from './i18n.js?v=20261226-1';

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

// ---------------------------------------------------------------------------
// 账号门户。网页与桌面端共用同一个 Supabase 项目、同一个邮箱身份，但两端各自保存会话：
// 这里登录不会把令牌交给桌面端，桌面端也不会自动登录。所有令牌只保存在这个浏览器的
// localStorage（或内存），页面从不显示密码、令牌或服务端密钥。

const SUPABASE_URL = 'https://vsqczgvirrundhxeuhoo.supabase.co';
const SUPABASE_PUBLISHABLE_KEY = 'sb_publishable_aYhTwcTxy4omqEe3RaMJbA_7DRUDdFs';
const SITE_URL = 'https://projectark-fairy.de5.net/';
const LOCAL_HOSTS = new Set(['localhost', '127.0.0.1']);
const AUTH_REDIRECT = LOCAL_HOSTS.has(location.hostname) ? location.origin + location.pathname : SITE_URL;
const SESSION_KEY = 'fairyai-auth-session';

const authForm = document.querySelector('#auth-form');
const authStatus = document.querySelector('#auth-status');
const authSigned = document.querySelector('#auth-signed');
const authFields = document.querySelector('#auth-fields');
const authEmailView = document.querySelector('#auth-email-view');
const authVerifiedBadge = document.querySelector('#auth-verified-badge');
const authEmailLabel = document.querySelector('#auth-email-label');
const authEmailInput = document.querySelector('#auth-email');
const authPasswordLabelText = document.querySelector('#auth-password-label-text');
const authPasswordInput = document.querySelector('#auth-password');
const authPasswordHint = document.querySelector('#auth-password-hint');
const authSignin = document.querySelector('#auth-signin');
const authSignup = document.querySelector('#auth-signup');
const authReset = document.querySelector('#auth-reset');
const authResend = document.querySelector('#auth-resend');
const authResendSigned = document.querySelector('#auth-resend-signed');
const authCancelRecovery = document.querySelector('#auth-cancel-recovery');

const AUTH_COPY = {
  zh: {
    checking: '正在检查认证服务……',
    available: '认证服务可用。邮箱注册已启用；注册后请完成邮箱验证。',
    availableNoEmail: '认证服务可用；邮箱注册设置请以 Supabase 控制台为准。',
    signedIn: '已登录。当前账号：{email}',
    signinOk: '登录成功。当前账号：{email}',
    signinUnverified: '登录成功，但邮箱还没验证。请打开验证邮件中的链接，或点「重发验证邮件」。',
    signupSent: '请求已提交。如果这个邮箱可以注册，验证邮件会发送到 {email}；请检查收件箱和垃圾邮件。',
    signupOk: '注册成功，当前已登录。',
    resetSent: '如果这个邮箱存在，重置邮件会发送到 {email}。打开邮件中的链接后回到本页设置新密码。',
    resendSent: '如果这个邮箱需要验证，验证邮件已重新发送到 {email}。请检查收件箱和垃圾邮件。',
    signoutOk: '已注销。',
    signoutLocal: '已在本机注销；账号服务暂时连不上，服务器端会话可能还会保留一段时间。',
    recoveryPrompt: '已验证密码恢复链接。输入新密码后保存。',
    recoverySaved: '新密码已保存。请用新密码登录。',
    recoveryCancelled: '已取消密码恢复并退出。',
    verifyDone: '邮箱验证已完成，当前已登录。',
    verifyPending: '链接已处理，当前已登录，但邮箱仍显示未验证。请检查验证邮件，或点「重发验证邮件」。',
    emailRequired: '请先填写邮箱。',
    sessionExpired: '登录已失效，请重新登录。',
    refreshUnavailable: '网络暂时不可用，登录状态已保留；稍后会自动重试。',
    errorInvalidCredentials: '邮箱或密码不对。',
    errorEmailNotConfirmed: '邮箱还没验证。请先打开验证邮件中的链接，或点「重发验证邮件」。',
    errorUserExists: '这个邮箱已经注册。请直接登录，或点「重发验证邮件」。',
    errorWeakPassword: '密码不符合要求，至少 6 位。',
    errorRateLimited: '操作太频繁，请稍后再试。',
    errorSignupDisabled: '当前项目没有开放注册。',
    errorEmailInvalid: '邮箱格式看起来不对。',
    errorExpiredLink: '链接已失效或已经用过。请重新发送验证邮件或重置邮件。',
    errorNetwork: '网络不通，请检查连接后再试。',
    errorTimeout: '请求超时，请检查网络后再试。',
    working: '正在处理……',
    errorGeneric: '操作未完成：{detail}',
    signin: '登录',
    savePassword: '保存新密码',
    newPassword: '新密码',
    password: '密码',
    passwordHint: '至少 6 位。密码只发送给 Supabase Auth，不保存在这个页面。',
    recoveryHint: '设置后会用新密码登录；旧密码立即失效。',
    verified: '邮箱已验证',
    unverified: '邮箱待验证'
  },
  en: {
    checking: 'Checking the authentication service…',
    available: 'The auth service is available. Email sign-up is enabled; confirm your email after registering.',
    availableNoEmail: 'The auth service is available; check the Supabase console for the email sign-up setting.',
    signedIn: 'Signed in as {email}.',
    signinOk: 'Signed in as {email}.',
    signinUnverified: 'Signed in, but this email is not verified yet. Open the link in your verification email, or use “Resend verification email”.',
    signupSent: 'Request submitted. If this address can sign up, a verification email is on its way to {email}; check your inbox and spam folder.',
    signupOk: 'Account created. You are signed in.',
    resetSent: 'If this address exists, a reset email is on its way to {email}. Open the link and come back here to set a new password.',
    resendSent: 'If this address needs verification, a new verification email is on its way to {email}; check your inbox and spam folder.',
    signoutOk: 'Signed out.',
    signoutLocal: 'Signed out on this device; the auth service could not be reached, so the server session may live a little longer.',
    recoveryPrompt: 'Password recovery link verified. Enter a new password and save it.',
    recoverySaved: 'New password saved. Sign in with it.',
    recoveryCancelled: 'Password recovery cancelled, and you are signed out.',
    verifyDone: 'Email verification is complete. You are signed in.',
    verifyPending: 'The link was processed and you are signed in, but the email still reads as unverified. Check the verification email, or use “Resend verification email”.',
    emailRequired: 'Enter your email address first.',
    sessionExpired: 'Your sign-in expired. Sign in again.',
    refreshUnavailable: 'The network is unavailable. Your sign-in is kept and will retry shortly.',
    errorInvalidCredentials: 'That email or password is not right.',
    errorEmailNotConfirmed: 'This email is not verified yet. Open the link in the verification email, or use “Resend verification email”.',
    errorUserExists: 'That email is already registered. Sign in, or use “Resend verification email”.',
    errorWeakPassword: 'The password does not meet the requirements; use at least 6 characters.',
    errorRateLimited: 'Too many attempts. Try again shortly.',
    errorSignupDisabled: 'Sign-up is not open on this project.',
    errorEmailInvalid: 'That email address does not look right.',
    errorExpiredLink: 'The link is invalid or has already been used. Request a new verification or reset email.',
    errorNetwork: 'The network is unavailable. Check your connection and try again.',
    errorTimeout: 'The request timed out. Check your connection and try again.',
    working: 'Working…',
    errorGeneric: 'Did not complete: {detail}',
    signin: 'Sign in',
    savePassword: 'Save new password',
    newPassword: 'New password',
    password: 'Password',
    passwordHint: 'At least 6 characters. The password is sent only to Supabase Auth and is not stored on this page.',
    recoveryHint: 'After saving, sign in with the new password; the old one stops working immediately.',
    verified: 'Email verified',
    unverified: 'Email unverified'
  }
};

function authCopy() {
  return AUTH_COPY[currentLang()];
}

function format(template, params = {}) {
  return String(template).replace(/\{(\w+)\}/g, (_, key) => (key in params ? String(params[key]) : ''));
}

let session = null;
let refreshing = null;
let recovery = false;
let busy = false;
let lastAuthMessage = null;

function restoreSession() {
  let raw = null;
  let fromSessionStorage = false;
  try { raw = localStorage.getItem(SESSION_KEY); } catch { /* storage can be blocked */ }
  if (!raw) {
    try {
      raw = sessionStorage.getItem(SESSION_KEY);
      fromSessionStorage = Boolean(raw);
    } catch { /* keep the in-memory session */ }
  }
  try {
    const data = JSON.parse(raw || 'null');
    session = data && typeof data.access_token === 'string' && data.access_token ? {
      access_token: data.access_token,
      refresh_token: typeof data.refresh_token === 'string' ? data.refresh_token : '',
      expires_at: Number(data.expires_at) || 0,
      email: typeof data.email === 'string' ? data.email : '',
      email_confirmed: typeof data.email_confirmed === 'boolean' ? data.email_confirmed : undefined
    } : null;
  } catch {
    session = null;
  }
  if (fromSessionStorage && session) {
    try {
      localStorage.setItem(SESSION_KEY, JSON.stringify(session));
      sessionStorage.removeItem(SESSION_KEY);
    } catch { /* the tab still works from memory */ }
  }
}

function persistSession() {
  try {
    if (session) localStorage.setItem(SESSION_KEY, JSON.stringify(session));
    else localStorage.removeItem(SESSION_KEY);
  } catch { /* keep this tab's session in memory */ }
  try { sessionStorage.removeItem(SESSION_KEY); } catch { /* nothing to clear */ }
}

function saveSession(data) {
  if (data && data.access_token) {
    const user = data.user && typeof data.user === 'object' ? data.user : null;
    session = {
      access_token: data.access_token,
      refresh_token: data.refresh_token || session?.refresh_token || '',
      expires_at: Number(data.expires_at) || Math.floor(Date.now() / 1000) + (Number(data.expires_in) || 3600),
      email: (user && typeof user.email === 'string' ? user.email : '') || session?.email || '',
      email_confirmed: user && Object.prototype.hasOwnProperty.call(user, 'email_confirmed_at')
        ? Boolean(user.email_confirmed_at)
        : session?.email_confirmed
    };
  } else {
    session = null;
  }
  persistSession();
  renderAuthMode();
}

function showAuthMessage(key, params = {}, tone = 'info') {
  lastAuthMessage = { key, params, tone };
  if (!authStatus) return;
  const copy = authCopy();
  authStatus.textContent = format(copy[key] || key, params);
  authStatus.dataset.tone = tone;
}

function describeAuthError(error) {
  if (error && error.timeout) return { key: 'errorTimeout', params: {} };
  if (error && error.network) return { key: 'errorNetwork', params: {} };
  const code = String(error?.code || '').toLowerCase();
  if (code === 'invalid_credentials' || code === 'invalid_login_credentials') return { key: 'errorInvalidCredentials', params: {} };
  if (code === 'email_not_confirmed') return { key: 'errorEmailNotConfirmed', params: {} };
  if (code === 'user_already_exists' || code === 'email_exists') return { key: 'errorUserExists', params: {} };
  if (code === 'weak_password') return { key: 'errorWeakPassword', params: {} };
  if (code === 'over_email_send_rate_limit' || code === 'over_request_rate_limit' || code === 'too_many_requests' || error?.status === 429) {
    return { key: 'errorRateLimited', params: {} };
  }
  if (code === 'signup_disabled') return { key: 'errorSignupDisabled', params: {} };
  if (code === 'email_address_invalid') return { key: 'errorEmailInvalid', params: {} };
  if (code === 'otp_expired' || code === 'access_denied') return { key: 'errorExpiredLink', params: {} };
  return { key: 'errorGeneric', params: { detail: error?.message || '' } };
}

function showAuthError(error) {
  const info = describeAuthError(error);
  showAuthMessage(info.key, info.params, 'error');
}

function renderAuthMode() {
  if (!authForm) return;
  const copy = authCopy();
  const signedIn = Boolean(session?.access_token) && !recovery;
  authForm.dataset.mode = recovery ? 'recovery' : signedIn ? 'signed-in' : 'signed-out';
  if (authSigned) authSigned.hidden = !signedIn;
  if (authFields) authFields.hidden = signedIn;

  if (authEmailView) authEmailView.textContent = session?.email || '';
  if (authVerifiedBadge) {
    const verified = session?.email_confirmed === true;
    const pending = session?.email_confirmed === false;
    authVerifiedBadge.hidden = !signedIn || (!verified && !pending);
    if (signedIn && (verified || pending)) {
      authVerifiedBadge.dataset.state = verified ? 'verified' : 'pending';
      authVerifiedBadge.textContent = verified ? copy.verified : copy.unverified;
    }
  }
  if (authResendSigned) authResendSigned.hidden = !(signedIn && session?.email_confirmed === false);

  if (authEmailLabel) authEmailLabel.hidden = recovery;
  if (authEmailInput) {
    authEmailInput.disabled = recovery || signedIn;
    authEmailInput.required = !recovery && !signedIn;
  }
  if (authPasswordInput) {
    authPasswordInput.disabled = signedIn;
    authPasswordInput.required = !signedIn;
    authPasswordInput.autocomplete = recovery ? 'new-password' : 'current-password';
  }
  if (authPasswordLabelText) authPasswordLabelText.textContent = recovery ? copy.newPassword : copy.password;
  if (authPasswordHint) authPasswordHint.textContent = recovery ? copy.recoveryHint : copy.passwordHint;
  if (authSignin) authSignin.textContent = recovery ? copy.savePassword : copy.signin;
  if (authSignup) authSignup.hidden = recovery;
  if (authReset) authReset.hidden = recovery;
  if (authResend) authResend.hidden = recovery;
  if (authCancelRecovery) authCancelRecovery.hidden = !recovery;
}

function setAuthBusy(value) {
  busy = value;
  if (!authForm) return;
  for (const button of authForm.querySelectorAll('button')) button.disabled = value;
  if (!value) renderAuthMode();
}

async function authRequest(path, options = {}) {
  let response;
  try {
    response = await fetch(`${SUPABASE_URL}/auth/v1${path}`, {
      cache: 'no-store',
      // A dead connection must not leave every button disabled forever. 20 seconds is
      // generous for a cross-border auth call but short enough to recover.
      signal: AbortSignal.timeout(20000),
      ...options,
      headers: { apikey: SUPABASE_PUBLISHABLE_KEY, 'Content-Type': 'application/json', ...(options.headers || {}) }
    });
  } catch (caught) {
    const error = new Error('network');
    error.network = true;
    error.timeout = caught?.name === 'TimeoutError';
    throw error;
  }
  const body = await response.json().catch(() => ({}));
  if (!response.ok) {
    const error = new Error(body.msg || body.error_description || body.message || `HTTP ${response.status}`);
    error.status = response.status;
    error.code = body.error_code || body.code || '';
    throw error;
  }
  return body;
}

async function refreshSession() {
  if (!session) {
    const error = new Error('no session');
    error.code = 'no_session';
    throw error;
  }
  if (session.expires_at > Date.now() / 1000 + 60) return session;
  if (!refreshing) {
    refreshing = authRequest('/token?grant_type=refresh_token', {
      method: 'POST',
      body: JSON.stringify({ refresh_token: session.refresh_token })
    }).then((data) => {
      saveSession(data);
      return session;
    }).catch((error) => {
      // A rejected refresh token ends this session. A network failure or a server error
      // does not: the user is on a train, not revoked.
      if (error?.status === 400 || error?.status === 401 || error?.status === 403) saveSession(null);
      throw error;
    }).finally(() => { refreshing = null; });
  }
  return refreshing;
}

async function loadUser() {
  if (!session) return null;
  const user = await authRequest('/user', { headers: { Authorization: `Bearer ${session.access_token}` } });
  if (!session) return user;
  if (user && typeof user.email === 'string') session.email = user.email;
  if (user && Object.prototype.hasOwnProperty.call(user, 'email_confirmed_at')) {
    session.email_confirmed = Boolean(user.email_confirmed_at);
  }
  persistSession();
  renderAuthMode();
  return user;
}

async function signOutLocally(messageKey) {
  let serverTrouble = false;
  try {
    if (session) {
      const current = await refreshSession();
      if (current) {
        await authRequest('/logout', { method: 'POST', headers: { Authorization: `Bearer ${current.access_token}` } });
      }
    }
  } catch (error) {
    serverTrouble = Boolean(error?.network) || (typeof error?.status === 'number' && error.status >= 500);
  }
  recovery = false;
  saveSession(null);
  renderAuthMode();
  showAuthMessage(serverTrouble ? 'signoutLocal' : messageKey);
}

async function runAuth(action) {
  if (busy || !authForm) return;
  const email = authEmailInput ? authEmailInput.value.trim() : '';
  if (action === 'signin' || action === 'signup') {
    if (!authForm.reportValidity()) return;
  } else if (action === 'reset') {
    if (!authEmailInput || !authEmailInput.reportValidity()) return;
  } else if (action === 'resend') {
    const signedIn = Boolean(session?.access_token) && !recovery;
    if (!signedIn && (!authEmailInput || !authEmailInput.reportValidity())) return;
    if (signedIn && !session?.email) {
      showAuthMessage('emailRequired', {}, 'error');
      return;
    }
  }

  setAuthBusy(true);
  showAuthMessage('working');
  try {
    if (action === 'signup') {
      const data = await authRequest(`/signup?redirect_to=${encodeURIComponent(AUTH_REDIRECT)}`, {
        method: 'POST',
        body: JSON.stringify({ email, password: authPasswordInput.value })
      });
      if (data.access_token) {
        recovery = false;
        saveSession(data);
        showAuthMessage(session?.email_confirmed === false ? 'signinUnverified' : 'signupOk', {}, session?.email_confirmed === false ? 'warn' : 'info');
        authPasswordInput.value = '';
      } else {
        showAuthMessage('signupSent', { email });
      }
    } else if (action === 'signin' && recovery) {
      const current = await refreshSession();
      await authRequest('/user', {
        method: 'PUT',
        headers: { Authorization: `Bearer ${current.access_token}` },
        body: JSON.stringify({ password: authPasswordInput.value })
      });
      const loginEmail = current.email || email;
      authPasswordInput.value = '';
      try {
        await authRequest('/logout', { method: 'POST', headers: { Authorization: `Bearer ${current.access_token}` } });
      } catch { /* the password is already changed; still drop the local session */ }
      recovery = false;
      saveSession(null);
      if (authEmailInput) authEmailInput.value = loginEmail;
      renderAuthMode();
      showAuthMessage('recoverySaved');
    } else if (action === 'signin') {
      const data = await authRequest('/token?grant_type=password', {
        method: 'POST',
        body: JSON.stringify({ email, password: authPasswordInput.value })
      });
      recovery = false;
      saveSession(data);
      const unverified = session?.email_confirmed === false;
      showAuthMessage(unverified ? 'signinUnverified' : 'signinOk', { email: session?.email || email }, unverified ? 'warn' : 'info');
      authPasswordInput.value = '';
    } else if (action === 'reset') {
      await authRequest(`/recover?redirect_to=${encodeURIComponent(AUTH_REDIRECT)}`, {
        method: 'POST',
        body: JSON.stringify({ email })
      });
      showAuthMessage('resetSent', { email });
    } else if (action === 'resend') {
      const signedIn = Boolean(session?.access_token) && !recovery;
      const targetEmail = signedIn ? session.email : email;
      await authRequest(`/resend?redirect_to=${encodeURIComponent(AUTH_REDIRECT)}`, {
        method: 'POST',
        body: JSON.stringify({ email: targetEmail, type: 'signup' })
      });
      showAuthMessage('resendSent', { email: targetEmail });
    } else if (action === 'signout') {
      await signOutLocally('signoutOk');
    } else if (action === 'cancel-recovery') {
      await signOutLocally('recoveryCancelled');
    }
  } catch (error) {
    showAuthError(error);
  } finally {
    setAuthBusy(false);
  }
}

async function checkAuthSettings() {
  try {
    const data = await authRequest('/settings');
    // The settings check can land after the user has already started or completed an
    // action; never let it overwrite a newer status message.
    if (!session && lastAuthMessage?.key === 'checking') {
      showAuthMessage(data.external?.email ? 'available' : 'availableNoEmail');
    }
  } catch (error) {
    if (!session && lastAuthMessage?.key === 'checking') showAuthError(error);
  }
}

async function initializeAuth() {
  const hash = new URLSearchParams(location.hash.slice(1));
  const query = new URLSearchParams(location.search);
  const hasQueryError = query.has('error_description') || query.has('error');
  if (hasQueryError || hash.has('error_description') || hash.has('error') || hash.has('access_token')) {
    const errorCode = hash.get('error_code') || hash.get('error') || query.get('error_code') || query.get('error') || '';
    const description = hash.get('error_description') || query.get('error_description') || hash.get('error') || query.get('error') || '';
    history.replaceState(null, '', location.pathname + location.search.replace(/[?&](error|error_code|error_description)=[^&]*/g, '').replace(/[?&]$/, '') + '#account');
    if (errorCode || description) {
      recovery = false;
      renderAuthMode();
      showAuthError({ code: errorCode, message: description });
      return;
    }
    if (hash.has('access_token')) {
      recovery = hash.get('type') === 'recovery';
      saveSession({
        access_token: hash.get('access_token'),
        refresh_token: hash.get('refresh_token') || '',
        expires_in: Number(hash.get('expires_in')) || 3600
      });
      try {
        await loadUser();
        showAuthMessage(recovery ? 'recoveryPrompt' : (session?.email_confirmed === false ? 'verifyPending' : 'verifyDone'));
      } catch (error) {
        recovery = false;
        saveSession(null);
        showAuthError(error);
      }
      return;
    }
  }

  if (session) {
    try {
      await refreshSession();
      await loadUser();
      showAuthMessage('signedIn', { email: session?.email || '' });
    } catch (error) {
      if (session) {
        renderAuthMode();
        showAuthMessage('refreshUnavailable', {}, 'warn');
      } else {
        renderAuthMode();
        showAuthMessage('sessionExpired', {}, 'error');
      }
    }
    return;
  }

  await checkAuthSettings();
}

restoreSession();
renderAuthMode();
showAuthMessage('checking');

afterLanguage = () => {
  if (!authForm) return;
  renderAuthMode();
  if (lastAuthMessage) showAuthMessage(lastAuthMessage.key, lastAuthMessage.params, lastAuthMessage.tone);
};

authForm?.addEventListener('submit', (event) => {
  event.preventDefault();
  runAuth(event.submitter?.dataset.authAction || 'signin');
});
document.querySelectorAll('[data-auth-action]').forEach((button) => {
  if (button.type !== 'submit') button.addEventListener('click', () => runAuth(button.dataset.authAction));
});

window.addEventListener('storage', (event) => {
  if (event.key !== SESSION_KEY) return;
  restoreSession();
  if (!session) recovery = false;
  renderAuthMode();
});

setInterval(() => {
  if (!session || recovery) return;
  refreshSession().then(() => {
    if (session?.email_confirmed === true && ['signinUnverified', 'verifyPending'].includes(lastAuthMessage?.key)) {
      showAuthMessage('signedIn', { email: session.email || '' });
    }
  }).catch(() => {
    if (!session) {
      renderAuthMode();
      showAuthMessage('sessionExpired', {}, 'error');
    } else {
      showAuthMessage('refreshUnavailable', {}, 'warn');
    }
  });
}, 30000);

initializeAuth();
