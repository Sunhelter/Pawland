// Pawland 浏览器同步扩展后台服务：负责定时轮询本机计划、Google 多账号发现与各站点原位采集。

const CLIENT_KIND = 'extension';
const EXTENSION_VERSION = (() => {
  try {
    const manifest = chrome.runtime.getManifest();
    return String((manifest && manifest.version) || '');
  } catch (error) {
    return '';
  }
})();

const DEFAULT_PORT = 19820;
const PORT_MIN = 1024;
const PORT_MAX = 65535;
const POLL_DEFAULT_SECONDS = 30;
const POLL_MIN_SECONDS = 30;
const POLL_MAX_SECONDS = 600;
const START_DELAY_MS = 2000;
const LEASE_MS = 45000;
const AUTO_RECONCILE_INTERVAL_MS = 60 * 1000;

const ALARM_NAME = 'pawland-poll';

const TOKEN_HEADER = 'X-Pawland-Token';
const POLL_HEADER = 'X-Pawland-Poll-Seconds';
const VERSION_HEADER = 'X-Pawland-Script-Version';
const CLIENT_KIND_HEADER = 'X-Pawland-Client-Kind';

const LOG_LIMIT = 30;
const LOG_MESSAGE_LIMIT = 160;
const MAX_DISCOVERED_ACCOUNTS = 20;
const MAX_MANAGED_ACCOUNTS = 20;
const MAX_ACCOUNT_LABEL_LENGTH = 24;
const MAX_DISPLAY_NAME_LENGTH = 64;
const MAX_GOOGLE_EMAIL_LENGTH = 128;
const MAX_PLAN_NAME_LENGTH = 64;
const MAX_BILLING_ACCOUNT_ID_LENGTH = 64;
const MAX_BILLING_ACCOUNT_NAME_LENGTH = 128;
const MAX_AUTH_USER_INDEX = 99;
const MAX_AVATAR_URL_LENGTH = 512;
const GOOGLE_DISCOVERY_BACKFILL_INTERVAL_MS = 60 * 1000;
const UNPAIRED_HINT = '配对已失效，请返回 Pawland 设置页「模型用量」点击「一键配对」。';

const STORAGE_KEY = {
  token: 'pawland.token',
  port: 'pawland.port',
  pollSeconds: 'pawland.pollSeconds',
  managedAccounts: 'pawland.managedAccounts',
  needsAccountSync: 'pawland.needsAccountSync',
  stitchTokens: 'pawland.stitchTokens',
  flowTokens: 'pawland.flowTokens',
  aiStudioApiKey: 'pawland.aiStudioApiKey',
  deepseekToken: 'pawland.deepseekToken',
  workbuddyHost: 'pawland.workbuddyHost',
  discoveredGoogle: 'pawland.discoveredGoogle',
  leases: 'pawland.leases',
  logs: 'pawland.logs',
};

const GOOGLE_LIST_ACCOUNTS_URL =
  'https://accounts.google.com/ListAccounts?gpsia=1&source=ogb&mo=1&origin=https://gemini.google.com';

const GEMINI_ORIGIN = 'https://gemini.google.com';
const GEMINI_PATH = '/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery';
const GEMINI_SIGNATURE = '2/oee4e7iJB+YlSRDtGuxpv36rfWVddgii370z2JvCuVM=';
const GEMINI_VARIABLES =
  '{"g1Request":{"entrypoints":["GEMINI_USAGE_SETTINGS_UPGRADE_BANNER"]},' +
  '"workspaceRequest":{"recommendationsForSurfaceRequests":[]}}';

const ANTIGRAVITY_ORIGIN = 'https://antigravity.google.com';
const ANTIGRAVITY_API =
  'https://aicode.clients6.google.com/$rpc/google.gca.aicode.v1alpha.JetskiRemoteAgentProxyService/GetUserQuotaSummary';
const ANTIGRAVITY_API_KEY = 'AIzaSyCUicsvglkMf8CM2MPlGjopIcIxu3VJEDU';
const ANTIGRAVITY_USER_AGENT = 'grpc-web-javascript/0.1';
const ANTIGRAVITY_DNR_RULE_ID = 1;
const GOOGLE_LIST_ACCOUNTS_DNR_RULE_ID = 2;
const AISTUDIO_MAKERSUITE_DNR_RULE_ID = 3;
const AISTUDIO_CLOUDCONSOLE_DNR_RULE_ID = 4;
const GOOGLE_DNR_RULE_IDS = [
  ANTIGRAVITY_DNR_RULE_ID,
  GOOGLE_LIST_ACCOUNTS_DNR_RULE_ID,
  AISTUDIO_MAKERSUITE_DNR_RULE_ID,
  AISTUDIO_CLOUDCONSOLE_DNR_RULE_ID,
];
const GOOGLE_COOKIE_URLS = [
  'https://aicode.clients6.google.com',
  'https://antigravity.google.com',
  'https://aistudio.google.com',
  'https://alkalimakersuite-pa.clients6.google.com',
  'https://cloudconsole-pa.clients6.google.com',
  'https://accounts.google.com',
];
const GOOGLE_COOKIE_SOURCE_CODES = ['aic', 'ag', 'ais', 'ams', 'acc_cc', 'acc'];

const STITCH_ORIGIN = 'https://stitch.google.com';
const STITCH_RPC_ID = 'N5xENe';
const STITCH_FREQ = '[[["N5xENe","[]",null,"generic"]]]';
const BATCH_LOGIN_MARKER = '<!DOCTYPE html>';
const BATCH_FAILURE_BODY_LIMIT = 2048;

const FLOW_ORIGIN = 'https://flow.google.com';
const FLOW_RPC_ID = 'nzlxg';
const FLOW_FREQ = '[[["nzlxg","[]",null,"generic"]]]';

const AISTUDIO_ORIGIN = 'https://aistudio.google.com';
const AISTUDIO_PAYMENTS_ORIGIN = 'https://payments.google.com';
const AISTUDIO_MAKERSUITE_BASE =
  'https://alkalimakersuite-pa.clients6.google.com/$rpc/google.internal.alkali.applications.makersuite.v1.MakerSuiteService/';
const AISTUDIO_SDUI_API =
  'https://cloudconsole-pa.clients6.google.com/$rpc/google.internal.cloud.clientapi.sdui.BillingSduiService/GetSdui';
const AISTUDIO_USER_AGENT = 'grpc-web-javascript/0.1';
const AISTUDIO_API_KEY_PATTERN = /"WIu0Nc"\s*:\s*"(AIza[0-9A-Za-z_-]{35})"/;
const AISTUDIO_PREPAY_HEADLINE_PATTERN = /class="[^"]*b3-balance-card-headline[^"]*"[^>]*>([^<]+)</i;
const AISTUDIO_PREPAY_HINT_LINK_PATTERN = /<a\s[^>]*b3id-balance-card-balance-hint-link[^>]*>/i;
const AISTUDIO_PREPAY_REF_TOKEN_PATTERN = /(?:^|\s)data-widget-reference-token="([^"]+)"/i;
const AISTUDIO_PREPAY_DS0_PATTERN = /AF_initDataCallback\(\{key:\s*'ds:0'[^}]*data:(\[[\s\S]*?\])\s*,\s*sideChannel/;
const AISTUDIO_SERVICE_ID = 'AEFD-7695-64FA';

const WORKBUDDY_DEFAULT_HOST = 'www.workbuddy.cn';
const WORKBUDDY_SUMMARY_PATH = '/billing/meter/get-user-resource-summary';
const WORKBUDDY_FREE_PACKAGES_PATH = '/billing/meter/get-user-resource-free-packages';
const WORKBUDDY_PAID_PACKAGES_PATH = '/billing/meter/get-user-resource-paid-packages';
const WORKBUDDY_ACTIVE_PACKAGE_CODES = [
  'TCACA_code_002_AkiJS3ZHF5',
  'TCACA_code_023_4xbGhMrE6q',
  'TCACA_code_026_BaESVICNoi',
  'TCACA_code_027_0FCGVA6vSa',
  'TCACA_code_043_6oIkxT7Z0S',
  'TCACA_code_009_0XmEQc2xOf',
  'TCACA_code_038_OhvqZtiPKr',
  'TCACA_code_044_JRZ9sYCgua',
  'TCACA_code_045_JuyAXGlovx',
  'TCACA_code_046_LfNpbzEa5X',
  'TCACA_code_008_cfWoLwvjU4',
  'TCACA_code_007_nzdH5h4Nl0',
  'TCACA_code_028_NtpWi0jzXs',
  'TCACA_code_029_6wCGEWquYy',
  'TCACA_code_030_BjSt89qTvr',
  'TCACA_code_057_d2UwAFfDkM',
];
const WORKBUDDY_PAID_PACKAGE_CODES = [
  'TCACA_code_009_0XmEQc2xOf',
  'TCACA_code_038_OhvqZtiPKr',
  'TCACA_code_044_JRZ9sYCgua',
  'TCACA_code_045_JuyAXGlovx',
  'TCACA_code_046_LfNpbzEa5X',
];

const DEEPSEEK_HOST = 'platform.deepseek.com';
const DEEPSEEK_SUMMARY_PATH = '/api/v0/users/get_user_summary';
const DEEPSEEK_AMOUNT_PATH = '/api/v0/usage/by_api_key/amount';
const DEEPSEEK_COST_PATH = '/api/v0/usage/by_api_key/cost';

const GOOGLE_PROVIDERS = new Set([
  'GeminiWeb',
  'AntigravityWeb',
  'StitchWeb',
  'GoogleFlowWeb',
  'AiStudioBillingWeb',
]);
const FAMILY_PROVIDERS = {
  Google: ['GeminiWeb', 'AntigravityWeb', 'StitchWeb', 'GoogleFlowWeb', 'AiStudioBillingWeb'],
  WorkBuddy: ['WorkBuddy'],
  DeepSeekWeb: ['DeepSeekWeb'],
};
const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

const activeLeases = new Set();
let delayedCheckTimer = null;
let antigravityHeaderRuleReady = false;
let antigravityHeaderRuleTask = null;
let lastAutoReconcileAt = 0;
let lastGoogleBackfillAt = 0;

/* ------------------------------------------------------------------ 存储 */

async function readStorage(keys) {
  try {
    return await chrome.storage.local.get(keys);
  } catch (error) {
    return {};
  }
}

async function writeStorage(items) {
  try {
    await chrome.storage.local.set(items);
  } catch (error) {
    // 存储异常时不中断后台主流程。
  }
}

async function removeStorage(keys) {
  try {
    await chrome.storage.local.remove(keys);
  } catch (error) {
    // 同上。
  }
}

function normalizePort(raw) {
  const value = Number(raw);
  return Number.isInteger(value) && value >= PORT_MIN && value <= PORT_MAX
    ? value
    : DEFAULT_PORT;
}

function normalizePollSeconds(raw) {
  const value = Number(raw);
  if (!Number.isFinite(value)) {
    return POLL_DEFAULT_SECONDS;
  }

  return Math.min(POLL_MAX_SECONDS, Math.max(POLL_MIN_SECONDS, Math.round(value)));
}

function isWorkBuddyHost(host) {
  const value = String(host || '').trim().toLowerCase();
  return value === 'workbuddy.cn'
    || value.endsWith('.workbuddy.cn')
    || value === 'codebuddy.cn'
    || value.endsWith('.codebuddy.cn');
}

async function getConfig() {
  const data = await readStorage([
    STORAGE_KEY.token,
    STORAGE_KEY.port,
    STORAGE_KEY.pollSeconds,
  ]);

  return {
    token: typeof data[STORAGE_KEY.token] === 'string' ? data[STORAGE_KEY.token] : '',
    port: normalizePort(data[STORAGE_KEY.port]),
    pollSeconds: normalizePollSeconds(data[STORAGE_KEY.pollSeconds]),
  };
}

async function markUnpaired() {
  const accounts = await readManagedAccounts();
  await removeStorage([STORAGE_KEY.token]);
  if (accounts.length > 0) {
    await writeStorage({ [STORAGE_KEY.needsAccountSync]: true });
  }
}

function clampText(value, limit) {
  const text = String(value === undefined || value === null ? '' : value)
    .replace(/[\u0000-\u001F\u007F]/g, '')
    .replace(/\s+/g, ' ')
    .trim();

  return text.length > limit ? text.slice(0, limit) + '…' : text;
}

function sanitizeText(value, maxLength) {
  if (typeof value !== 'string') {
    return '';
  }

  const cleaned = value.replace(/[\u0000-\u001F\u007F]/g, '').trim();
  if (!cleaned) {
    return '';
  }

  return cleaned.length <= maxLength ? cleaned : cleaned.slice(0, maxLength);
}

function sanitizeBillingAccountId(raw) {
  if (typeof raw !== 'string') {
    return '';
  }

  const cleaned = raw
    .replace(/[\u0000-\u001F\u007F]/g, '')
    .trim()
    .replace(/^billingAccounts\//, '');
  if (!cleaned || cleaned.length > MAX_BILLING_ACCOUNT_ID_LENGTH || !/^[A-Za-z0-9_-]+$/.test(cleaned)) {
    return '';
  }

  return cleaned;
}

function sanitizeAvatarUrl(raw) {
  if (typeof raw !== 'string') {
    return '';
  }

  const cleaned = raw.replace(/[\u0000-\u001F\u007F]/g, '').trim();
  if (!cleaned || cleaned.length > MAX_AVATAR_URL_LENGTH) {
    return '';
  }

  let parsed;
  try {
    parsed = new URL(cleaned);
  } catch (error) {
    return '';
  }

  if (parsed.protocol !== 'https:' || parsed.username || parsed.password) {
    return '';
  }

  const host = parsed.hostname.toLowerCase();
  const allowed = host === 'googleusercontent.com'
    || host.endsWith('.googleusercontent.com')
    || host === 'ggpht.com'
    || host.endsWith('.ggpht.com');
  if (!allowed || parsed.href.length > MAX_AVATAR_URL_LENGTH) {
    return '';
  }

  return parsed.href;
}

function maskEmail(email) {
  const value = String(email || '').trim();
  const atIndex = value.indexOf('@');
  if (atIndex <= 0 || atIndex >= value.length - 1) {
    return '';
  }

  const local = value.slice(0, atIndex);
  const domain = value.slice(atIndex + 1);

  if (local.length <= 2) {
    return local.slice(0, 1) + '***@' + domain;
  }

  if (local.length <= 4) {
    return local.slice(0, 2) + '***@' + domain;
  }

  return local.slice(0, 2) + '***' + local.slice(-1) + '@' + domain;
}

function maskEmailsInText(text) {
  return String(text === undefined || text === null ? '' : text).replace(
    /[A-Za-z0-9._%+\-*]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}/g,
    (match) => (match.indexOf('*') >= 0 ? match : maskEmail(match))
  );
}

function formatDiscoveredForUi(accounts) {
  return (Array.isArray(accounts) ? accounts : []).map((item) => ({
    authUserIndex: item.authUserIndex,
    email: sanitizeText(item.email, 254),
    displayName: sanitizeText(item.displayName, 64),
    avatarUrl: sanitizeAvatarUrl(item.avatarUrl),
  }));
}

function describeError(error) {
  if (error && typeof error.message === 'string' && error.message.trim()) {
    return error.message.trim();
  }

  return '未知错误';
}

/* -------------------------------------------------------------- 同步日志 */

async function readLogs() {
  const data = await readStorage([STORAGE_KEY.logs]);
  const raw = data[STORAGE_KEY.logs];
  if (!Array.isArray(raw)) {
    return [];
  }

  return raw.filter((entry) => entry && typeof entry === 'object' && Number(entry.at) > 0);
}

async function appendLog(entry) {
  const list = await readLogs();
  list.push({
    at: Date.now(),
    provider: clampText(entry.provider, 32),
    label: clampText(maskEmailsInText(entry.label), 48),
    trigger: entry.trigger === 'manual' ? 'manual' : 'schedule',
    ok: Boolean(entry.ok),
    message: clampText(maskEmailsInText(entry.message), LOG_MESSAGE_LIMIT),
  });

  await writeStorage({ [STORAGE_KEY.logs]: list.slice(-LOG_LIMIT) });
}

/* ------------------------------------------------------------------ 请求 */

function bridgeUrl(port, path) {
  return 'http://127.0.0.1:' + port + path;
}

function bridgeHeaders(token, pollSeconds, extra) {
  const headers = Object.assign({ Accept: 'application/json' }, extra || {});
  headers[TOKEN_HEADER] = token;
  headers[POLL_HEADER] = String(pollSeconds);
  headers[VERSION_HEADER] = EXTENSION_VERSION;
  headers[CLIENT_KIND_HEADER] = CLIENT_KIND;
  return headers;
}

async function fetchWithTimeout(url, options, timeoutMs) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs || 20000);

  try {
    const response = await fetch(url, Object.assign({}, options, { signal: controller.signal }));
    const responseText = await response.text();
    return { status: response.status, responseText };
  } catch (error) {
    if (error && error.name === 'AbortError') {
      throw new Error('请求超时');
    }

    throw new Error('网络请求失败');
  } finally {
    clearTimeout(timer);
  }
}

