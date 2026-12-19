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
const BROWSER_ACCOUNTS_REPORT_INTERVAL_MS = 5 * 60 * 1000;

const ALARM_NAME = 'pawland-poll';

const TOKEN_HEADER = 'X-Pawland-Token';
const POLL_HEADER = 'X-Pawland-Poll-Seconds';
const VERSION_HEADER = 'X-Pawland-Script-Version';
const CLIENT_KIND_HEADER = 'X-Pawland-Client-Kind';

const LOG_LIMIT = 30;
const LOG_MESSAGE_LIMIT = 160;
const MAX_DISCOVERED_ACCOUNTS = 20;
const MAX_AUTH_USER_INDEX = 99;
const MAX_AVATAR_URL_LENGTH = 512;
const UNPAIRED_HINT = '配对已失效，请返回 Pawland 设置页「模型用量」点击「一键配对」。';

const STORAGE_KEY = {
  token: 'pawland.token',
  port: 'pawland.port',
  pollSeconds: 'pawland.pollSeconds',
  stitchTokens: 'pawland.stitchTokens',
  deepseekToken: 'pawland.deepseekToken',
  workbuddyHost: 'pawland.workbuddyHost',
  discoveredGoogle: 'pawland.discoveredGoogle',
  lastBrowserAccountsReportAt: 'pawland.lastBrowserAccountsReportAt',
  lastBrowserAccountsDigest: 'pawland.lastBrowserAccountsDigest',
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
const GOOGLE_COOKIE_URLS = [
  'https://aicode.clients6.google.com',
  'https://antigravity.google.com',
  'https://accounts.google.com',
];
const GOOGLE_COOKIE_SOURCE_CODES = ['aic', 'ag', 'acc'];

const STITCH_ORIGIN = 'https://stitch.google.com';
const STITCH_RPC_ID = 'N5xENe';
const STITCH_FREQ = '[[["N5xENe","[]",null,"generic"]]]';
const STITCH_LOGIN_MARKER = '<!DOCTYPE html>';
const STITCH_FAILURE_BODY_LIMIT = 2048;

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

const GOOGLE_PROVIDERS = new Set(['GeminiWeb', 'AntigravityWeb', 'StitchWeb']);

const activeLeases = new Set();
let delayedCheckTimer = null;
let antigravityHeaderRuleReady = false;
let antigravityHeaderRuleTask = null;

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
  await removeStorage([
    STORAGE_KEY.token,
    STORAGE_KEY.lastBrowserAccountsReportAt,
    STORAGE_KEY.lastBrowserAccountsDigest,
  ]);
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

async function reportGoogleAccounts(accounts, config, options) {
  const force = Boolean(options && options.force);
  if (!config.token) {
    return { reported: false, paired: false };
  }

  const canonical = JSON.stringify(accounts);
  let digest;
  try {
    digest = await sha1Hex(canonical);
  } catch (error) {
    digest = String(accounts.length);
  }

  const meta = await readStorage([
    STORAGE_KEY.lastBrowserAccountsReportAt,
    STORAGE_KEY.lastBrowserAccountsDigest,
  ]);

  const now = Date.now();
  const lastAt = Number(meta[STORAGE_KEY.lastBrowserAccountsReportAt]) || 0;
  const lastDigest = String(meta[STORAGE_KEY.lastBrowserAccountsDigest] || '');
  const changed = digest !== lastDigest;
  const expired = now - lastAt >= BROWSER_ACCOUNTS_REPORT_INTERVAL_MS;

  if (!force && !changed && !expired) {
    return { reported: false, paired: true };
  }

  let response;
  try {
    response = await fetchWithTimeout(
      bridgeUrl(config.port, '/v1/bridge/browser-accounts'),
      {
        method: 'POST',
        headers: bridgeHeaders(config.token, config.pollSeconds, {
          'Content-Type': 'application/json',
        }),
        body: JSON.stringify({
          accounts: accounts.map((item) => {
            const record = {
              authUserIndex: item.authUserIndex,
              email: item.email,
              displayName: item.displayName,
            };
            const avatarUrl = sanitizeAvatarUrl(item.avatarUrl);
            if (avatarUrl) {
              record.avatarUrl = avatarUrl;
            }
            return record;
          }),
        }),
      },
      8000
    );
  } catch (error) {
    return { reported: false, paired: true };
  }

  if (response.status === 401) {
    await markUnpaired();
    return { reported: false, paired: false };
  }

  if (response.status === 200) {
    await writeStorage({
      [STORAGE_KEY.lastBrowserAccountsReportAt]: now,
      [STORAGE_KEY.lastBrowserAccountsDigest]: digest,
    });
    return { reported: true, paired: true };
  }

  return { reported: false, paired: true };
}

async function discoverAndReportGoogleAccounts(config, options) {
  const result = await discoverGoogleAccounts();
  if (!result.ok) {
    return {
      ok: false,
      accounts: result.accounts,
      reported: false,
      paired: Boolean(config.token),
    };
  }

  const report = await reportGoogleAccounts(result.accounts, config, options);
  return {
    ok: true,
    accounts: result.accounts,
    reported: report.reported,
    paired: report.paired,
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
            removeRuleIds: [ANTIGRAVITY_DNR_RULE_ID, GOOGLE_LIST_ACCOUNTS_DNR_RULE_ID],
          });
        } catch (cleanupError) {
          // 清理旧动态规则失败时不阻断会话规则注册。
        }
      }

      await chrome.declarativeNetRequest.updateSessionRules({
        removeRuleIds: [ANTIGRAVITY_DNR_RULE_ID, GOOGLE_LIST_ACCOUNTS_DNR_RULE_ID],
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

async function syncAntigravity(config, task, discovered) {
  const resolved = resolveGoogleAuthUser(task, discovered);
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
      message: '未读取到 Google 登录态，请先在浏览器中登录 antigravity.google.com 后重试。',
    };
  }

  const timestamp = Math.floor(Date.now() / 1000);
  const authParts = [];
  try {
    if (sapisid) {
      const digest = await sha1Hex(timestamp + ' ' + sapisid + ' ' + ANTIGRAVITY_ORIGIN);
      authParts.push('SAPISIDHASH ' + timestamp + '_' + digest);
    }
    if (sapisid1p) {
      const digest1p = await sha1Hex(timestamp + ' ' + sapisid1p + ' ' + ANTIGRAVITY_ORIGIN);
      authParts.push('SAPISID1PHASH ' + timestamp + '_' + digest1p);
    }
    if (sapisid3p) {
      const digest3p = await sha1Hex(timestamp + ' ' + sapisid3p + ' ' + ANTIGRAVITY_ORIGIN);
      authParts.push('SAPISID3PHASH ' + timestamp + '_' + digest3p);
    }
  } catch (error) {
    return { ok: false, message: '当前环境无法计算请求签名：' + describeError(error) + '。' };
  }

  const authorization = authParts.join(' ');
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
        Authorization: authorization,
      },
    },
    25000
  );

  const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
  const cookieBits = (sapisid ? '1' : '0') + (sapisid1p ? '1' : '0') + (sapisid3p ? '1' : '0');
  const cookieSource = sapisid
    ? sapisidEntry.source
    : (sapisid3p ? sapisid3pEntry.source : (sapisid1p ? sapisid1pEntry.source : 'none'));
  const diag =
    'client=' + CLIENT_KIND +
    ';trigger=' + normalizeDiagTrigger(task && task.trigger) +
    ';authUser=' + resolved.authUserIndex +
    ';match=' + resolved.match +
    ';discovered=' + discoveredCount +
    ';cookies=' + cookieBits +
    ';src=' + cookieSource +
    ';dnr=' + (dnrReady ? '1' : '0');

  return pushSnapshot(config, {
    accountId: task.accountId,
    provider: 'AntigravityWeb',
    statusCode: response.status,
    body: response.responseText,
    diag,
  });
}