async function sha1Hex(text) {
  const subtle = globalThis.crypto && globalThis.crypto.subtle;
  if (!subtle) {
    throw new Error('当前环境不支持计算请求签名');
  }

  const data = new TextEncoder().encode(text);
  const digest = await subtle.digest('SHA-1', data);

  return Array.from(new Uint8Array(digest))
    .map((byte) => byte.toString(16).padStart(2, '0'))
    .join('');
}

/* ------------------------------------------------------------ 定时与租约 */

async function ensurePollAlarm(pollSecondsOverride) {
  const config = await getConfig();
  const pollSeconds = pollSecondsOverride
    ? normalizePollSeconds(pollSecondsOverride)
    : config.pollSeconds;

  await chrome.alarms.clear(ALARM_NAME);
  await chrome.alarms.create(ALARM_NAME, {
    periodInMinutes: pollSeconds / 60,
  });
}

function scheduleDelayedCheck(delayMs) {
  if (delayedCheckTimer !== null) {
    clearTimeout(delayedCheckTimer);
  }

  delayedCheckTimer = setTimeout(() => {
    delayedCheckTimer = null;
    void checkPlan();
  }, delayMs);
}

function leaseKeyOf(accountId, provider) {
  return String(accountId || 'default') + '|' + String(provider || '');
}

async function acquireLease(accountId, provider) {
  const key = leaseKeyOf(accountId, provider);
  if (activeLeases.has(key)) {
    return false;
  }

  // 内存锁先占位，避免同实例并发回调同时通过异步存储读取检查。
  activeLeases.add(key);

  const now = Date.now();
  const data = await readStorage([STORAGE_KEY.leases]);
  const stored = data[STORAGE_KEY.leases];
  const map = stored && typeof stored === 'object' ? Object.assign({}, stored) : {};

  for (const name of Object.keys(map)) {
    if (!(Number(map[name]) > now)) {
      delete map[name];
    }
  }

  if (Number(map[key]) > now) {
    activeLeases.delete(key);
    await writeStorage({ [STORAGE_KEY.leases]: map });
    return false;
  }

  map[key] = now + LEASE_MS;
  await writeStorage({ [STORAGE_KEY.leases]: map });
  return true;
}

async function releaseLease(accountId, provider) {
  const key = leaseKeyOf(accountId, provider);
  activeLeases.delete(key);

  const data = await readStorage([STORAGE_KEY.leases]);
  const stored = data[STORAGE_KEY.leases];
  if (!stored || typeof stored !== 'object' || !Object.prototype.hasOwnProperty.call(stored, key)) {
    return;
  }

  const map = Object.assign({}, stored);
  delete map[key];
  await writeStorage({ [STORAGE_KEY.leases]: map });
}

/* -------------------------------------------------- Google 多账号发现与路由 */

function parseGoogleListAccounts(rawText) {
  const stripped = String(rawText || '').replace(/^\)\]\}'\s*/, '').trim();
  if (!stripped) {
    return [];
  }

  let parsed;
  try {
    parsed = JSON.parse(stripped);
  } catch (error) {
    return [];
  }

  if (!Array.isArray(parsed) || !Array.isArray(parsed[1])) {
    return [];
  }

  const rawEntries = parsed[1];
  const accounts = [];
  const seenEmails = new Set();

  for (let index = 0; index < rawEntries.length && index <= MAX_AUTH_USER_INDEX; index += 1) {
    if (accounts.length >= MAX_DISCOVERED_ACCOUNTS) {
      break;
    }

    const entry = rawEntries[index];
    if (!Array.isArray(entry)) {
      continue;
    }

    // entry[9] === 0 或 entry[14] === 1 表示该登录项已退出登录或会话失效，但仍占用数组下标。
    if (entry[9] === 0 || entry[14] === 1) {
      continue;
    }

    const displayName = sanitizeText(entry[2], 64);
    let email = sanitizeText(entry[3], 254);
    if (!email) {
      for (let fieldIndex = 0; fieldIndex < entry.length; fieldIndex += 1) {
        const candidate = entry[fieldIndex];
        if (typeof candidate === 'string' && /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(candidate.trim())) {
          email = sanitizeText(candidate, 254);
          break;
        }
      }
    }

    if (!email && !displayName) {
      continue;
    }

    const emailKey = email.toLowerCase();
    if (emailKey && seenEmails.has(emailKey)) {
      continue;
    }

    if (emailKey) {
      seenEmails.add(emailKey);
    }

    let avatarUrl = sanitizeAvatarUrl(entry[4]);
    if (!avatarUrl) {
      for (let fieldIndex = 0; fieldIndex < entry.length; fieldIndex += 1) {
        const candidate = sanitizeAvatarUrl(entry[fieldIndex]);
        if (candidate) {
          avatarUrl = candidate;
          break;
        }
      }
    }

    accounts.push({
      authUserIndex: index,
      email,
      displayName,
      avatarUrl,
    });
  }

  return accounts;
}

async function readCachedGoogleAccounts() {
  const data = await readStorage([STORAGE_KEY.discoveredGoogle]);
  const raw = data[STORAGE_KEY.discoveredGoogle];
  return Array.isArray(raw) ? raw : [];
}

async function discoverGoogleAccounts() {
  await ensureGoogleHeaderRules();

  let response;
  try {
    response = await fetchWithTimeout(
      GOOGLE_LIST_ACCOUNTS_URL,
      {
        method: 'POST',
        credentials: 'include',
        headers: {
          'Content-Type': 'application/x-www-form-urlencoded',
        },
        body: ' ',
      },
      12000
    );
  } catch (error) {
    return { ok: false, accounts: await readCachedGoogleAccounts() };
  }

  if (response.status !== 200) {
    return { ok: false, accounts: await readCachedGoogleAccounts() };
  }

  const accounts = parseGoogleListAccounts(response.responseText);
  await writeStorage({ [STORAGE_KEY.discoveredGoogle]: accounts });
  return { ok: true, accounts };
}

function isValidFamily(family) {
  return typeof family === 'string' && Object.prototype.hasOwnProperty.call(FAMILY_PROVIDERS, family);
}

function generateAccountId(existingAccounts) {
  const used = new Set(
    (Array.isArray(existingAccounts) ? existingAccounts : [])
      .map((item) => item && item.accountId)
      .filter(Boolean)
  );

  for (let attempt = 0; attempt < 16; attempt += 1) {
    const bytes = new Uint8Array(4);
    crypto.getRandomValues(bytes);
    const hex = Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
    const candidate = 'acc_' + hex;
    if (!used.has(candidate)) {
      return candidate;
    }
  }

  return 'acc_' + Date.now().toString(16).slice(-8).padStart(8, '0');
}

function normalizeManagedAccount(raw) {
  if (!raw || typeof raw !== 'object' || !isValidFamily(raw.family)) {
    return null;
  }

  const accountId = sanitizeText(raw.accountId, 64);
  if (!accountId || !/^[A-Za-z0-9_-]+$/.test(accountId)) {
    return null;
  }

  const allowedProviders = FAMILY_PROVIDERS[raw.family];
  const rawProviders = Array.isArray(raw.providers) ? raw.providers : [];
  const seenProviders = new Set();
  const providers = [];

  for (let index = 0; index < rawProviders.length; index += 1) {
    const entry = rawProviders[index];
    const providerName = entry && typeof entry.provider === 'string' ? entry.provider : '';
    if (!allowedProviders.includes(providerName) || seenProviders.has(providerName)) {
      continue;
    }

    seenProviders.add(providerName);
    providers.push({
      provider: providerName,
      enabled: entry.enabled !== false,
    });
  }

  if (providers.length === 0) {
    return null;
  }

  const isGoogle = raw.family === 'Google';
  const authUser = isGoogle && Number.isInteger(raw.authUser) && raw.authUser >= 0 && raw.authUser <= MAX_AUTH_USER_INDEX
    ? raw.authUser
    : isGoogle
      ? 0
      : null;

  return {
    accountId,
    family: raw.family,
    label: sanitizeText(raw.label, MAX_ACCOUNT_LABEL_LENGTH),
    displayName: sanitizeText(raw.displayName, MAX_DISPLAY_NAME_LENGTH),
    accountHint: isGoogle ? sanitizeText(raw.accountHint, MAX_GOOGLE_EMAIL_LENGTH) : '',
    authUser,
    avatarUrl: isGoogle ? sanitizeAvatarUrl(raw.avatarUrl) : '',
    billingAccountId: isGoogle ? sanitizeBillingAccountId(raw.billingAccountId) : '',
    billingAccountName: isGoogle ? sanitizeText(raw.billingAccountName, MAX_BILLING_ACCOUNT_NAME_LENGTH) : '',
    enabled: raw.enabled !== false,
    providers,
  };
}

async function readManagedAccounts() {
  const data = await readStorage([STORAGE_KEY.managedAccounts]);
  const raw = data[STORAGE_KEY.managedAccounts];
  if (!Array.isArray(raw)) {
    return [];
  }

  const normalized = [];
  const seenIds = new Set();

  for (let index = 0; index < raw.length && normalized.length < MAX_MANAGED_ACCOUNTS; index += 1) {
    const item = normalizeManagedAccount(raw[index]);
    if (!item) {
      continue;
    }

    const dedupeKey = item.family + '|' + item.accountId;
    if (seenIds.has(dedupeKey)) {
      continue;
    }

    seenIds.add(dedupeKey);
    normalized.push(item);
  }

  return normalized;
}

async function writeManagedAccounts(accounts) {
  await writeStorage({ [STORAGE_KEY.managedAccounts]: accounts });
}

function buildEnabledEntriesMap(accounts) {
  const map = new Map();
  for (let index = 0; index < accounts.length; index += 1) {
    const account = accounts[index];
    if (!account || account.enabled === false) {
      continue;
    }

    for (let pIndex = 0; pIndex < account.providers.length; pIndex += 1) {
      const providerItem = account.providers[pIndex];
      if (!providerItem || providerItem.enabled === false) {
        continue;
      }

      map.set(leaseKeyOf(account.accountId, providerItem.provider), {
        account,
        provider: providerItem.provider,
      });
    }
  }

  return map;
}

function toDesktopAccountsPayload(accounts) {
  return {
    accounts: accounts.slice(0, MAX_MANAGED_ACCOUNTS).map((account) => {
      const isGoogle = account.family === 'Google';
      const accountEnabled = account.enabled !== false;
      const item = {
        accountId: account.accountId,
        family: account.family,
        label: sanitizeText(account.label, MAX_ACCOUNT_LABEL_LENGTH),
        providers: account.providers.map((providerItem) => ({
          provider: providerItem.provider,
          enabled: accountEnabled && providerItem.enabled !== false,
        })),
      };

      if (isGoogle) {
        const hint = sanitizeText(account.accountHint, MAX_GOOGLE_EMAIL_LENGTH);
        if (hint) {
          item.accountHint = hint;
        }
        if (Number.isInteger(account.authUser) && account.authUser >= 0 && account.authUser <= MAX_AUTH_USER_INDEX) {
          item.authUser = account.authUser;
        }
        const avatar = sanitizeAvatarUrl(account.avatarUrl);
        if (avatar) {
          item.avatarUrl = avatar;
        }
      }

      return item;
    }),
  };
}

async function syncManagedAccountsToDesktop(accountsOverride, configOverride) {
  const config = configOverride || await getConfig();
  const accounts = Array.isArray(accountsOverride) ? accountsOverride : await readManagedAccounts();

  if (!config.token) {
    if (accounts.length > 0) {
      await writeStorage({ [STORAGE_KEY.needsAccountSync]: true });
    }
    return {
      ok: false,
      paired: false,
      message: UNPAIRED_HINT,
    };
  }

  let response;
  try {
    response = await fetchWithTimeout(
      bridgeUrl(config.port, '/v1/bridge/accounts'),
      {
        method: 'PUT',
        headers: bridgeHeaders(config.token, config.pollSeconds, {
          'Content-Type': 'application/json',
        }),
        body: JSON.stringify(toDesktopAccountsPayload(accounts)),
      },
      8000
    );
  } catch (error) {
    await writeStorage({ [STORAGE_KEY.needsAccountSync]: true });
    return {
      ok: false,
      paired: true,
      message: '未能将账号配置同步至 Pawland（' + describeError(error) + '）。',
    };
  }

  if (response.status === 401) {
    await markUnpaired();
    return {
      ok: false,
      paired: false,
      message: UNPAIRED_HINT,
    };
  }

  if (response.status !== 200) {
    await writeStorage({ [STORAGE_KEY.needsAccountSync]: true });
    let serverError = '';
    try {
      const parsed = JSON.parse(response.responseText);
      if (parsed && typeof parsed.error === 'string') {
        serverError = parsed.error;
      }
    } catch (error) {
      // 响应非 JSON 时按状态码提示。
    }

    return {
      ok: false,
      paired: true,
      message: serverError || '同步账号配置失败（HTTP ' + response.status + '）。',
    };
  }

  await removeStorage([STORAGE_KEY.needsAccountSync]);

  let parsed = {};
  try {
    parsed = JSON.parse(response.responseText) || {};
  } catch (error) {
    // 已返回 200 即可视为接受。
  }

  return {
    ok: true,
    paired: true,
    accepted: parsed.accepted !== false,
    accountCount: Number(parsed.accountCount) || accounts.length,
    entryCount: Number(parsed.entryCount) || 0,
  };
}

function normalizeDiagTrigger(trigger) {
  return trigger === 'manual' ? 'manual' : 'auto';
}

function resolveGoogleAuthUser(task, discovered) {
  const list = Array.isArray(discovered) ? discovered : [];
  const rawHint = task && typeof task.accountHint === 'string' ? task.accountHint.trim() : '';

  if (rawHint) {
    const target = rawHint.toLowerCase();
    const matched = list.find(
      (item) => item && typeof item.email === 'string' && item.email.toLowerCase() === target
    );
    if (matched && Number.isInteger(matched.authUserIndex)) {
      return {
        authUserIndex: matched.authUserIndex,
        accountHint: matched.email || rawHint,
        match: 'email',
      };
    }
  }

  if (task && Number.isInteger(task.authUser) && task.authUser >= 0 && task.authUser <= MAX_AUTH_USER_INDEX) {
    const byIndex = list.find((item) => item && item.authUserIndex === task.authUser);
    return {
      authUserIndex: task.authUser,
      accountHint: rawHint || (byIndex && byIndex.email) || '',
      match: 'fallback',
    };
  }

  const primary = list.find((item) => item && item.authUserIndex === 0);
  return {
    authUserIndex: 0,
    accountHint: rawHint || (primary && primary.email) || '',
    match: 'default',
  };
}

/* -------------------------------------------------------------- 桥接推送 */

async function pushSnapshot(config, payload) {
  const body = Object.assign(
    {
      scriptVersion: EXTENSION_VERSION,
      fetchedAt: new Date().toISOString(),
    },
    payload
  );
  if (!body.diag) {
    delete body.diag;
  }

  const response = await fetchWithTimeout(
    bridgeUrl(config.port, '/v1/bridge/ingest'),
    {
      method: 'POST',
      headers: bridgeHeaders(config.token, config.pollSeconds, {
        'Content-Type': 'application/json',
      }),
      body: JSON.stringify(body),
    },
    15000
  );

  if (response.status === 401) {
    await markUnpaired();
    return { ok: false, message: UNPAIRED_HINT };
  }

  try {
    const parsed = JSON.parse(response.responseText);
    if (parsed && typeof parsed.message === 'string' && parsed.message) {
      return { ok: parsed.succeeded === true, message: parsed.message };
    }
  } catch (error) {
    // 响应无法解析时按状态码反馈结果。
  }

  return {
    ok: response.status >= 200 && response.status < 300,
    message: 'HTTP ' + response.status + '。',
  };
}

/* ------------------------------------------------------------ 5 个网页源 */

async function syncGemini(config, task, discovered) {
  const resolved = resolveGoogleAuthUser(task, discovered);
  const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
  const diag =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';authUser=' + resolved.authUserIndex +
    ';match=' + resolved.match +
    ';discovered=' + discoveredCount;
  const url =
    GEMINI_ORIGIN + GEMINI_PATH +
    '?query_signature=' + encodeURIComponent(GEMINI_SIGNATURE) +
    '&variables=' + encodeURIComponent(GEMINI_VARIABLES) +
    '&authuser=' + encodeURIComponent(String(resolved.authUserIndex));

  const response = await fetchWithTimeout(
    url,
    {
      method: 'GET',
      credentials: 'include',
      headers: {
        Accept: 'application/json',
      },
    },
    25000
  );

  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'GeminiWeb',
    statusCode: response.status,
    body: response.responseText,
    accountHint: resolved.accountHint || null,
    diag,
  });
}

async function readCookieFromGoogle(name) {
  for (let index = 0; index < GOOGLE_COOKIE_URLS.length; index += 1) {
    try {
      const cookie = await chrome.cookies.get({
        url: GOOGLE_COOKIE_URLS[index],
        name,
      });
      if (cookie && typeof cookie.value === 'string' && cookie.value) {
        return {
          value: cookie.value,
          source: GOOGLE_COOKIE_SOURCE_CODES[index] || 'other',
        };
      }
    } catch (error) {
      // 未授权的回退域跳过，继续检查下一个已授权地址。
    }
  }

  return { value: '', source: 'none' };
}

async function ensureGoogleHeaderRules(force) {
  if (force) {
    antigravityHeaderRuleReady = false;
  }

  if (antigravityHeaderRuleReady) {
    return true;
  }

  if (antigravityHeaderRuleTask) {
    return antigravityHeaderRuleTask;
  }

  if (
    !chrome.declarativeNetRequest
    || typeof chrome.declarativeNetRequest.updateSessionRules !== 'function'
  ) {
    return false;
  }

  antigravityHeaderRuleTask = (async () => {
    try {
      // 清理旧版本写入的动态规则，统一改为仅限后台非标签页请求的会话规则。
      if (typeof chrome.declarativeNetRequest.updateDynamicRules === 'function') {
        try {
          await chrome.declarativeNetRequest.updateDynamicRules({
            removeRuleIds: GOOGLE_DNR_RULE_IDS,
          });
        } catch (cleanupError) {
          // 清理旧动态规则失败时不阻断会话规则注册。
        }
      }

      await chrome.declarativeNetRequest.updateSessionRules({
        removeRuleIds: GOOGLE_DNR_RULE_IDS,
        addRules: [
          {
            id: ANTIGRAVITY_DNR_RULE_ID,
            priority: 1,
            action: {
              type: 'modifyHeaders',
              requestHeaders: [
                { header: 'Origin', operation: 'set', value: ANTIGRAVITY_ORIGIN },
              ],
            },
            condition: {
              urlFilter: '||aicode.clients6.google.com/$rpc/',
              tabIds: [-1],
              resourceTypes: ['xmlhttprequest', 'other'],
            },
          },
          {
            id: GOOGLE_LIST_ACCOUNTS_DNR_RULE_ID,
            priority: 1,
            action: {
              type: 'modifyHeaders',
              requestHeaders: [
                { header: 'Origin', operation: 'set', value: GEMINI_ORIGIN },
                { header: 'Referer', operation: 'set', value: GEMINI_ORIGIN + '/' },
              ],
            },
            condition: {
              urlFilter: '||accounts.google.com/ListAccounts',
              tabIds: [-1],
              resourceTypes: ['xmlhttprequest', 'other'],
            },
          },
          {
            id: AISTUDIO_MAKERSUITE_DNR_RULE_ID,
            priority: 1,
            action: {
              type: 'modifyHeaders',
              requestHeaders: [
                { header: 'Origin', operation: 'set', value: AISTUDIO_ORIGIN },
                { header: 'Referer', operation: 'set', value: AISTUDIO_ORIGIN + '/' },
              ],
            },
            condition: {
              urlFilter: '||alkalimakersuite-pa.clients6.google.com/$rpc/',
              tabIds: [-1],
              resourceTypes: ['xmlhttprequest', 'other'],
            },
          },
          {
            id: AISTUDIO_CLOUDCONSOLE_DNR_RULE_ID,
            priority: 1,
            action: {
              type: 'modifyHeaders',
              requestHeaders: [
                { header: 'Origin', operation: 'set', value: AISTUDIO_ORIGIN },
                { header: 'Referer', operation: 'set', value: AISTUDIO_ORIGIN + '/' },
              ],
            },
            condition: {
              urlFilter: '||cloudconsole-pa.clients6.google.com/$rpc/',
              tabIds: [-1],
              resourceTypes: ['xmlhttprequest', 'other'],
            },
          },
        ],
      });
      antigravityHeaderRuleReady = true;
      return true;
    } catch (error) {
      antigravityHeaderRuleReady = false;
      return false;
    } finally {
      antigravityHeaderRuleTask = null;
    }
  })();

  return antigravityHeaderRuleTask;
}

async function buildGoogleSapisidAuth(origin, loginSite) {
  const [sapisidEntry, sapisid3pEntry, sapisid1pEntry] = await Promise.all([
    readCookieFromGoogle('SAPISID'),
    readCookieFromGoogle('__Secure-3PAPISID'),
    readCookieFromGoogle('__Secure-1PAPISID'),
  ]);
  const sapisid = sapisidEntry.value;
  const sapisid3p = sapisid3pEntry.value;
  const sapisid1p = sapisid1pEntry.value;

  const primary = sapisid || sapisid3p || sapisid1p;
  if (!primary) {
    return {
      ok: false,
      message: '未读取到 Google 登录态，请先在浏览器中登录 ' + loginSite + ' 后重试。',
    };
  }

  const timestamp = Math.floor(Date.now() / 1000);
  const authParts = [];
  try {
    if (sapisid) {
      const digest = await sha1Hex(timestamp + ' ' + sapisid + ' ' + origin);
      authParts.push('SAPISIDHASH ' + timestamp + '_' + digest);
    }
    if (sapisid1p) {
      const digest1p = await sha1Hex(timestamp + ' ' + sapisid1p + ' ' + origin);
      authParts.push('SAPISID1PHASH ' + timestamp + '_' + digest1p);
    }
    if (sapisid3p) {
      const digest3p = await sha1Hex(timestamp + ' ' + sapisid3p + ' ' + origin);
      authParts.push('SAPISID3PHASH ' + timestamp + '_' + digest3p);
    }
  } catch (error) {
    return { ok: false, message: '当前环境无法计算请求签名：' + describeError(error) + '。' };
  }

  const cookieBits = (sapisid ? '1' : '0') + (sapisid1p ? '1' : '0') + (sapisid3p ? '1' : '0');
  const cookieSource = sapisid
    ? sapisidEntry.source
    : (sapisid3p ? sapisid3pEntry.source : (sapisid1p ? sapisid1pEntry.source : 'none'));

  return {
    ok: true,
    authorization: authParts.join(' '),
    cookieBits,
    cookieSource,
  };
}

async function syncAntigravity(config, task, discovered) {
  const resolved = resolveGoogleAuthUser(task, discovered);
  const auth = await buildGoogleSapisidAuth(ANTIGRAVITY_ORIGIN, 'antigravity.google.com');
  if (!auth.ok) {
    return { ok: false, message: auth.message };
  }

  const dnrReady = await ensureGoogleHeaderRules();

  const response = await fetchWithTimeout(
    ANTIGRAVITY_API,
    {
      method: 'POST',
      credentials: 'include',
      body: '',
      headers: {
        'Content-Type': 'application/json+protobuf',
        'x-goog-api-key': ANTIGRAVITY_API_KEY,
        'x-user-agent': ANTIGRAVITY_USER_AGENT,
        'x-goog-authuser': String(resolved.authUserIndex),
        Authorization: auth.authorization,
      },
    },
    25000
  );

  const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
  const diag =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';authUser=' + resolved.authUserIndex +
    ';match=' + resolved.match +
    ';discovered=' + discoveredCount +
    ';cookies=' + auth.cookieBits +
    ';src=' + auth.cookieSource +
    ';dnr=' + (dnrReady ? '1' : '0');

  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'AntigravityWeb',
    statusCode: response.status,
    body: response.responseText,
    diag,
  });
}

function extractWizAuth(html) {
  const source = String(html || '');
  const token = source.match(/"SNlM0e"\s*:\s*"([^"]+)"/);
  const build = source.match(/"cfb2h"\s*:\s*"([^"]+)"/);
  const fsid = source.match(/"FdrFJe"\s*:\s*"([^"]+)"/) || source.match(/"FdrFJe"\s*:\s*(-?\d+)/);

  return {
    token: token ? token[1] : '',
    bl: build ? build[1] : '',
    fsid: fsid ? String(fsid[1]) : '',
  };
}

function describeBatchSetupFailure(response) {
  const body = String(response.responseText || '').trimStart();
  const isLoginPage = body.charAt(0) === '<' || body.indexOf('accounts.google.com') >= 0;

  if (isLoginPage) {
    return BATCH_LOGIN_MARKER;
  }

  return body.length <= BATCH_FAILURE_BODY_LIMIT
    ? body
    : body.slice(0, BATCH_FAILURE_BODY_LIMIT);
}

async function readStorageMap(storageKey) {
  const data = await readStorage([storageKey]);
  const stored = data[storageKey];
  return stored && typeof stored === 'object' ? Object.assign({}, stored) : {};
}

async function saveStorageMapEntry(storageKey, entryKey, value) {
  const map = await readStorageMap(storageKey);
  map[entryKey] = value;
  await writeStorage({ [storageKey]: map });
}

async function deleteStorageMapEntry(storageKey, entryKey) {
  const map = await readStorageMap(storageKey);
  if (!Object.prototype.hasOwnProperty.call(map, entryKey)) {
    return;
  }

  delete map[entryKey];
  await writeStorage({ [storageKey]: map });
}

function needsBatchRetry(response, rpcId) {
  if (!response) {
    return false;
  }

  if (response.status === 400 || response.status === 401 || response.status === 403) {
    return true;
  }

  return response.status >= 200
    && response.status < 300
    && String(response.responseText || '').indexOf(rpcId) < 0;
}

async function fetchStitchAuth(accountId, authUserIndex) {
  const url = STITCH_ORIGIN + '/u/' + authUserIndex + '/settings';
  const response = await fetchWithTimeout(
    url,
    {
      method: 'GET',
      credentials: 'include',
      headers: {
        Accept: 'text/html,application/xhtml+xml',
      },
    },
    20000
  );

  const parsed = extractWizAuth(response.responseText);
  if (response.status === 200 && parsed.token) {
    await saveStorageMapEntry(STORAGE_KEY.stitchTokens, accountId, parsed.token);
    return { token: parsed.token, bl: parsed.bl, status: response.status, body: '' };
  }

  return {
    token: '',
    bl: '',
    status: response.status,
    body: describeBatchSetupFailure(response),
  };
}

function postStitchBatch(authUserIndex, auth) {
  const sourcePath = encodeURIComponent('/u/' + authUserIndex + '/settings');
  const base =
    STITCH_ORIGIN + '/u/' + authUserIndex + '/_/Nemo/data/batchexecute' +
    '?rpcids=' + encodeURIComponent(STITCH_RPC_ID) +
    '&source-path=' + sourcePath +
    '&rt=c';
  const url = auth.bl ? base + '&bl=' + encodeURIComponent(auth.bl) : base;

  return fetchWithTimeout(
    url,
    {
      method: 'POST',
      credentials: 'include',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
        Accept: '*/*',
      },
      body: 'f.req=' + encodeURIComponent(STITCH_FREQ) + '&at=' + encodeURIComponent(auth.token),
    },
    25000
  );
}

async function syncStitch(config, task, discovered) {
  const resolved = resolveGoogleAuthUser(task, discovered);
  const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
  const diagPrefix =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';authUser=' + resolved.authUserIndex +
    ';match=' + resolved.match +
    ';discovered=' + discoveredCount;
  const tokensMap = await readStorageMap(STORAGE_KEY.stitchTokens);
  const cached = typeof tokensMap[task.accountId] === 'string' ? tokensMap[task.accountId] : '';
  const usedCachedToken = Boolean(cached);

  let auth = { token: cached, bl: '', status: 0, body: '' };
  if (!auth.token) {
    auth = await fetchStitchAuth(task.accountId, resolved.authUserIndex);
  }

  if (!auth.token) {
    return pushSnapshot(config, {
      accountId: task.accountId,
      provider: 'StitchWeb',
      statusCode: auth.status,
      body: auth.body,
      diag: diagPrefix + ';token=none',
    });
  }

  let response = await postStitchBatch(resolved.authUserIndex, auth);
  let retried = false;

  // 仅在使用缓存令牌失败时清空该账号缓存并刷新重试一次。
  if (usedCachedToken && needsBatchRetry(response, STITCH_RPC_ID)) {
    retried = true;
    await deleteStorageMapEntry(STORAGE_KEY.stitchTokens, task.accountId);
    const refreshed = await fetchStitchAuth(task.accountId, resolved.authUserIndex);
    response = refreshed.token
      ? await postStitchBatch(resolved.authUserIndex, refreshed)
      : { status: refreshed.status, responseText: refreshed.body };
  }

  const tokenSource = retried ? 'retry' : (usedCachedToken ? 'cache' : 'live');
  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'StitchWeb',
    statusCode: response.status,
    body: response.responseText,
    diag: diagPrefix + ';token=' + tokenSource,
  });
}