function extractStitchAuth(html) {
  const source = String(html || '');
  const token = source.match(/"SNlM0e"\s*:\s*"([^"]+)"/);
  const build = source.match(/"cfb2h"\s*:\s*"([^"]+)"/);

  return {
    token: token ? token[1] : '',
    bl: build ? build[1] : '',
  };
}

function describeStitchSetupFailure(response) {
  const body = String(response.responseText || '').trimStart();
  const isLoginPage = body.charAt(0) === '<' || body.indexOf('accounts.google.com') >= 0;

  if (isLoginPage) {
    return STITCH_LOGIN_MARKER;
  }

  return body.length <= STITCH_FAILURE_BODY_LIMIT
    ? body
    : body.slice(0, STITCH_FAILURE_BODY_LIMIT);
}

async function readStitchTokensMap() {
  const data = await readStorage([STORAGE_KEY.stitchTokens]);
  const stored = data[STORAGE_KEY.stitchTokens];
  return stored && typeof stored === 'object' ? Object.assign({}, stored) : {};
}

async function saveStitchToken(accountId, token) {
  const map = await readStitchTokensMap();
  map[accountId] = token;
  await writeStorage({ [STORAGE_KEY.stitchTokens]: map });
}

async function deleteStitchToken(accountId) {
  const map = await readStitchTokensMap();
  if (!Object.prototype.hasOwnProperty.call(map, accountId)) {
    return;
  }

  delete map[accountId];
  await writeStorage({ [STORAGE_KEY.stitchTokens]: map });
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

  const parsed = extractStitchAuth(response.responseText);
  if (response.status === 200 && parsed.token) {
    await saveStitchToken(accountId, parsed.token);
    return { token: parsed.token, bl: parsed.bl, status: response.status, body: '' };
  }

  return {
    token: '',
    bl: '',
    status: response.status,
    body: describeStitchSetupFailure(response),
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

function needsStitchRetry(response) {
  if (!response) {
    return false;
  }

  if (response.status === 400 || response.status === 401 || response.status === 403) {
    return true;
  }

  return response.status >= 200
    && response.status < 300
    && String(response.responseText || '').indexOf(STITCH_RPC_ID) < 0;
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
  const tokensMap = await readStitchTokensMap();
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
  if (usedCachedToken && needsStitchRetry(response)) {
    retried = true;
    await deleteStitchToken(task.accountId);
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

async function checkPlan() {
  const config = await getConfig();
  if (!config.token) {
    return;
  }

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
    return;
  }

  if (response.status === 401) {
    await markUnpaired();
    return;
  }

  if (response.status !== 200) {
    return;
  }

  let plan;
  try {
    plan = JSON.parse(response.responseText);
  } catch (error) {
    return;
  }

  // 每次计划周期按需检查并上报浏览器 Google 账号列表，保持多账号索引最新。
  const discovery = await discoverAndReportGoogleAccounts(config, { force: false });
  if (!discovery.paired) {
    return;
  }

  const tasks = plan && Array.isArray(plan.tasks) ? plan.tasks : [];
  const due = tasks.filter((task) => task && task.provider && task.due === true);

  for (let index = 0; index < due.length; index += 1) {
    const task = due[index];
    const latestConfig = await getConfig();
    if (!latestConfig.token) {
      break;
    }

    const accountId = String(task.accountId || 'default');
    const leased = await acquireLease(accountId, task.provider);
    if (!leased) {
      continue;
    }

    try {
      await syncTask(task, latestConfig, 'schedule', discovery.accounts);
    } finally {
      await releaseLease(accountId, task.provider);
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
  void discoverAndReportGoogleAccounts(updatedConfig, { force: true });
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

async function handleGetState() {
  const [config, discovered, logs] = await Promise.all([
    getConfig(),
    readCachedGoogleAccounts(),
    readLogs(),
  ]);

  return {
    ok: true,
    paired: Boolean(config.token),
    port: config.port,
    pollSeconds: config.pollSeconds,
    version: EXTENSION_VERSION,
    discoveredGoogleAccounts: formatDiscoveredForUi(discovered),
    logs,
  };
}

async function handleRefreshAccounts(message) {
  const config = await getConfig();
  const forceGoogle = Boolean(message && message.refreshGoogle);
  const [accountsResult, discovery, logs] = await Promise.all([
    fetchBridgeAccounts(config),
    discoverAndReportGoogleAccounts(config, { force: forceGoogle }),
    readLogs(),
  ]);

  const latestConfig = await getConfig();
  return Object.assign({}, accountsResult, {
    ok: true,
    paired: Boolean(latestConfig.token) && accountsResult.paired,
    port: latestConfig.port,
    pollSeconds: latestConfig.pollSeconds,
    version: EXTENSION_VERSION,
    discoveredGoogleAccounts: formatDiscoveredForUi(discovery.accounts),
    logs,
  });
}

async function handleDiscoverGoogleAccounts() {
  const config = await getConfig();
  const discovery = await discoverAndReportGoogleAccounts(config, { force: true });
  return {
    ok: discovery.ok,
    reported: discovery.reported,
    paired: discovery.paired,
    discoveredGoogleAccounts: formatDiscoveredForUi(discovery.accounts),
    message: discovery.ok
      ? (discovery.accounts.length > 0
        ? '已检测到 ' + discovery.accounts.length + ' 个 Google 账号。'
        : '未检测到已登录的 Google 账号。')
      : '未能连接 Google 账号服务，请检查网络后重试。',
  };
}

async function handleSaveSettings(message) {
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

  if (!nextConfig.token) {
    return {
      ok: true,
      synced: false,
      paired: false,
      port: nextPort,
      pollSeconds: nextPoll,
      accountsResult: null,
    };
  }

  const accountsResult = await fetchBridgeAccounts(nextConfig, nextPoll);
  return {
    ok: true,
    synced: accountsResult.bridgeOk,
    paired: accountsResult.paired,
    port: nextPort,
    pollSeconds: nextPoll,
    accountsResult,
  };
}

async function handleSyncOne(message) {
  const config = await getConfig();
  if (!config.token) {
    return { ok: false, paired: false, message: UNPAIRED_HINT, logs: await readLogs() };
  }

  const provider = String((message && message.provider) || '');
  const accountId = String((message && message.accountId) || 'default');
  if (!provider) {
    return { ok: false, paired: true, message: '缺少目标来源标识。', logs: await readLogs() };
  }

  const leased = await acquireLease(accountId, provider);
  if (!leased) {
    return { ok: false, paired: true, message: '该账号正在同步中，请稍后重试。', logs: await readLogs() };
  }

  try {
    let discovered = [];
    if (GOOGLE_PROVIDERS.has(provider)) {
      const discovery = await discoverAndReportGoogleAccounts(config, { force: false });
      discovered = discovery.accounts;
    }

    const result = await syncTask(
      {
        accountId,
        provider,
        accountHint: message.accountHint,
        authUser: message.authUser,
        label: message.label,
      },
      config,
      'manual',
      discovered
    );

    const latestConfig = await getConfig();
    return {
      ok: result.ok,
      paired: Boolean(latestConfig.token),
      message: result.message,
      logs: await readLogs(),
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
      logs: await readLogs(),
    };
  }

  const accountsResult = await fetchBridgeAccounts(config);
  if (!accountsResult.paired) {
    return {
      ok: false,
      paired: false,
      succeeded: 0,
      failed: 0,
      message: UNPAIRED_HINT,
      logs: await readLogs(),
    };
  }

  if (!accountsResult.bridgeOk) {
    return {
      ok: false,
      paired: true,
      succeeded: 0,
      failed: 0,
      message: accountsResult.errorMessage || '未能读取 Pawland 账号清单。',
      logs: await readLogs(),
    };
  }

  const targets = accountsResult.accounts.filter((item) => item && item.enabled !== false && item.provider);
  if (targets.length === 0) {
    return {
      ok: true,
      paired: true,
      succeeded: 0,
      failed: 0,
      message: '暂无可同步的已启用账号。',
      logs: await readLogs(),
    };
  }

  const hasGoogleTarget = targets.some((item) => GOOGLE_PROVIDERS.has(item.provider));
  let discovered = [];
  if (hasGoogleTarget) {
    const discovery = await discoverAndReportGoogleAccounts(config, { force: false });
    discovered = discovery.accounts;
  }

  let succeeded = 0;
  let failed = 0;

  for (let index = 0; index < targets.length; index += 1) {
    const latestConfig = await getConfig();
    if (!latestConfig.token) {
      break;
    }

    const account = targets[index];
    const accountId = String(account.accountId || 'default');
    const leased = await acquireLease(accountId, account.provider);
    if (!leased) {
      failed += 1;
      continue;
    }

    try {
      const result = await syncTask(
        {
          accountId,
          provider: account.provider,
          accountHint: account.accountHint,
          authUser: account.authUser,
          label: account.label,
        },
        latestConfig,
        'manual',
        discovered
      );
      if (result.ok) {
        succeeded += 1;
      } else {
        failed += 1;
      }
    } finally {
      await releaseLease(accountId, account.provider);
    }
  }

  const finalConfig = await getConfig();
  const paired = Boolean(finalConfig.token);
  const message = !paired
    ? UNPAIRED_HINT
    : failed === 0
      ? '已完成 ' + succeeded + ' 个账号的主动同步。'
      : '同步成功 ' + succeeded + ' 个，失败 ' + failed + ' 个。';

  return {
    ok: paired && failed === 0,
    paired,
    succeeded,
    failed,
    message,
    logs: await readLogs(),
  };
}

async function handleClearLogs() {
  await removeStorage([STORAGE_KEY.logs]);
  return { ok: true, logs: [] };
}

async function handleClearStaleCache() {
  const config = await getConfig();
  if (!config.token) {
    return {
      ok: false,
      tone: 'warn',
      message: '尚未与 Pawland 配对，无法判断失效缓存。',
    };
  }

  const accountsResult = await fetchBridgeAccounts(config);
  if (!accountsResult.paired) {
    return {
      ok: false,
      tone: 'bad',
      message: UNPAIRED_HINT,
    };
  }

  if (!accountsResult.bridgeOk) {
    return {
      ok: false,
      tone: 'bad',
      message: '未能读取 Pawland 账号清单，请确认本机服务正在运行后重试。',
    };
  }

  const activeProviders = new Set();
  const activeStitchIds = new Set();

  for (let index = 0; index < accountsResult.accounts.length; index += 1) {
    const account = accountsResult.accounts[index];
    if (!account || !account.provider) {
      continue;
    }

    activeProviders.add(String(account.provider));
    if (account.provider === 'StitchWeb') {
      activeStitchIds.add(String(account.accountId || 'default'));
    }
  }

  let removedCount = 0;
  const stitchTokens = await readStitchTokensMap();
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

  const stored = await readStorage([STORAGE_KEY.deepseekToken, STORAGE_KEY.workbuddyHost]);
  const keysToRemove = [];

  if (!activeProviders.has('DeepSeekWeb') && stored[STORAGE_KEY.deepseekToken]) {
    keysToRemove.push(STORAGE_KEY.deepseekToken);
    removedCount += 1;
  }

  if (!activeProviders.has('WorkBuddy') && stored[STORAGE_KEY.workbuddyHost]) {
    keysToRemove.push(STORAGE_KEY.workbuddyHost);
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
      message: '没有失效缓存：本地缓存均对应当前已接入的账号。',
    };
  }

  return {
    ok: true,
    tone: 'ok',
    removedCount,
    message: '已清理 ' + removedCount + ' 项失效缓存。',
  };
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
  const authUser = message && Number.isInteger(message.authUser) ? message.authUser : null;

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
    await deleteStitchToken(accountId);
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
    case 'getState':
      return handleGetState();
    case 'refreshAccounts':
      return handleRefreshAccounts(message);
    case 'discoverGoogleAccounts':
      return handleDiscoverGoogleAccounts();
    case 'saveSettings':
      return handleSaveSettings(message);
    case 'syncOne':
      return handleSyncOne(message);
    case 'syncAll':
      return handleSyncAll();
    case 'clearLogs':
      return handleClearLogs();
    case 'clearStaleCache':
      return handleClearStaleCache();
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
  if (sender && sender.id && sender.id !== chrome.runtime.id) {
    sendResponse({ ok: false, message: '拒绝来自外部扩展的请求。' });
    return false;
  }

  void handleMessage(message)
    .then((result) => sendResponse(result))
    .catch((error) => sendResponse({ ok: false, message: '操作失败：' + describeError(error) + '。' }));

  return true;
});