async function fetchFlowAuth(accountId, authUserIndex) {
  const url = FLOW_ORIGIN + '/u/' + authUserIndex + '/';
  const response = await fetchWithTimeout(
    url,
    {
      method: 'GET',
      credentials: 'include',
      headers: {
        Accept: 'text/html,application/xhtml+xml',
      },
    },
    20000
  );

  const parsed = extractWizAuth(response.responseText);
  if (response.status === 200 && parsed.token) {
    const authData = {
      snlm0e: parsed.token,
      bl: parsed.bl,
      fsid: parsed.fsid,
    };
    await saveStorageMapEntry(STORAGE_KEY.flowTokens, accountId, authData);
    return {
      snlm0e: authData.snlm0e,
      bl: authData.bl,
      fsid: authData.fsid,
      status: response.status,
      body: '',
    };
  }

  return {
    snlm0e: '',
    bl: '',
    fsid: '',
    status: response.status,
    body: describeBatchSetupFailure(response),
  };
}

function postFlowBatch(authUserIndex, auth) {
  const params = new URLSearchParams({
    rpcids: FLOW_RPC_ID,
    'source-path': '/u/' + authUserIndex + '/',
  });
  if (auth.bl) {
    params.set('bl', auth.bl);
  }
  if (auth.fsid) {
    params.set('f.sid', auth.fsid);
  }
  params.set('hl', 'zh-CN');
  params.set('rt', 'c');

  const url =
    FLOW_ORIGIN + '/u/' + authUserIndex + '/_/AiSandboxAngularFrontend/data/batchexecute?' +
    params.toString();
  const body = new URLSearchParams({
    'f.req': FLOW_FREQ,
    at: auth.snlm0e,
  }).toString();

  return fetchWithTimeout(
    url,
    {
      method: 'POST',
      credentials: 'include',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
        Accept: '*/*',
      },
      body,
    },
    25000
  );
}

async function syncGoogleFlow(config, task, discovered) {
  const resolved = resolveGoogleAuthUser(task, discovered);
  const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
  const diagPrefix =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';authUser=' + resolved.authUserIndex +
    ';match=' + resolved.match +
    ';discovered=' + discoveredCount;
  const tokensMap = await readStorageMap(STORAGE_KEY.flowTokens);
  const cachedEntry = tokensMap[task.accountId];
  const cached = cachedEntry && typeof cachedEntry === 'object' && typeof cachedEntry.snlm0e === 'string'
    ? {
      snlm0e: cachedEntry.snlm0e,
      bl: typeof cachedEntry.bl === 'string' ? cachedEntry.bl : '',
      fsid: typeof cachedEntry.fsid === 'string' ? cachedEntry.fsid : '',
    }
    : null;
  const usedCachedToken = Boolean(cached && cached.snlm0e);

  let auth = usedCachedToken
    ? { snlm0e: cached.snlm0e, bl: cached.bl, fsid: cached.fsid, status: 0, body: '' }
    : await fetchFlowAuth(task.accountId, resolved.authUserIndex);

  if (!auth.snlm0e) {
    return pushSnapshot(config, {
      accountId: task.accountId,
      provider: 'GoogleFlowWeb',
      statusCode: auth.status,
      body: auth.body,
      accountHint: resolved.accountHint || null,
      diag: diagPrefix + ';token=none',
    });
  }

  let response = await postFlowBatch(resolved.authUserIndex, auth);
  let retried = false;

  // 仅在使用缓存令牌失败时清空该账号缓存并刷新重试一次。
  if (usedCachedToken && needsBatchRetry(response, FLOW_RPC_ID)) {
    retried = true;
    await deleteStorageMapEntry(STORAGE_KEY.flowTokens, task.accountId);
    const refreshed = await fetchFlowAuth(task.accountId, resolved.authUserIndex);
    response = refreshed.snlm0e
      ? await postFlowBatch(resolved.authUserIndex, refreshed)
      : { status: refreshed.status, responseText: refreshed.body };
  }

  const tokenSource = retried ? 'retry' : (usedCachedToken ? 'cache' : 'live');
  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'GoogleFlowWeb',
    statusCode: response.status,
    body: response.responseText,
    accountHint: resolved.accountHint || null,
    diag: diagPrefix + ';token=' + tokenSource,
  });
}

async function fetchAiStudioApiKey(authUserIndex) {
  const url = AISTUDIO_ORIGIN + '/u/' + authUserIndex + '/billing';
  const response = await fetchWithTimeout(
    url,
    {
      method: 'GET',
      credentials: 'include',
      headers: {
        Accept: 'text/html,application/xhtml+xml',
      },
    },
    20000
  );

  const match = String(response.responseText || '').match(AISTUDIO_API_KEY_PATTERN);
  if (response.status === 200 && match && match[1]) {
    const apiKey = match[1];
    await saveStorageMapEntry(STORAGE_KEY.aiStudioApiKey, String(authUserIndex), apiKey);
    return { ok: true, apiKey, fromCache: false, status: response.status };
  }

  if (response.status === 401 || response.status === 403 || response.status === 200) {
    return {
      ok: false,
      status: response.status === 200 ? 401 : response.status,
      responseText: describeBatchSetupFailure(response),
      message: 'Gemini API 网页登录已失效，请在浏览器中重新登录 aistudio.google.com 后重新同步。',
    };
  }

  return {
    ok: false,
    status: response.status,
    responseText: describeBatchSetupFailure(response),
    message: '未能读取 Gemini API 接口密钥（HTTP ' + response.status + '）。',
  };
}

async function resolveAiStudioApiKey(authUserIndex) {
  const map = await readStorageMap(STORAGE_KEY.aiStudioApiKey);
  const cached = typeof map[String(authUserIndex)] === 'string' ? map[String(authUserIndex)].trim() : '';
  if (cached) {
    return { ok: true, apiKey: cached, fromCache: true, status: 200 };
  }

  return fetchAiStudioApiKey(authUserIndex);
}

function isAiStudioApiKeyInvalid(response) {
  if (!response || (response.status !== 400 && response.status !== 403)) {
    return false;
  }

  const text = String(response.responseText || '');
  return text.indexOf('API_KEY_INVALID') >= 0 || text.indexOf('API key') >= 0;
}

function aiStudioRpcHeaders(authorization, apiKey, authUserIndex) {
  return {
    Authorization: authorization,
    'Content-Type': 'application/json+protobuf',
    'X-User-Agent': AISTUDIO_USER_AGENT,
    'X-Goog-Api-Key': apiKey,
    'X-Goog-AuthUser': String(authUserIndex),
  };
}

function postMakerSuiteRpc(methodName, authorization, apiKey, authUserIndex, payload) {
  return fetchWithTimeout(
    AISTUDIO_MAKERSUITE_BASE + methodName,
    {
      method: 'POST',
      credentials: 'include',
      headers: aiStudioRpcHeaders(authorization, apiKey, authUserIndex),
      body: JSON.stringify(payload),
    },
    25000
  );
}

function buildBillingSduiPayload(billingAccountId, now) {
  const current = now instanceof Date ? now : new Date();
  const year = current.getFullYear();
  const month = current.getMonth() + 1;

  return [
    'BILLING_OVERVIEW_AI_STUDIO',
    [
      [
        ['customer', [null, null, 'aistudio']],
        ['billingAccountId', [null, null, billingAccountId]],
        ['serviceIds', [null, null, null, null, null, [[[null, null, AISTUDIO_SERVICE_ID]]]]],
        ['startDate', [null, null, null, null, [[['year', [null, year]], ['month', [null, month]], ['day', [null, 1]]]]]],
        ['featureFlags', [null, null, null, null, null, [[[null, null, 'BillingCostOverview_EnableCharting:true'], [null, null, 'BillingCostOverview_AutoflexCalculation:true']]]]],
        ['chartTitle', [null, null, '结算账号的 Gemini API 费用']],
      ],
    ],
    [null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, ['zh-CN']],
    '14',
    null,
    null,
    null,
    [4, '14'],
  ];
}

function postBillingSdui(authorization, apiKey, authUserIndex, billingAccountId) {
  return fetchWithTimeout(
    AISTUDIO_SDUI_API,
    {
      method: 'POST',
      credentials: 'include',
      headers: aiStudioRpcHeaders(authorization, apiKey, authUserIndex),
      body: JSON.stringify(buildBillingSduiPayload(billingAccountId, new Date())),
    },
    25000
  );
}

function decodeBasicHtmlEntities(text) {
  const map = {
    '&nbsp;': ' ',
    '&#36;': '$',
    '&amp;': '&',
    '&lt;': '<',
    '&gt;': '>',
    '&quot;': '"',
    '&#39;': "'",
  };

  return String(text === undefined || text === null ? '' : text).replace(
    /&(?:nbsp|#36|amp|lt|gt|quot|#39);/gi,
    (entity) => map[entity.toLowerCase()] || entity
  );
}

function parseAiStudioPrepaySummaryEbp(pageHtml) {
  const hintLinkMatch = pageHtml.match(AISTUDIO_PREPAY_HINT_LINK_PATTERN);
  if (!hintLinkMatch) {
    return '';
  }

  const tokenMatch = hintLinkMatch[0].match(AISTUDIO_PREPAY_REF_TOKEN_PATTERN);
  if (!tokenMatch || typeof tokenMatch[1] !== 'string') {
    return '';
  }

  try {
    const parsed = JSON.parse(decodeBasicHtmlEntities(tokenMatch[1]));
    return Array.isArray(parsed) && typeof parsed[1] === 'string' ? parsed[1].trim() : '';
  } catch (error) {
    return '';
  }
}

function cleanAiStudioPrepayCell(value) {
  if (typeof value !== 'string') {
    return '';
  }

  return sanitizeText(decodeBasicHtmlEntities(value), 128);
}

function parseAiStudioPrepayLots(prepayHtml) {
  const dsMatch = String(prepayHtml || '').match(AISTUDIO_PREPAY_DS0_PATTERN);
  if (!dsMatch || typeof dsMatch[1] !== 'string') {
    return [];
  }

  const data = JSON.parse(dsMatch[1]);
  const rows = Array.isArray(data) && Array.isArray(data[0]) ? data[0] : [];
  const lots = [];

  for (let index = 0; index < rows.length; index += 1) {
    const row = rows[index];
    if (!Array.isArray(row)) {
      continue;
    }

    // 仅提取前 3 列（购买时间、剩余金额、过期时间），严格丢弃 index >= 3 的内部 ID 与令牌字段。
    const purchased = cleanAiStudioPrepayCell(row[0]);
    const amount = cleanAiStudioPrepayCell(row[1]);
    const expires = cleanAiStudioPrepayCell(row[2]);
    if (!amount) {
      continue;
    }

    lots.push({ purchased, amount, expires });
  }

  return lots;
}

async function fetchAiStudioPrepayBody(authorization, apiKey, authUserIndex, billingAccountId) {
  const portalResponse = await postMakerSuiteRpc(
    'GetEmbeddedPortalParameters',
    authorization,
    apiKey,
    authUserIndex,
    ['billingAccounts/' + billingAccountId, 1]
  );
  if (!portalResponse || portalResponse.status < 200 || portalResponse.status >= 300) {
    return null;
  }

  const stripped = String(portalResponse.responseText || '').replace(/^\)\]\}'\s*/, '').trim();
  if (!stripped) {
    return null;
  }

  let parsed;
  try {
    parsed = JSON.parse(stripped);
  } catch (error) {
    return null;
  }

  const landingEbp = Array.isArray(parsed) && typeof parsed[0] === 'string' ? parsed[0].trim() : '';
  if (!landingEbp) {
    return null;
  }

  const pageUrl =
    `${AISTUDIO_PAYMENTS_ORIGIN}/payments/u/${authUserIndex}/embedded_landing_page` +
    `?ebp=${encodeURIComponent(landingEbp)}` +
    `&eo=${encodeURIComponent(AISTUDIO_ORIGIN)}` +
    `&origin=${encodeURIComponent(AISTUDIO_ORIGIN)}` +
    '&mm=e&hl=en';
  const pageResponse = await fetchWithTimeout(
    pageUrl,
    {
      method: 'GET',
      credentials: 'include',
      headers: {
        Accept: 'text/html,application/xhtml+xml',
      },
    },
    25000
  );
  if (!pageResponse || pageResponse.status < 200 || pageResponse.status >= 300) {
    return null;
  }

  const pageHtml = String(pageResponse.responseText || '');
  const headlineMatch = pageHtml.match(AISTUDIO_PREPAY_HEADLINE_PATTERN);
  const headline = headlineMatch && typeof headlineMatch[1] === 'string'
    ? decodeBasicHtmlEntities(headlineMatch[1]).trim()
    : '';

  let lots = [];
  const summaryEbp = parseAiStudioPrepaySummaryEbp(pageHtml);
  if (summaryEbp) {
    try {
      const prepayUrl =
        `${AISTUDIO_PAYMENTS_ORIGIN}/gp/w/u/${authUserIndex}/embedded/prepaycredits` +
        `?ebp=${encodeURIComponent(summaryEbp)}` +
        `&origin=${encodeURIComponent(AISTUDIO_ORIGIN)}` +
        `&style=${encodeURIComponent(':nav=PT;tn=ais;m2')}` +
        '&hl=en';
      const prepayResponse = await fetchWithTimeout(
        prepayUrl,
        {
          method: 'GET',
          credentials: 'include',
          headers: {
            Accept: 'text/html,application/xhtml+xml',
          },
        },
        25000
      );
      if (prepayResponse && prepayResponse.status >= 200 && prepayResponse.status < 300) {
        lots = parseAiStudioPrepayLots(prepayResponse.responseText);
      }
    } catch (error) {
      lots = [];
    }
  }

  if (!headline && lots.length === 0) {
    return null;
  }

  return JSON.stringify(lots.length > 0 ? { headline: headline || null, lots } : { headline });
}

function parseAiStudioBillingAccounts(rawText) {
  const stripped = String(rawText || '').replace(/^\)\]\}'\s*/, '').trim();
  if (!stripped) {
    return [];
  }

  let parsed;
  try {
    parsed = JSON.parse(stripped);
  } catch (error) {
    return [];
  }

  const rows = Array.isArray(parsed) && Array.isArray(parsed[0]) ? parsed[0] : [];
  const accounts = [];
  const seen = new Set();

  for (let index = 0; index < rows.length; index += 1) {
    const row = rows[index];
    if (!Array.isArray(row)) {
      continue;
    }

    const billingAccountId = sanitizeBillingAccountId(row[0]);
    if (!billingAccountId || seen.has(billingAccountId)) {
      continue;
    }

    seen.add(billingAccountId);
    accounts.push({
      billingAccountId,
      displayName: sanitizeText(row[1], MAX_BILLING_ACCOUNT_NAME_LENGTH) || '结算账号',
      currency: sanitizeText(row[2], 16),
    });
  }

  return accounts;
}

async function listAiStudioBillingAccounts(authUserIndex, authOverride, keyOverride) {
  const auth = authOverride || await buildGoogleSapisidAuth(AISTUDIO_ORIGIN, 'aistudio.google.com');
  if (!auth.ok) {
    return { ok: false, status: 401, responseText: '', accounts: [], message: auth.message };
  }

  const dnrReady = await ensureGoogleHeaderRules();
  let keyResult = keyOverride || await resolveAiStudioApiKey(authUserIndex);
  if (!keyResult.ok) {
    return {
      ok: false,
      status: keyResult.status || 0,
      responseText: keyResult.responseText || '',
      accounts: [],
      message: keyResult.message,
      auth,
      dnrReady,
    };
  }

  let apiKey = keyResult.apiKey;
  let fromCache = keyResult.fromCache;
  let response = await postMakerSuiteRpc('ListBillingAccounts', auth.authorization, apiKey, authUserIndex, []);

  if (fromCache && isAiStudioApiKeyInvalid(response)) {
    await deleteStorageMapEntry(STORAGE_KEY.aiStudioApiKey, String(authUserIndex));
    const refreshed = await fetchAiStudioApiKey(authUserIndex);
    if (refreshed.ok) {
      apiKey = refreshed.apiKey;
      fromCache = false;
      response = await postMakerSuiteRpc('ListBillingAccounts', auth.authorization, apiKey, authUserIndex, []);
    }
  }

  if (response.status < 200 || response.status >= 300) {
    return {
      ok: false,
      status: response.status,
      responseText: response.responseText,
      accounts: [],
      message: response.status === 401 || response.status === 403
        ? 'Gemini API 网页登录已失效，请在浏览器中重新登录 aistudio.google.com 后重新同步。'
        : '扫描结算账号失败（HTTP ' + response.status + '）。',
      auth,
      dnrReady,
    };
  }

  return {
    ok: true,
    status: response.status,
    accounts: parseAiStudioBillingAccounts(response.responseText),
    auth,
    apiKey,
    fromCache,
    dnrReady,
  };
}

async function syncAiStudioBilling(config, task, discovered) {
  const resolved = resolveGoogleAuthUser(task, discovered);
  const auth = await buildGoogleSapisidAuth(AISTUDIO_ORIGIN, 'aistudio.google.com');
  if (!auth.ok) {
    return { ok: false, message: auth.message };
  }

  const dnrReady = await ensureGoogleHeaderRules();
  const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
  const diagBase =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';authUser=' + resolved.authUserIndex +
    ';match=' + resolved.match +
    ';discovered=' + discoveredCount +
    ';cookies=' + auth.cookieBits +
    ';src=' + auth.cookieSource +
    ';dnr=' + (dnrReady ? '1' : '0');

  let keyResult = await resolveAiStudioApiKey(resolved.authUserIndex);
  if (!keyResult.ok) {
    if (keyResult.status === 401 || keyResult.status === 403) {
      return pushSnapshot(config, {
        accountId: task.accountId,
        provider: 'AiStudioBillingWeb',
        statusCode: keyResult.status,
        body: keyResult.responseText || '',
        accountHint: resolved.accountHint || null,
        diag: diagBase + ';key=none',
      });
    }
    return { ok: false, message: keyResult.message };
  }

  let apiKey = keyResult.apiKey;
  let fromCache = keyResult.fromCache;
  let billingAccountId = sanitizeBillingAccountId(task && task.billingAccountId);

  if (!billingAccountId) {
    const listResult = await listAiStudioBillingAccounts(resolved.authUserIndex, auth, keyResult);
    if (!listResult.ok) {
      if (listResult.status === 401 || listResult.status === 403) {
        return pushSnapshot(config, {
          accountId: task.accountId,
          provider: 'AiStudioBillingWeb',
          statusCode: listResult.status,
          body: listResult.responseText || '',
          accountHint: resolved.accountHint || null,
          diag: diagBase + ';list=fail',
        });
      }
      return { ok: false, message: listResult.message };
    }

    if (listResult.accounts.length === 0) {
      return {
        ok: false,
        message: '未检测到可用的 Gemini API 结算账号，请确认已在 aistudio.google.com/billing 开通结算。',
      };
    }

    billingAccountId = listResult.accounts[0].billingAccountId;
    apiKey = listResult.apiKey;
    fromCache = listResult.fromCache;
  }

  let [creditsResponse, sduiResponse, prepayBody] = await Promise.all([
    postMakerSuiteRpc('BatchGetCredits', auth.authorization, apiKey, resolved.authUserIndex, [['billingAccounts/' + billingAccountId]]),
    postBillingSdui(auth.authorization, apiKey, resolved.authUserIndex, billingAccountId).catch(() => null),
    fetchAiStudioPrepayBody(auth.authorization, apiKey, resolved.authUserIndex, billingAccountId).catch(() => null),
  ]);

  if (fromCache && isAiStudioApiKeyInvalid(creditsResponse)) {
    await deleteStorageMapEntry(STORAGE_KEY.aiStudioApiKey, String(resolved.authUserIndex));
    const refreshed = await fetchAiStudioApiKey(resolved.authUserIndex);
    if (refreshed.ok) {
      apiKey = refreshed.apiKey;
      [creditsResponse, sduiResponse, prepayBody] = await Promise.all([
        postMakerSuiteRpc('BatchGetCredits', auth.authorization, apiKey, resolved.authUserIndex, [['billingAccounts/' + billingAccountId]]),
        postBillingSdui(auth.authorization, apiKey, resolved.authUserIndex, billingAccountId).catch(() => null),
        fetchAiStudioPrepayBody(auth.authorization, apiKey, resolved.authUserIndex, billingAccountId).catch(() => null),
      ]);
    }
  }

  const costBody = sduiResponse && sduiResponse.status >= 200 && sduiResponse.status < 300
    ? sduiResponse.responseText
    : null;
  const normalizedPrepayBody = typeof prepayBody === 'string' && prepayBody ? prepayBody : null;
  const diag = diagBase + ';cost=' + (costBody ? '1' : '0') + ';prepay=' + (normalizedPrepayBody ? '1' : '0');

  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'AiStudioBillingWeb',
    statusCode: creditsResponse.status,
    body: creditsResponse.responseText,
    costBody,
    prepayBody: normalizedPrepayBody,
    accountHint: resolved.accountHint || null,
    diag,
  });
}

function postWorkBuddy(origin, path, payload) {
  return fetchWithTimeout(
    origin + path,
    {
      method: 'POST',
      credentials: 'include',
      headers: {
        'Content-Type': 'application/json',
        'X-Client-Platform': 'web',
      },
      body: JSON.stringify(payload),
    },
    25000
  );
}

async function syncWorkBuddy(config, task) {
  const data = await readStorage([STORAGE_KEY.workbuddyHost]);
  const savedHost = typeof data[STORAGE_KEY.workbuddyHost] === 'string'
    ? data[STORAGE_KEY.workbuddyHost].trim()
    : '';
  const host = isWorkBuddyHost(savedHost) ? savedHost : WORKBUDDY_DEFAULT_HOST;
  const origin = 'https://' + host;

  const [response, freeResponse, paidResponse] = await Promise.all([
    postWorkBuddy(origin, WORKBUDDY_SUMMARY_PATH, {}),
    postWorkBuddy(origin, WORKBUDDY_FREE_PACKAGES_PATH, {
      PageNumber: 1,
      PageSize: 200,
      Status: [0],
      PackageCodes: WORKBUDDY_ACTIVE_PACKAGE_CODES,
    }).catch(() => null),
    postWorkBuddy(origin, WORKBUDDY_PAID_PACKAGES_PATH, {
      PageNumber: 1,
      PageSize: 200,
      Status: [0],
      PackageCodes: WORKBUDDY_PAID_PACKAGE_CODES,
    }).catch(() => null),
  ]);

  const freePackagesBody = freeResponse && freeResponse.status >= 200 && freeResponse.status < 300
    ? freeResponse.responseText
    : null;
  const paidPackagesBody = paidResponse && paidResponse.status >= 200 && paidResponse.status < 300
    ? paidResponse.responseText
    : null;

  const hostSource = isWorkBuddyHost(savedHost) ? 'cache' : 'default';
  const diag =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';host=' + hostSource;

  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'WorkBuddy',
    statusCode: response.status,
    body: response.responseText,
    freePackagesBody,
    paidPackagesBody,
    diag,
  });
}

function buildDeepSeekRange(now) {
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 0, 0, 0, 0);
  const end = new Date(start.getTime());
  end.setDate(end.getDate() + 1);

  return {
    start: Math.floor(start.getTime() / 1000),
    end: Math.floor(end.getTime() / 1000),
    tz: -now.getTimezoneOffset() * 60,
  };
}

function firstFailureStatus(statuses) {
  for (let index = 0; index < statuses.length; index += 1) {
    if (statuses[index] < 200 || statuses[index] >= 300) {
      return statuses[index];
    }
  }

  return 200;
}

async function syncDeepSeek(config, task) {
  const data = await readStorage([STORAGE_KEY.deepseekToken]);
  const bearer = typeof data[STORAGE_KEY.deepseekToken] === 'string'
    ? data[STORAGE_KEY.deepseekToken].trim()
    : '';

  if (!bearer) {
    return {
      ok: false,
      message: '未缓存登录令牌：请先打开一次 platform.deepseek.com。',
    };
  }

  const range = buildDeepSeekRange(new Date());
  const query = '?start=' + range.start + '&end=' + range.end + '&tz=' + range.tz;
  const headers = {
    Authorization: 'Bearer ' + bearer,
    Accept: 'application/json',
  };
  const base = 'https://' + DEEPSEEK_HOST;

  const [summary, amount, cost] = await Promise.all(
    [DEEPSEEK_SUMMARY_PATH, DEEPSEEK_AMOUNT_PATH + query, DEEPSEEK_COST_PATH + query].map((path) =>
      fetchWithTimeout(base + path, { method: 'GET', headers }, 25000).catch(() => null)
    )
  );

  if (!summary || !amount || !cost) {
    return { ok: false, message: 'DeepSeek 额度接口请求失败，请检查网络后重试。' };
  }

  const statusCode = firstFailureStatus([summary.status, amount.status, cost.status]);
  const diag =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';token=' + (bearer ? '1' : '0');

  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'DeepSeekWeb',
    statusCode,
    summaryBody: summary.responseText,
    amountBody: amount.responseText,
    costBody: cost.responseText,
    diag,
  });
}

/* ------------------------------------------------------------ 任务执行与计划 */

async function syncTask(rawTask, config, trigger, discoveredAccounts) {
  const provider = String((rawTask && rawTask.provider) || '');
  const accountId = String((rawTask && rawTask.accountId) || 'default');
  const task = {
    accountId,
    provider,
    accountHint: rawTask && typeof rawTask.accountHint === 'string' ? rawTask.accountHint : '',
    authUser: rawTask && Number.isInteger(rawTask.authUser) ? rawTask.authUser : null,
    billingAccountId: rawTask && typeof rawTask.billingAccountId === 'string' ? rawTask.billingAccountId : '',
    label: rawTask && typeof rawTask.label === 'string' ? rawTask.label : '',
    trigger: normalizeDiagTrigger(trigger),
  };

  let result;
  try {
    if (provider === 'GeminiWeb') {
      result = await syncGemini(config, task, discoveredAccounts);
    } else if (provider === 'AntigravityWeb') {
      result = await syncAntigravity(config, task, discoveredAccounts);
    } else if (provider === 'StitchWeb') {
      result = await syncStitch(config, task, discoveredAccounts);
    } else if (provider === 'GoogleFlowWeb') {
      result = await syncGoogleFlow(config, task, discoveredAccounts);
    } else if (provider === 'AiStudioBillingWeb') {
      result = await syncAiStudioBilling(config, task, discoveredAccounts);
    } else if (provider === 'WorkBuddy') {
      result = await syncWorkBuddy(config, task);
    } else if (provider === 'DeepSeekWeb') {
      result = await syncDeepSeek(config, task);
    } else {
      result = { ok: false, message: '未知来源，已跳过（请升级扩展）。' };
    }
  } catch (error) {
    result = { ok: false, message: '同步失败：' + describeError(error) + '。' };
  }

  await appendLog({
    provider,
    label: task.label,
    trigger,
    ok: result.ok,
    message: result.message,
  });

  return result;
}

async function fetchPlanOnce(config) {
  let response;
  try {
    response = await fetchWithTimeout(
      bridgeUrl(config.port, '/v1/bridge/plan'),
      {
        method: 'GET',
        headers: bridgeHeaders(config.token, config.pollSeconds),
      },
      8000
    );
  } catch (error) {
    return { ok: false, unauthorized: false, plan: null };
  }

  if (response.status === 401) {
    await markUnpaired();
    return { ok: false, unauthorized: true, plan: null };
  }

  if (response.status !== 200) {
    return { ok: false, unauthorized: false, plan: null };
  }

  try {
    return { ok: true, unauthorized: false, plan: JSON.parse(response.responseText) };
  } catch (error) {
    return { ok: false, unauthorized: false, plan: null };
  }
}

async function reconcileDesktopAccountsIfNeeded(config, managedAccounts, forceCheck) {
  if (!config.token || !Array.isArray(managedAccounts) || managedAccounts.length === 0) {
    return false;
  }

  const stored = await readStorage([STORAGE_KEY.needsAccountSync]);
  const needsSync = Boolean(stored[STORAGE_KEY.needsAccountSync]);
  if (needsSync) {
    const syncRes = await syncManagedAccountsToDesktop(managedAccounts, config);
    return Boolean(syncRes.ok);
  }

  const now = Date.now();
  if (!forceCheck && now - lastAutoReconcileAt < AUTO_RECONCILE_INTERVAL_MS) {
    return false;
  }

  lastAutoReconcileAt = now;
  const accountsResult = await fetchBridgeAccounts(config);
  if (accountsResult.paired && accountsResult.bridgeOk && accountsResult.accounts.length === 0) {
    const syncRes = await syncManagedAccountsToDesktop(managedAccounts, config);
    return Boolean(syncRes.ok);
  }

  return false;
}

async function checkPlan() {
  const config = await getConfig();
  if (!config.token) {
    return;
  }

  let planResult = await fetchPlanOnce(config);
  if (!planResult.ok || !planResult.plan) {
    return;
  }

  const managedAccounts = await readManagedAccounts();
  let tasks = Array.isArray(planResult.plan.tasks) ? planResult.plan.tasks : [];

  if (managedAccounts.length > 0) {
    const stored = await readStorage([STORAGE_KEY.needsAccountSync]);
    const shouldReconcile = Boolean(stored[STORAGE_KEY.needsAccountSync]) || tasks.length === 0;
    if (shouldReconcile) {
      const reconciled = await reconcileDesktopAccountsIfNeeded(config, managedAccounts, false);
      if (reconciled) {
        const refreshedPlan = await fetchPlanOnce(config);
        if (!refreshedPlan.ok || !refreshedPlan.plan) {
          return;
        }
        tasks = Array.isArray(refreshedPlan.plan.tasks) ? refreshedPlan.plan.tasks : [];
      }
    }
  }

  const enabledMap = buildEnabledEntriesMap(managedAccounts);
  const due = [];

  for (let index = 0; index < tasks.length; index += 1) {
    const task = tasks[index];
    if (!task || !task.provider || task.due !== true) {
      continue;
    }

    const accountId = String(task.accountId || 'default');
    const localEntry = enabledMap.get(leaseKeyOf(accountId, task.provider));
    if (!localEntry) {
      continue;
    }

    due.push({
      accountId,
      provider: task.provider,
      accountHint: localEntry.account.accountHint || '',
      authUser: localEntry.account.authUser,
      billingAccountId: localEntry.account.billingAccountId || '',
      label: localEntry.account.label || '',
      manual: task.manual === true,
    });
  }

  if (due.length === 0) {
    return;
  }

  let discoveredAccounts = [];
  if (due.some((item) => GOOGLE_PROVIDERS.has(item.provider))) {
    const discovery = await discoverGoogleAccounts();
    discoveredAccounts = discovery.accounts;
  }

  for (let index = 0; index < due.length; index += 1) {
    const task = due[index];
    const latestConfig = await getConfig();
    if (!latestConfig.token) {
      break;
    }

    const leased = await acquireLease(task.accountId, task.provider);
    if (!leased) {
      continue;
    }

    try {
      await syncTask(
        task,
        latestConfig,
        task.manual ? 'manual' : 'schedule',
        discoveredAccounts
      );
    } finally {
      await releaseLease(task.accountId, task.provider);
    }
  }
}

/* ---------------------------------------------------------- 账号清单与消息 */

async function fetchBridgeAccounts(config, pollSecondsOverride) {
  if (!config.token) {
    return {
      paired: false,
      bridgeOk: false,
      bridgeTone: 'warn',
      bridgeText: '尚未配对',
      accounts: [],
      updateIntervalMinutes: null,
      errorMessage: '',
    };
  }

  const pollSeconds = pollSecondsOverride
    ? normalizePollSeconds(pollSecondsOverride)
    : config.pollSeconds;

  let response;
  try {
    response = await fetchWithTimeout(
      bridgeUrl(config.port, '/v1/bridge/accounts'),
      {
        method: 'GET',
        headers: bridgeHeaders(config.token, pollSeconds),
      },
      8000
    );
  } catch (error) {
    return {
      paired: true,
      bridgeOk: false,
      bridgeTone: 'bad',
      bridgeText: '连接失败',
      accounts: [],
      updateIntervalMinutes: null,
      errorMessage: 'Pawland 未运行或端口 ' + config.port + ' 无响应（' + describeError(error) + '）。',
    };
  }

  if (response.status === 401) {
    await markUnpaired();
    return {
      paired: false,
      bridgeOk: false,
      bridgeTone: 'bad',
      bridgeText: '配对已失效',
      accounts: [],
      updateIntervalMinutes: null,
      errorMessage: UNPAIRED_HINT,
    };
  }

  if (response.status !== 200) {
    return {
      paired: true,
      bridgeOk: false,
      bridgeTone: 'bad',
      bridgeText: '连接异常',
      accounts: [],
      updateIntervalMinutes: null,
      errorMessage: '账号清单返回 HTTP ' + response.status + '。',
    };
  }

  let payload;
  try {
    payload = JSON.parse(response.responseText);
  } catch (error) {
    return {
      paired: true,
      bridgeOk: false,
      bridgeTone: 'bad',
      bridgeText: '连接异常',
      accounts: [],
      updateIntervalMinutes: null,
      errorMessage: '账号清单响应无法解析。',
    };
  }

  const accounts = payload && Array.isArray(payload.accounts) ? payload.accounts : [];
  const rawInterval = Number(payload && payload.updateIntervalMinutes);
  const updateIntervalMinutes = Number.isFinite(rawInterval) && rawInterval > 0
    ? Math.round(rawInterval)
    : null;

  return {
    paired: true,
    bridgeOk: true,
    bridgeTone: 'ok',
    bridgeText: '已连接 127.0.0.1:' + config.port,
    accounts,
    updateIntervalMinutes,
    errorMessage: '',
  };
}

async function fetchBridgeHealth(config) {
  try {
    const response = await fetchWithTimeout(
      bridgeUrl(config.port, '/v1/bridge/health'),
      { method: 'GET', headers: { Accept: 'application/json' } },
      2500
    );
    if (response.status !== 200) {
      return { reachable: false };
    }
    const parsed = JSON.parse(response.responseText);
    return {
      reachable: Boolean(parsed && parsed.app === 'pawland'),
      paired: Boolean(parsed && parsed.paired),
    };
  } catch (error) {
    return { reachable: false };
  }
}

async function handlePair(message) {
  const code = String((message && message.code) || '').trim();
  const port = normalizePort(message && message.port);

  if (!code) {
    return {
      ok: false,
      message: '未收到配对码。请返回 Pawland 设置页「模型用量」，点击「一键配对」重新打开本页。',
    };
  }

  const config = await getConfig();
  let response;
  try {
    response = await fetchWithTimeout(
      bridgeUrl(port, '/v1/bridge/pair'),
      {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          [POLL_HEADER]: String(config.pollSeconds),
          [VERSION_HEADER]: EXTENSION_VERSION,
          [CLIENT_KIND_HEADER]: CLIENT_KIND,
        },
        body: JSON.stringify({
          code,
          scriptVersion: EXTENSION_VERSION,
        }),
      },
      8000
    );
  } catch (error) {
    return {
      ok: false,
      message: '无法连接本机 Pawland（' + describeError(error) + '）。请确认 Pawland 正在运行，且桥接端口为 ' + port + '。',
    };
  }

  if (response.status !== 200) {
    return {
      ok: false,
      message: '配对失败（HTTP ' + response.status + '）：配对码可能已过期或已被使用，请返回 Pawland 设置页重新生成。',
    };
  }

  let payload;
  try {
    payload = JSON.parse(response.responseText);
  } catch (error) {
    return {
      ok: false,
      message: '配对响应无法解析，请返回 Pawland 设置页重试。',
    };
  }

  if (!payload || typeof payload.token !== 'string' || !payload.token) {
    return {
      ok: false,
      message: '配对响应缺少令牌，请返回 Pawland 设置页重试。',
    };
  }

  const savedPort = normalizePort(payload.port || port);
  await writeStorage({
    [STORAGE_KEY.token]: payload.token,
    [STORAGE_KEY.port]: savedPort,
  });

  await ensurePollAlarm(config.pollSeconds);
  const updatedConfig = {
    token: payload.token,
    port: savedPort,
    pollSeconds: config.pollSeconds,
  };
  const managedAccounts = await readManagedAccounts();
  if (managedAccounts.length > 0) {
    await syncManagedAccountsToDesktop(managedAccounts, updatedConfig);
  }
  scheduleDelayedCheck(START_DELAY_MS);

  return {
    ok: true,
    version: EXTENSION_VERSION,
    appVersion: typeof payload.appVersion === 'string' ? payload.appVersion : '',
    port: savedPort,
  };
}

async function handleSaveDeepSeekToken(message) {
  const token = String((message && message.token) || '').trim();
  if (!token) {
    return { ok: false };
  }

  await writeStorage({ [STORAGE_KEY.deepseekToken]: token });
  return { ok: true };
}

function findCachedGoogleAccount(account, cachedList) {
  if (!account || account.family !== 'Google' || !Array.isArray(cachedList) || cachedList.length === 0) {
    return null;
  }

  const hint = typeof account.accountHint === 'string' ? account.accountHint.trim().toLowerCase() : '';
  if (hint) {
    const byEmail = cachedList.find(
      (item) => item && typeof item.email === 'string' && item.email.trim().toLowerCase() === hint
    );
    if (byEmail) {
      return byEmail;
    }
  }

  if (Number.isInteger(account.authUser)) {
    const byAuthUser = cachedList.find(
      (item) => item && item.authUserIndex === account.authUser
    );
    if (byAuthUser) {
      const itemEmail = typeof byAuthUser.email === 'string' ? byAuthUser.email.trim().toLowerCase() : '';
      if (!hint || !itemEmail || itemEmail === hint) {
        return byAuthUser;
      }
    }
  }

  return null;
}

function mergeManagedAccountsWithDesktop(managedAccounts, desktopAccounts, cachedGoogleAccounts) {
  const desktopMap = new Map();
  const list = Array.isArray(desktopAccounts) ? desktopAccounts : [];
  const cachedList = Array.isArray(cachedGoogleAccounts) ? cachedGoogleAccounts : [];

  for (let index = 0; index < list.length; index += 1) {
    const entry = list[index];
    if (!entry || !entry.provider) {
      continue;
    }

    desktopMap.set(leaseKeyOf(entry.accountId || 'default', entry.provider), entry);
  }

  return managedAccounts.map((account) => {
    const cachedMatch = account.family === 'Google' && (!account.displayName || !account.avatarUrl)
      ? findCachedGoogleAccount(account, cachedList)
      : null;
    const displayName = account.displayName
      || (cachedMatch ? sanitizeText(cachedMatch.displayName, MAX_DISPLAY_NAME_LENGTH) : '');
    const avatarUrl = account.avatarUrl
      || (cachedMatch ? sanitizeAvatarUrl(cachedMatch.avatarUrl) : '');

    const providers = account.providers.map((providerItem) => {
      const desktop = desktopMap.get(leaseKeyOf(account.accountId, providerItem.provider));
      const planName = desktop && typeof desktop.planName === 'string'
        ? sanitizeText(desktop.planName, MAX_PLAN_NAME_LENGTH)
        : '';
      return {
        provider: providerItem.provider,
        enabled: providerItem.enabled,
        planName,
        lastSyncAt: desktop ? desktop.lastSyncAt || null : null,
        succeeded: desktop
          ? (desktop.succeeded === true ? true : desktop.succeeded === false ? false : null)
          : null,
        summary: desktop && typeof desktop.summary === 'string' ? desktop.summary : '',
        errorMessage: desktop && typeof desktop.errorMessage === 'string' ? desktop.errorMessage : '',
      };
    });

    const flowWithPlan = providers.find((item) => item.provider === 'GoogleFlowWeb' && item.planName);
    const geminiWithPlan = providers.find((item) => item.provider === 'GeminiWeb' && item.planName);
    const firstWithPlan = flowWithPlan || geminiWithPlan || providers.find((item) => Boolean(item.planName));

    return {
      accountId: account.accountId,
      family: account.family,
      label: account.label,
      displayName,
      accountHint: account.accountHint,
      authUser: account.authUser,
      avatarUrl,
      billingAccountId: account.billingAccountId || '',
      billingAccountName: account.billingAccountName || '',
      planName: firstWithPlan ? firstWithPlan.planName : '',
      enabled: account.enabled,
      providers,
    };
  });
}

async function buildClientState(configOverride) {
  const config = configOverride || await getConfig();
  const [managedAccounts, logs, stored, initialCachedGoogle] = await Promise.all([
    readManagedAccounts(),
    readLogs(),
    readStorage([STORAGE_KEY.needsAccountSync]),
    readCachedGoogleAccounts(),
  ]);

  let cachedGoogleAccounts = initialCachedGoogle;
  const needsGoogleBackfill = managedAccounts.some((account) => {
    if (!account || account.family !== 'Google' || account.displayName) {
      return false;
    }

    const cachedMatch = findCachedGoogleAccount(account, cachedGoogleAccounts);
    return !(cachedMatch && sanitizeText(cachedMatch.displayName, MAX_DISPLAY_NAME_LENGTH));
  });

  if (needsGoogleBackfill && Date.now() - lastGoogleBackfillAt >= GOOGLE_DISCOVERY_BACKFILL_INTERVAL_MS) {
    lastGoogleBackfillAt = Date.now();
    try {
      const discovery = await discoverGoogleAccounts();
      if (discovery && Array.isArray(discovery.accounts) && discovery.accounts.length > 0) {
        cachedGoogleAccounts = discovery.accounts;
      }
    } catch (error) {
      // 静默补齐失败时忽略，继续使用现有缓存返回状态。
    }
  }

  if (!config.token) {
    const health = await fetchBridgeHealth(config);
    return {
      ok: true,
      paired: false,
      bridgeOk: false,
      bridgeReachable: health.reachable,
      bridgeTone: 'warn',
      bridgeText: health.reachable ? '尚未配对（Pawland 已运行）' : '尚未配对',
      bridgeErrorMessage: '',
      port: config.port,
      pollSeconds: config.pollSeconds,
      version: EXTENSION_VERSION,
      updateIntervalMinutes: null,
      managedAccounts: mergeManagedAccountsWithDesktop(managedAccounts, [], cachedGoogleAccounts),
      logs,
    };
  }

  let accountsResult = await fetchBridgeAccounts(config);
  const needsSync = Boolean(stored[STORAGE_KEY.needsAccountSync]);
  const now = Date.now();
  const shouldAutoReconcile = accountsResult.paired
    && accountsResult.bridgeOk
    && managedAccounts.length > 0
    && (needsSync || (accountsResult.accounts.length === 0 && now - lastAutoReconcileAt >= AUTO_RECONCILE_INTERVAL_MS));

  if (shouldAutoReconcile) {
    lastAutoReconcileAt = now;
    const syncRes = await syncManagedAccountsToDesktop(managedAccounts, config);
    if (syncRes.ok) {
      accountsResult = await fetchBridgeAccounts(config);
    }
  }

  const latestConfig = await getConfig();
  return {
    ok: true,
    paired: Boolean(latestConfig.token) && accountsResult.paired,
    bridgeOk: accountsResult.bridgeOk,
    bridgeReachable: accountsResult.bridgeOk,
    bridgeTone: accountsResult.bridgeTone,
    bridgeText: accountsResult.bridgeText,
    bridgeErrorMessage: accountsResult.errorMessage || '',
    port: latestConfig.port,
    pollSeconds: latestConfig.pollSeconds,
    version: EXTENSION_VERSION,
    updateIntervalMinutes: accountsResult.updateIntervalMinutes,
    managedAccounts: mergeManagedAccountsWithDesktop(managedAccounts, accountsResult.accounts, cachedGoogleAccounts),
    logs,
  };
}

async function handleScanGoogleAccounts() {
  const discovery = await discoverGoogleAccounts();
  return {
    ok: discovery.ok,
    discoveredGoogleAccounts: formatDiscoveredForUi(discovery.accounts),
    message: discovery.ok
      ? (discovery.accounts.length > 0
        ? '已扫描到 ' + discovery.accounts.length + ' 个已登录的 Google 账号。'
        : '未检测到已登录的 Google 账号。')
      : '未能连接 Google 账号服务，请检查网络或浏览器登录状态后重试。',
  };
}

async function handleScanAiStudioBillingAccounts(message) {
  const rawHint = message && typeof message.accountHint === 'string' ? message.accountHint.trim() : '';
  const rawAuthUser = message && Number.isInteger(message.authUser) && message.authUser >= 0 && message.authUser <= MAX_AUTH_USER_INDEX
    ? message.authUser
    : 0;

  let discovered = [];
  if (rawHint) {
    const discovery = await discoverGoogleAccounts();
    discovered = discovery.accounts;
  }

  const resolved = resolveGoogleAuthUser({ accountHint: rawHint, authUser: rawAuthUser }, discovered);
  const result = await listAiStudioBillingAccounts(resolved.authUserIndex);
  if (!result.ok) {
    return {
      ok: false,
      accounts: [],
      message: result.message || '未能扫描结算账号，请确认已登录 aistudio.google.com 后重试。',
    };
  }

  return {
    ok: true,
    accounts: result.accounts,
    message: result.accounts.length > 0
      ? '已扫描到 ' + result.accounts.length + ' 个结算账号。'
      : '未检测到可用的结算账号，请确认已在 aistudio.google.com/billing 开通结算。',
  };
}

async function syncAccountProviders(account, providerNames, config) {
  if (!config.token || !account || account.enabled === false || !Array.isArray(providerNames) || providerNames.length === 0) {
    return { succeeded: 0, failed: 0 };
  }

  let discoveredAccounts = [];
  if (account.family === 'Google') {
    const discovery = await discoverGoogleAccounts();
    discoveredAccounts = discovery.accounts;
  }

  let succeeded = 0;
  let failed = 0;

  for (let index = 0; index < providerNames.length; index += 1) {
    const provider = providerNames[index];
    const latestConfig = await getConfig();
    if (!latestConfig.token) {
      break;
    }

    const leased = await acquireLease(account.accountId, provider);
    if (!leased) {
      failed += 1;
      continue;
    }

    try {
      const result = await syncTask(
        {
          accountId: account.accountId,
          provider,
          accountHint: account.accountHint,
          authUser: account.authUser,
          billingAccountId: account.billingAccountId || '',
          label: account.label,
        },
        latestConfig,
        'manual',
        discoveredAccounts
      );
      if (result.ok) {
        succeeded += 1;
      } else {
        failed += 1;
      }
    } finally {
      await releaseLease(account.accountId, provider);
    }
  }

  return { succeeded, failed };
}

async function handleSaveAccount(message) {
  const family = typeof (message && message.family) === 'string' ? message.family.trim() : '';
  if (!isValidFamily(family)) {
    return { ok: false, message: '不支持的账号类型。' };
  }

  const allowedProviders = FAMILY_PROVIDERS[family];
  const rawProviders = Array.isArray(message && message.providers) ? message.providers : [];
  const seenProviders = new Set();
  const providers = [];

  for (let index = 0; index < rawProviders.length; index += 1) {
    const item = rawProviders[index];
    const providerName = typeof item === 'string'
      ? item.trim()
      : (item && typeof item.provider === 'string' ? item.provider.trim() : '');
    if (!providerName || !allowedProviders.includes(providerName)) {
      return { ok: false, message: '包含不合法的服务来源。' };
    }

    if (seenProviders.has(providerName)) {
      continue;
    }

    seenProviders.add(providerName);
    const enabled = typeof item === 'string' ? true : item.enabled !== false;
    providers.push({ provider: providerName, enabled });
  }

  if (providers.length === 0) {
    return { ok: false, message: '请至少选择一项服务来源。' };
  }

  const label = sanitizeText(message && message.label ? String(message.label) : '', MAX_ACCOUNT_LABEL_LENGTH);
  const hasDisplayNameArg = Boolean(message && message.displayName !== undefined && message.displayName !== null);
  let displayName = hasDisplayNameArg
    ? sanitizeText(String(message.displayName), MAX_DISPLAY_NAME_LENGTH)
    : '';
  const isGoogle = family === 'Google';
  let accountHint = '';
  let authUser = null;
  let avatarUrl = '';
  let billingAccountId = '';
  let billingAccountName = '';

  if (isGoogle) {
    accountHint = sanitizeText(
      message && message.accountHint ? String(message.accountHint) : '',
      MAX_GOOGLE_EMAIL_LENGTH
    );
    if (accountHint && !EMAIL_PATTERN.test(accountHint)) {
      return { ok: false, message: '请输入有效的 Google 邮箱地址。' };
    }

    const rawAuthUser = message ? message.authUser : undefined;
    if (rawAuthUser === undefined || rawAuthUser === null || rawAuthUser === '') {
      authUser = 0;
    } else {
      const parsedAuthUser = Number(rawAuthUser);
      if (!Number.isInteger(parsedAuthUser) || parsedAuthUser < 0 || parsedAuthUser > MAX_AUTH_USER_INDEX) {
        return { ok: false, message: 'Google 登录顺序须为 1–100 之间的整数。' };
      }
      authUser = parsedAuthUser;
    }

    avatarUrl = sanitizeAvatarUrl(message && message.avatarUrl ? String(message.avatarUrl) : '');
    if (seenProviders.has('AiStudioBillingWeb')) {
      billingAccountId = sanitizeBillingAccountId(
        message && message.billingAccountId ? String(message.billingAccountId) : ''
      );
      billingAccountName = billingAccountId
        ? sanitizeText(message && message.billingAccountName ? String(message.billingAccountName) : '', MAX_BILLING_ACCOUNT_NAME_LENGTH)
        : '';
    }
  }

  const accounts = await readManagedAccounts();
  const requestedId = sanitizeText(message && message.accountId ? String(message.accountId) : '', 64);
  const existingIndex = requestedId
    ? accounts.findIndex((item) => item.accountId === requestedId)
    : -1;
  if (requestedId && existingIndex < 0) {
    return { ok: false, message: '未找到要编辑的账号。' };
  }

  const existing = existingIndex >= 0 ? accounts[existingIndex] : null;
  if (existing && existing.family !== family) {
    return { ok: false, message: '编辑账号时不允许变更平台类型。' };
  }

  const sameEmail = Boolean(existing && isGoogle && accountHint.toLowerCase() === existing.accountHint.toLowerCase());
  if (existing) {
    if (!hasDisplayNameArg && (!isGoogle || sameEmail)) {
      displayName = existing.displayName || '';
    }
    if (isGoogle && !avatarUrl && sameEmail) {
      avatarUrl = existing.avatarUrl || '';
    }
  }

  if (isGoogle && accountHint && (!displayName || !avatarUrl)) {
    const cached = await readCachedGoogleAccounts();
    const matched = cached.find(
      (item) => item && typeof item.email === 'string' && item.email.trim().toLowerCase() === accountHint.toLowerCase()
    );
    if (matched) {
      if (!displayName) {
        displayName = sanitizeText(matched.displayName, MAX_DISPLAY_NAME_LENGTH);
      }
      if (!avatarUrl) {
        avatarUrl = sanitizeAvatarUrl(matched.avatarUrl);
      }
    }
  }

  let savedAccount;
  let providersToSync = [];

  if (existing) {
    const nextEnabled = message && message.enabled !== undefined ? Boolean(message.enabled) : existing.enabled;
    const prevProvidersMap = new Map(existing.providers.map((item) => [item.provider, item.enabled !== false]));
    const bindingChanged = isGoogle
      && (existing.accountHint.toLowerCase() !== accountHint.toLowerCase() || existing.authUser !== authUser);
    const hasBillingArg = Boolean(message && message.billingAccountId !== undefined);
    const nextBillingId = isGoogle && seenProviders.has('AiStudioBillingWeb')
      ? (hasBillingArg ? billingAccountId : (existing.billingAccountId || ''))
      : '';
    const nextBillingName = isGoogle && seenProviders.has('AiStudioBillingWeb') && nextBillingId
      ? (hasBillingArg ? billingAccountName : (existing.billingAccountName || ''))
      : '';
    const billingChanged = isGoogle && (existing.billingAccountId || '') !== nextBillingId;

    savedAccount = {
      accountId: existing.accountId,
      family,
      label,
      displayName,
      accountHint,
      authUser,
      avatarUrl,
      billingAccountId: nextBillingId,
      billingAccountName: nextBillingName,
      enabled: nextEnabled,
      providers,
    };

    accounts[existingIndex] = savedAccount;

    if ((prevProvidersMap.has('StitchWeb') && !seenProviders.has('StitchWeb')) || bindingChanged) {
      await deleteStorageMapEntry(STORAGE_KEY.stitchTokens, existing.accountId);
    }

    if ((prevProvidersMap.has('GoogleFlowWeb') && !seenProviders.has('GoogleFlowWeb')) || bindingChanged) {
      await deleteStorageMapEntry(STORAGE_KEY.flowTokens, existing.accountId);
    }

    if (nextEnabled) {
      providersToSync = providers
        .filter((item) => {
          if (!item.enabled) {
            return false;
          }
          const wasEnabled = prevProvidersMap.get(item.provider) === true;
          const billingTriggered = item.provider === 'AiStudioBillingWeb' && billingChanged;
          return !wasEnabled || !existing.enabled || bindingChanged || billingTriggered;
        })
        .map((item) => item.provider);
    }
  } else {
    if (accounts.length >= MAX_MANAGED_ACCOUNTS) {
      return { ok: false, message: '最多支持配置 ' + MAX_MANAGED_ACCOUNTS + ' 个浏览器账号。' };
    }

    const nextEnabled = message && message.enabled !== undefined ? Boolean(message.enabled) : true;
    savedAccount = {
      accountId: generateAccountId(accounts),
      family,
      label,
      displayName,
      accountHint,
      authUser,
      avatarUrl,
      billingAccountId,
      billingAccountName,
      enabled: nextEnabled,
      providers,
    };

    accounts.push(savedAccount);

    if (nextEnabled) {
      providersToSync = providers.filter((item) => item.enabled).map((item) => item.provider);
    }
  }

  await writeManagedAccounts(accounts);

  const config = await getConfig();
  let syncNotice = '';

  if (config.token) {
    const desktopSync = await syncManagedAccountsToDesktop(accounts, config);
    if (!desktopSync.ok) {
      syncNotice = desktopSync.message || '暂未能同步到 Pawland，将在下次连接恢复后自动补发。';
    } else if (providersToSync.length > 0) {
      await syncAccountProviders(savedAccount, providersToSync, config);
    }
  } else {
    syncNotice = '已保存至浏览器扩展，完成配对后将自动同步至 Pawland。';
  }

  const state = await buildClientState();
  return {
    ok: true,
    account: savedAccount,
    message: syncNotice || '账号已保存并同步。',
    state,
  };
}

async function notifySettingsPages() {
  try {
    const tabs = await chrome.tabs.query({ url: 'http://127.0.0.1/settings*' });
    if (!Array.isArray(tabs) || tabs.length === 0) {
      return;
    }

    await Promise.all(tabs.map(async (tab) => {
      if (!tab || tab.id === undefined) {
        return;
      }

      try {
        await chrome.tabs.sendMessage(tab.id, { type: 'settings-state-updated' });
      } catch (error) {
        // 标签页未挂载监听或已关闭时忽略。
      }
    }));
  } catch (error) {
    // 查询标签页失败时忽略，不影响后台同步。
  }
}

async function handleToggleAccount(message) {
  const accountId = sanitizeText(message && message.accountId ? String(message.accountId) : '', 64);
  if (!accountId) {
    return { ok: false, message: '缺少账号标识。' };
  }

  const accounts = await readManagedAccounts();
  const index = accounts.findIndex((item) => item.accountId === accountId);
  if (index < 0) {
    return { ok: false, message: '未找到指定账号。' };
  }

  const nextEnabled = Boolean(message && message.enabled);
  const target = accounts[index];
  const wasEnabled = target.enabled !== false;
  target.enabled = nextEnabled;
  await writeManagedAccounts(accounts);

  const config = await getConfig();
  let notice = nextEnabled ? '已恢复账号同步。' : '已暂停账号同步。';
  let tone = 'ok';
  let syncing = false;

  if (config.token) {
    const desktopSync = await syncManagedAccountsToDesktop(accounts, config);
    if (!desktopSync.ok) {
      notice = desktopSync.message || notice;
      tone = 'warn';
    } else if (nextEnabled && !wasEnabled) {
      const enabledProviders = target.providers.filter((p) => p.enabled !== false).map((p) => p.provider);
      if (enabledProviders.length > 0) {
        syncing = true;
        notice = '已恢复账号同步，正在后台同步。';
        const accountSnapshot = Object.assign({}, target);
        const configSnapshot = Object.assign({}, config);
        void (async () => {
          try {
            await syncAccountProviders(accountSnapshot, enabledProviders, configSnapshot);
          } catch (error) {
            // 后台同步异常时仍通知配置页刷新当前状态。
          } finally {
            await notifySettingsPages();
          }
        })();
      }
    }
  }

  return {
    ok: true,
    syncing,
    tone,
    message: notice,
    state: await buildClientState(),
  };
}

async function handleToggleProvider(message) {
  const accountId = sanitizeText(message && message.accountId ? String(message.accountId) : '', 64);
  const provider = typeof (message && message.provider) === 'string' ? message.provider.trim() : '';
  if (!accountId || !provider) {
    return { ok: false, message: '缺少账号或服务标识。' };
  }

  const accounts = await readManagedAccounts();
  const account = accounts.find((item) => item.accountId === accountId);
  if (!account) {
    return { ok: false, message: '未找到指定账号。' };
  }

  const providerItem = account.providers.find((item) => item.provider === provider);
  if (!providerItem) {
    return { ok: false, message: '该账号未配置此服务。' };
  }

  const nextEnabled = Boolean(message && message.enabled);
  const wasEnabled = providerItem.enabled !== false;
  providerItem.enabled = nextEnabled;
  await writeManagedAccounts(accounts);

  const config = await getConfig();
  let notice = nextEnabled ? '已恢复该服务同步。' : '已暂停该服务同步。';
  let tone = 'ok';
  let syncing = false;

  if (config.token) {
    const desktopSync = await syncManagedAccountsToDesktop(accounts, config);
    if (!desktopSync.ok) {
      notice = desktopSync.message || notice;
      tone = 'warn';
    } else if (nextEnabled && !wasEnabled && account.enabled !== false) {
      syncing = true;
      notice = '已恢复该服务同步，正在后台同步。';
      const accountSnapshot = Object.assign({}, account);
      const configSnapshot = Object.assign({}, config);
      void (async () => {
        try {
          await syncAccountProviders(accountSnapshot, [provider], configSnapshot);
        } catch (error) {
          // 后台同步异常时仍通知配置页刷新当前状态。
        } finally {
          await notifySettingsPages();
        }
      })();
    }
  }

  return {
    ok: true,
    syncing,
    tone,
    message: notice,
    state: await buildClientState(),
  };
}

async function handleDeleteAccount(message) {
  const accountId = sanitizeText(message && message.accountId ? String(message.accountId) : '', 64);
  if (!accountId) {
    return { ok: false, message: '缺少账号标识。' };
  }

  const accounts = await readManagedAccounts();
  const index = accounts.findIndex((item) => item.accountId === accountId);
  if (index < 0) {
    return { ok: false, message: '未找到指定账号。' };
  }

  accounts.splice(index, 1);
  await writeManagedAccounts(accounts);

  await Promise.all([
    deleteStorageMapEntry(STORAGE_KEY.stitchTokens, accountId),
    deleteStorageMapEntry(STORAGE_KEY.flowTokens, accountId),
  ]);
  const hasWorkBuddy = accounts.some((item) => item.family === 'WorkBuddy');
  const hasDeepSeek = accounts.some((item) => item.family === 'DeepSeekWeb');
  const hasAiStudioBilling = accounts.some((item) =>
    item.providers.some((providerItem) => providerItem.provider === 'AiStudioBillingWeb')
  );
  const keysToRemove = [];
  if (!hasWorkBuddy) {
    keysToRemove.push(STORAGE_KEY.workbuddyHost);
  }
  if (!hasDeepSeek) {
    keysToRemove.push(STORAGE_KEY.deepseekToken);
  }
  if (!hasAiStudioBilling) {
    keysToRemove.push(STORAGE_KEY.aiStudioApiKey);
  }
  if (keysToRemove.length > 0) {
    await removeStorage(keysToRemove);
  }

  const config = await getConfig();
  let notice = '已移除账号。';
  if (config.token) {
    const desktopSync = await syncManagedAccountsToDesktop(accounts, config);
    if (!desktopSync.ok) {
      notice = desktopSync.message || notice;
    }
  }

  return {
    ok: true,
    message: notice,
    state: await buildClientState(),
  };
}

async function handleSaveConfig(message) {
  const current = await getConfig();
  let nextPoll = current.pollSeconds;
  let nextPort = current.port;
  const updates = {};

  if (message && message.pollSeconds !== undefined && message.pollSeconds !== null) {
    const parsedPoll = Number(message.pollSeconds);
    if (!Number.isInteger(parsedPoll) || parsedPoll < POLL_MIN_SECONDS || parsedPoll > POLL_MAX_SECONDS) {
      return {
        ok: false,
        field: 'pollSeconds',
        message: '请输入 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 之间的整数。',
      };
    }

    nextPoll = parsedPoll;
    updates[STORAGE_KEY.pollSeconds] = nextPoll;
  }

  if (message && message.port !== undefined && message.port !== null) {
    const parsedPort = Number(message.port);
    if (!Number.isInteger(parsedPort) || parsedPort < PORT_MIN || parsedPort > PORT_MAX) {
      return {
        ok: false,
        field: 'port',
        message: '端口须为 ' + PORT_MIN + '–' + PORT_MAX + ' 之间的整数。',
      };
    }

    nextPort = parsedPort;
    updates[STORAGE_KEY.port] = nextPort;
  }

  if (Object.keys(updates).length > 0) {
    await writeStorage(updates);
  }

  await ensurePollAlarm(nextPoll);

  const nextConfig = {
    token: current.token,
    port: nextPort,
    pollSeconds: nextPoll,
  };
  const state = await buildClientState(nextConfig);

  return {
    ok: true,
    synced: state.bridgeOk,
    paired: state.paired,
    port: nextPort,
    pollSeconds: nextPoll,
    state,
  };
}

async function handleSyncEntry(message) {
  const config = await getConfig();
  if (!config.token) {
    return {
      ok: false,
      paired: false,
      message: UNPAIRED_HINT,
      state: await buildClientState(config),
    };
  }

  const accountId = sanitizeText(message && message.accountId ? String(message.accountId) : '', 64);
  const provider = typeof (message && message.provider) === 'string' ? message.provider.trim() : '';
  if (!accountId || !provider) {
    return {
      ok: false,
      paired: true,
      message: '缺少目标账号或来源标识。',
      state: await buildClientState(config),
    };
  }

  const accounts = await readManagedAccounts();
  const account = accounts.find((item) => item.accountId === accountId);
  const providerItem = account && account.providers.find((item) => item.provider === provider);
  if (!account || !providerItem) {
    return {
      ok: false,
      paired: true,
      message: '未找到对应的已配置服务。',
      state: await buildClientState(config),
    };
  }

  if (account.enabled === false || providerItem.enabled === false) {
    return {
      ok: false,
      paired: true,
      message: '该账号或服务当前已暂停同步。',
      state: await buildClientState(config),
    };
  }

  const leased = await acquireLease(accountId, provider);
  if (!leased) {
    return {
      ok: false,
      paired: true,
      message: '该条目正在同步中，请稍后重试。',
      state: await buildClientState(config),
    };
  }

  try {
    let discovered = [];
    if (GOOGLE_PROVIDERS.has(provider)) {
      const discovery = await discoverGoogleAccounts();
      discovered = discovery.accounts;
    }

    const result = await syncTask(
      {
        accountId,
        provider,
        accountHint: account.accountHint,
        authUser: account.authUser,
        billingAccountId: account.billingAccountId || '',
        label: account.label,
      },
      config,
      'manual',
      discovered
    );

    const state = await buildClientState();
    return {
      ok: result.ok,
      paired: state.paired,
      message: result.message,
      state,
    };
  } finally {
    await releaseLease(accountId, provider);
  }
}

async function handleSyncAll() {
  const config = await getConfig();
  if (!config.token) {
    return {
      ok: false,
      paired: false,
      succeeded: 0,
      failed: 0,
      message: UNPAIRED_HINT,
      state: await buildClientState(config),
    };
  }

  const accounts = await readManagedAccounts();
  const targets = [];

  for (let index = 0; index < accounts.length; index += 1) {
    const account = accounts[index];
    if (!account || account.enabled === false) {
      continue;
    }

    for (let pIndex = 0; pIndex < account.providers.length; pIndex += 1) {
      const providerItem = account.providers[pIndex];
      if (!providerItem || providerItem.enabled === false) {
        continue;
      }

      targets.push({
        accountId: account.accountId,
        provider: providerItem.provider,
        accountHint: account.accountHint,
        authUser: account.authUser,
        billingAccountId: account.billingAccountId || '',
        label: account.label,
      });
    }
  }

  if (targets.length === 0) {
    return {
      ok: true,
      paired: true,
      succeeded: 0,
      failed: 0,
      message: '暂无可同步的已启用账号。',
      state: await buildClientState(config),
    };
  }

  const hasGoogleTarget = targets.some((item) => GOOGLE_PROVIDERS.has(item.provider));
  let discovered = [];
  if (hasGoogleTarget) {
    const discovery = await discoverGoogleAccounts();
    discovered = discovery.accounts;
  }

  let succeeded = 0;
  let failed = 0;

  for (let index = 0; index < targets.length; index += 1) {
    const latestConfig = await getConfig();
    if (!latestConfig.token) {
      break;
    }

    const target = targets[index];
    const leased = await acquireLease(target.accountId, target.provider);
    if (!leased) {
      failed += 1;
      continue;
    }

    try {
      const result = await syncTask(target, latestConfig, 'manual', discovered);
      if (result.ok) {
        succeeded += 1;
      } else {
        failed += 1;
      }
    } finally {
      await releaseLease(target.accountId, target.provider);
    }
  }

  const state = await buildClientState();
  const message = !state.paired
    ? UNPAIRED_HINT
    : failed === 0
      ? '已完成 ' + succeeded + ' 项服务的主动同步。'
      : '同步成功 ' + succeeded + ' 项，失败 ' + failed + ' 项。';

  return {
    ok: state.paired && failed === 0,
    paired: state.paired,
    succeeded,
    failed,
    message,
    state,
  };
}

async function handleClearLogs() {
  await removeStorage([STORAGE_KEY.logs]);
  return { ok: true, logs: [] };
}

async function handleClearCache() {
  const accounts = await readManagedAccounts();
  const activeProviders = new Set();
  const activeStitchIds = new Set();
  const activeFlowIds = new Set();

  for (let index = 0; index < accounts.length; index += 1) {
    const account = accounts[index];
    if (!account) {
      continue;
    }

    for (let pIndex = 0; pIndex < account.providers.length; pIndex += 1) {
      const providerName = account.providers[pIndex].provider;
      activeProviders.add(providerName);
      if (providerName === 'StitchWeb') {
        activeStitchIds.add(account.accountId);
      } else if (providerName === 'GoogleFlowWeb') {
        activeFlowIds.add(account.accountId);
      }
    }
  }

  let removedCount = 0;
  const stitchTokens = await readStorageMap(STORAGE_KEY.stitchTokens);
  let stitchChanged = false;

  for (const accountId of Object.keys(stitchTokens)) {
    if (!activeStitchIds.has(accountId)) {
      delete stitchTokens[accountId];
      removedCount += 1;
      stitchChanged = true;
    }
  }

  if (stitchChanged) {
    await writeStorage({ [STORAGE_KEY.stitchTokens]: stitchTokens });
  }

  const flowTokens = await readStorageMap(STORAGE_KEY.flowTokens);
  let flowChanged = false;

  for (const accountId of Object.keys(flowTokens)) {
    if (!activeFlowIds.has(accountId)) {
      delete flowTokens[accountId];
      removedCount += 1;
      flowChanged = true;
    }
  }

  if (flowChanged) {
    await writeStorage({ [STORAGE_KEY.flowTokens]: flowTokens });
  }

  const stored = await readStorage([
    STORAGE_KEY.deepseekToken,
    STORAGE_KEY.workbuddyHost,
    STORAGE_KEY.aiStudioApiKey,
  ]);
  const keysToRemove = [];

  if (!activeProviders.has('DeepSeekWeb') && stored[STORAGE_KEY.deepseekToken]) {
    keysToRemove.push(STORAGE_KEY.deepseekToken);
    removedCount += 1;
  }

  if (!activeProviders.has('WorkBuddy') && stored[STORAGE_KEY.workbuddyHost]) {
    keysToRemove.push(STORAGE_KEY.workbuddyHost);
    removedCount += 1;
  }

  if (!activeProviders.has('AiStudioBillingWeb') && stored[STORAGE_KEY.aiStudioApiKey]) {
    keysToRemove.push(STORAGE_KEY.aiStudioApiKey);
    removedCount += 1;
  }

  if (keysToRemove.length > 0) {
    await removeStorage(keysToRemove);
  }

  if (removedCount === 0) {
    return {
      ok: true,
      tone: 'ok',
      removedCount: 0,
      message: '没有失效缓存：本地缓存均对应当前已配置的账号。',
    };
  }

  return {
    ok: true,
    tone: 'ok',
    removedCount,
    message: '已清理 ' + removedCount + ' 项失效缓存。',
  };
}

async function handleOpenSettingsPage() {
  const config = await getConfig();
  const targetOrigin = 'http://127.0.0.1:' + config.port;
  const url = bridgeUrl(config.port, '/settings');

  try {
    const tabs = await chrome.tabs.query({ url: 'http://127.0.0.1/settings*' });
    const matched = Array.isArray(tabs)
      ? tabs.find((tab) => {
        if (!tab || tab.id === undefined || !tab.url) {
          return false;
        }
        try {
          return new URL(tab.url).origin === targetOrigin;
        } catch (error) {
          return false;
        }
      })
      : undefined;

    if (matched && matched.id !== undefined) {
      await chrome.tabs.update(matched.id, { active: true });
      if (matched.windowId !== undefined) {
        await chrome.windows.update(matched.windowId, { focused: true });
      }

      let isMounted = false;
      try {
        const pong = await chrome.tabs.sendMessage(matched.id, { type: 'ping-settings-page' });
        isMounted = Boolean(pong && pong.ok && pong.mounted === true);
      } catch (error) {
        isMounted = false;
      }

      if (!isMounted) {
        await chrome.tabs.reload(matched.id);
      }

      return { ok: true, url };
    }
  } catch (error) {
    // 无法查询已有标签页时直接新建。
  }

  await chrome.tabs.create({ url, active: true });
  return { ok: true, url };
}

function resolveReauthUrl(provider, authUser, savedWorkBuddyHost) {
  if (provider === 'GeminiWeb') {
    return Number.isInteger(authUser) && authUser > 0
      ? 'https://gemini.google.com/u/' + authUser + '/app'
      : 'https://gemini.google.com/';
  }

  if (provider === 'AntigravityWeb') {
    return 'https://antigravity.google.com/';
  }

  if (provider === 'StitchWeb') {
    return Number.isInteger(authUser) && authUser >= 0
      ? 'https://stitch.google.com/u/' + authUser + '/settings'
      : 'https://stitch.google.com/';
  }

  if (provider === 'GoogleFlowWeb') {
    return Number.isInteger(authUser) && authUser >= 0
      ? 'https://flow.google.com/u/' + authUser + '/'
      : 'https://flow.google.com/';
  }

  if (provider === 'AiStudioBillingWeb') {
    return Number.isInteger(authUser) && authUser >= 0
      ? 'https://aistudio.google.com/u/' + authUser + '/billing'
      : 'https://aistudio.google.com/billing';
  }

  if (provider === 'WorkBuddy') {
    const host = typeof savedWorkBuddyHost === 'string' ? savedWorkBuddyHost.trim() : '';
    return isWorkBuddyHost(host)
      ? 'https://' + host + '/'
      : 'https://' + WORKBUDDY_DEFAULT_HOST + '/';
  }

  if (provider === 'DeepSeekWeb') {
    return 'https://platform.deepseek.com/';
  }

  return '';
}

async function handleReauthAccount(message) {
  const provider = String((message && message.provider) || '');
  const accountId = String((message && message.accountId) || 'default');
  const accounts = await readManagedAccounts();
  const account = accounts.find((item) => item.accountId === accountId);
  const authUser = account && Number.isInteger(account.authUser)
    ? account.authUser
    : (message && Number.isInteger(message.authUser) ? message.authUser : null);

  const stored = provider === 'WorkBuddy'
    ? await readStorage([STORAGE_KEY.workbuddyHost])
    : {};
  const savedWorkBuddyHost = typeof stored[STORAGE_KEY.workbuddyHost] === 'string'
    ? stored[STORAGE_KEY.workbuddyHost].trim()
    : '';

  const url = resolveReauthUrl(provider, authUser, savedWorkBuddyHost);
  if (!url) {
    return { ok: false, message: '暂不支持打开该来源的登录页。' };
  }

  // 先清除本地过期缓存，避免重新登录后继续使用旧令牌。
  if (provider === 'StitchWeb') {
    await deleteStorageMapEntry(STORAGE_KEY.stitchTokens, accountId);
  } else if (provider === 'GoogleFlowWeb') {
    await deleteStorageMapEntry(STORAGE_KEY.flowTokens, accountId);
  } else if (provider === 'AiStudioBillingWeb') {
    if (Number.isInteger(authUser) && authUser >= 0) {
      await deleteStorageMapEntry(STORAGE_KEY.aiStudioApiKey, String(authUser));
    } else {
      await removeStorage([STORAGE_KEY.aiStudioApiKey]);
    }
  } else if (provider === 'DeepSeekWeb') {
    await removeStorage([STORAGE_KEY.deepseekToken]);
  }

  await chrome.tabs.create({ url, active: true });
  return { ok: true, url };
}

async function handleMessage(message) {
  const type = message && typeof message.type === 'string' ? message.type : '';

  switch (type) {
    case 'pair':
      return handlePair(message);
    case 'saveDeepSeekToken':
      return handleSaveDeepSeekToken(message);
    case 'get-settings-state':
    case 'get-popup-state':
      return buildClientState();
    case 'scan-google-accounts':
      return handleScanGoogleAccounts();
    case 'scan-aistudio-billing-accounts':
      return handleScanAiStudioBillingAccounts(message);
    case 'save-account':
      return handleSaveAccount(message);
    case 'toggle-account':
      return handleToggleAccount(message);
    case 'toggle-provider':
      return handleToggleProvider(message);
    case 'delete-account':
      return handleDeleteAccount(message);
    case 'sync-entry':
      return handleSyncEntry(message);
    case 'sync-all':
      return handleSyncAll();
    case 'save-config':
      return handleSaveConfig(message);
    case 'clear-cache':
      return handleClearCache();
    case 'clear-logs':
      return handleClearLogs();
    case 'open-settings-page':
      return handleOpenSettingsPage();
    case 'reauth-account':
    case 'pawland.reauthAccount':
      return handleReauthAccount(message);
    default:
      return { ok: false, message: '不支持的操作类型。' };
  }
}

/* -------------------------------------------------------------- 事件监听 */

chrome.runtime.onInstalled.addListener(() => {
  void Promise.all([ensurePollAlarm(), ensureGoogleHeaderRules(true)]).then(() => {
    scheduleDelayedCheck(START_DELAY_MS);
  });
});

chrome.runtime.onStartup.addListener(() => {
  void Promise.all([ensurePollAlarm(), ensureGoogleHeaderRules(true)]).then(() => {
    scheduleDelayedCheck(START_DELAY_MS);
  });
});

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm && alarm.name === ALARM_NAME) {
    void checkPlan();
  }
});

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (!sender || sender.id !== chrome.runtime.id) {
    sendResponse({ ok: false, message: '拒绝来自外部扩展的请求。' });
    return false;
  }

  void handleMessage(message)
    .then((result) => sendResponse(result))
    .catch((error) => sendResponse({ ok: false, message: '操作失败：' + describeError(error) + '。' }));

  return true;
});
