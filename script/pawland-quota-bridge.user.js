// ==UserScript==
// @name         Pawland 额度同步桥接
// @namespace    https://github.com/Sunhelter/Pawland
// @version      1.0.3
// @description  在浏览器内按需采集已登录站点的 AI 额度并推送至 Pawland 灵动岛，支持后台标签页轮询、Google 多账号识别与本机浏览器账号配置页。Cookie 与会话令牌仅保留在浏览器中。
// @author       Sunhelter
// @license      MIT
// @run-at       document-idle
// @noframes
// @match        https://gemini.google.com/*
// @match        https://antigravity.google.com/*
// @match        https://stitch.google.com/*
// @match        https://flow.google.com/*
// @match        https://aistudio.google.com/*
// @match        https://www.workbuddy.cn/*
// @match        https://*.codebuddy.cn/*
// @match        https://platform.deepseek.com/*
// @match        http://127.0.0.1:19820/pair*
// @match        http://127.0.0.1:19820/settings*
// @connect      127.0.0.1
// @connect      accounts.google.com
// @connect      gemini.google.com
// @connect      aicode.clients6.google.com
// @connect      stitch.google.com
// @connect      flow.google.com
// @connect      aistudio.google.com
// @connect      alkalimakersuite-pa.clients6.google.com
// @connect      cloudconsole-pa.clients6.google.com
// @connect      payments.google.com
// @connect      workbuddy.cn
// @connect      codebuddy.cn
// @connect      platform.deepseek.com
// @grant        GM_xmlhttpRequest
// @grant        GM_getValue
// @grant        GM_setValue
// @grant        GM_deleteValue
// @grant        GM_registerMenuCommand
// @grant        GM_openInTab
// ==/UserScript==

/*
 * 工作方式
 *
 * 1. 按本地配置的轮询间隔（默认 60 秒）向本机 Pawland 请求刷新计划：
 *    GET http://127.0.0.1:<port>/v1/bridge/plan。刷新计划由 Pawland 统一调度。
 * 2. 后台标签页与开启轮询开关的本机 /settings 页面均可参与定时同步；跨标签页通过 lastPlanAt 与单任务租约去重。
 * 3. 浏览器账号清单（managedAccounts）由脚本在 /settings 页面管理并经 PUT /v1/bridge/accounts 同步至 Pawland；
 *    与浏览器同步扩展同时启用时，由扩展优先接管 /settings 页面并负责后台同步。
 * 4. 仅对已启用账号的计划任务发起额度接口请求，将原始响应正文与状态码推送至 POST /v1/bridge/ingest，
 *    业务解析完全由 Pawland 端完成。
 * 5. Google 体系来源通过 accounts.google.com/ListAccounts 按需扫描候选或动态解析 email 与 authuser 映射，
 *    支持同浏览器多账号精准路由，不自动将未添加的浏览器账号入库。
 * 6. Cookie、SAPISID、localStorage.userToken、按 accountId 隔离的页面令牌与结算账号编号仅用于请求对应站点接口，
 *    不写入发往 127.0.0.1 的业务快照或账号清单请求体，也不输出至控制台或本地日志。
 * 7. 菜单仅保留「管理浏览器账号与设置」，所有账号配置、主动同步与日志集中在 http://127.0.0.1:<port>/settings。
 */
(() => {
  'use strict';

  // 优先读取脚本管理器元数据中的版本号。
  const SCRIPT_VERSION = (() => {
    try {
      const info = typeof GM_info !== 'undefined' ? GM_info : null;
      const version = info && info.script ? info.script.version : '';
      return String(version || '1.0.3');
    } catch (error) {
      return '1.0.3';
    }
  })();
  const DEFAULT_PORT = 19820;
  const PORT_MIN = 1024;
  const PORT_MAX = 65535;
  const TOKEN_HEADER = 'X-Pawland-Token';
  const POLL_HEADER = 'X-Pawland-Poll-Seconds';
  const VERSION_HEADER = 'X-Pawland-Script-Version';
  const CLIENT_KIND_HEADER = 'X-Pawland-Client-Kind';
  const CLIENT_KIND = 'userscript';
  const DEFAULT_ACCOUNT_ID = 'default';
  const POLL_FALLBACK_SECONDS = 60;
  const POLL_MIN_SECONDS = 15;
  const POLL_MAX_SECONDS = 600;
  const START_DELAY_MS = 1500;
  const LEASE_MS = 45000;
  const SETTINGS_COEXISTENCE_WAIT_MS = 250;
  const DESKTOP_EMPTY_CHECK_INTERVAL_MS = 60000;
  const AUTO_RESYNC_COOLDOWN_MS = 60000;

  const MAX_MANAGED_ACCOUNTS = 20;
  const MAX_ACCOUNT_LABEL_LENGTH = 24;
  const MAX_GOOGLE_EMAIL_LENGTH = 128;
  const MAX_GOOGLE_DISPLAY_NAME_LENGTH = 64;
  const MAX_PLAN_NAME_LENGTH = 64;
  const MAX_BILLING_ACCOUNT_ID_LENGTH = 64;
  const SILENT_GOOGLE_DISCOVER_COOLDOWN_MS = 60000;
  const AUTH_ORDER_MIN = 1;
  const AUTH_ORDER_MAX = 20;
  const MAX_GOOGLE_AUTH_USER = 99;

  const LOG_LIMIT = 30;
  const LOG_VIEW_LIMIT = 20;
  const LOG_MESSAGE_LIMIT = 160;
  const TOAST_DURATION_MS = 3200;
  const TOAST_MAX_VISIBLE = 5;
  const TOAST_FADE_MS = 220;
  const MAX_AVATAR_URL_LENGTH = 512;
  const UNPAIRED_HINT = '配对已失效，请返回 Pawland 设置页「模型用量」点击「一键配对」。';

  // 篡改猴扩展私有存储键名（不写入页面存储与日志）。
  const KEY = {
    token: 'pawland.token',
    port: 'pawland.port',
    pollSeconds: 'pawland.pollSeconds',
    settingsPoll: 'pawland.settingsPoll',
    managedAccounts: 'pawland.managedAccounts',
    sapisid: 'pawland.sapisid',
    accountHint: 'pawland.accountHint',
    deepseekToken: 'pawland.deepseekToken',
    workbuddyHost: 'pawland.workbuddyHost',
    stitchTokens: 'pawland.stitchTokens',
    flowTokens: 'pawland.flowTokens',
    aistudioApiKey: 'pawland.aistudioApiKey',
    lastPlanAt: 'pawland.lastPlanAt',
    lastDesktopCheckAt: 'pawland.lastDesktopCheckAt',
    lastAutoResyncAt: 'pawland.lastAutoResyncAt',
    leases: 'pawland.leases',
    logs: 'pawland.logs',
  };

  // 单值 Stitch 令牌存储键，仅用于清理历史残留。
  const LEGACY_STITCH_AT_KEY = 'pawland.stitchAt';

  /**
   * 脚本在浏览器侧缓存的单值站点凭据，providers 是这份缓存服务的来源集合。
   *
   * 账号从 Pawland 移除后对应缓存即失效，「清空无效凭据与缓存」据此判定需要清理的项目；
   * Stitch 与 Google Flow 令牌按 accountId 隔离存储，由清理逻辑单独按账号集合核对。
   */
  const CREDENTIAL_CACHE = [
    { key: KEY.sapisid, name: 'Google 凭据', providers: ['AntigravityWeb', 'AiStudioBillingWeb'] },
    { key: KEY.aistudioApiKey, name: '前端密钥', providers: ['AiStudioBillingWeb'] },
    { key: KEY.accountHint, name: '登录账号', providers: ['GeminiWeb'] },
    { key: KEY.deepseekToken, name: '登录令牌', providers: ['DeepSeekWeb'] },
    { key: KEY.workbuddyHost, name: '站点域名', providers: ['WorkBuddy'] },
  ];

  /** 取某来源对应的单值本地缓存项；没有对应缓存时返回 undefined。 */
  function credentialCacheOf(provider) {
    return CREDENTIAL_CACHE.find((entry) => entry.providers.indexOf(provider) >= 0);
  }

  // 与 Pawland.Core 中各 Provider 的常量逐项对齐，调整接口时需同步更新。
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

  const WORKBUDDY_DEFAULT_HOST = 'www.workbuddy.cn';
  const WORKBUDDY_SUMMARY_PATH = '/billing/meter/get-user-resource-summary';
  const WORKBUDDY_FREE_PACKAGES_PATH = '/billing/meter/get-user-resource-free-packages';
  const WORKBUDDY_PAID_PACKAGES_PATH = '/billing/meter/get-user-resource-paid-packages';
  const WORKBUDDY_REFERER_PATH = '/profile/plans-usage';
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

  // 与 StitchWebQuotaProvider 的常量逐项对齐：同一份地址、同一个 RPC 标识。
  const STITCH_HOST = 'stitch.google.com';
  const STITCH_ORIGIN = 'https://stitch.google.com';
  const STITCH_RPC_ID = 'N5xENe';
  const STITCH_FREQ = '[[["N5xENe","[]",null,"generic"]]]';

  // 无法获取令牌时上报给 Pawland 的登录页标记：仅用于判定「登录已失效」，不附带页面内容。
  const STITCH_LOGIN_MARKER = '<!DOCTYPE html>';
  const STITCH_FAILURE_BODY_LIMIT = 2048;

  const FLOW_HOST = 'flow.google.com';
  const FLOW_ORIGIN = 'https://flow.google.com';
  const FLOW_RPC_ID = 'nzlxg';
  const FLOW_FREQ = '[[["nzlxg","[]",null,"generic"]]]';

  const AISTUDIO_HOST = 'aistudio.google.com';
  const AISTUDIO_ORIGIN = 'https://aistudio.google.com';
  const AISTUDIO_MAKERSUITE_PREFIX =
    'https://alkalimakersuite-pa.clients6.google.com/$rpc/google.internal.alkali.applications.makersuite.v1.MakerSuiteService';
  const AISTUDIO_LIST_BILLING_ACCOUNTS_API = AISTUDIO_MAKERSUITE_PREFIX + '/ListBillingAccounts';
  const AISTUDIO_BATCH_GET_CREDITS_API = AISTUDIO_MAKERSUITE_PREFIX + '/BatchGetCredits';
  const AISTUDIO_PORTAL_PARAMS_API = AISTUDIO_MAKERSUITE_PREFIX + '/GetEmbeddedPortalParameters';
  const AISTUDIO_SDUI_API =
    'https://cloudconsole-pa.clients6.google.com/$rpc/google.internal.cloud.clientapi.sdui.BillingSduiService/GetSdui';
  const AISTUDIO_PAYMENTS_ORIGIN = 'https://payments.google.com';
  const AISTUDIO_USER_AGENT = 'grpc-web-javascript/0.1';
  const AISTUDIO_SERVICE_ID = 'AEFD-7695-64FA';
  const AISTUDIO_API_KEY_PATTERN = /"WIu0Nc"\s*:\s*"(AIza[0-9A-Za-z_-]{35})"/;
  const AISTUDIO_API_KEY_VALID_PATTERN = /^AIza[0-9A-Za-z_-]{35}$/;
  const AISTUDIO_PREPAY_HEADLINE_PATTERN = /class="[^"]*b3-balance-card-headline[^"]*"[^>]*>([^<]+)</i;
  const AISTUDIO_PREPAY_HINT_LINK_PATTERN = /<a\b[^>]*b3id-balance-card-balance-hint-link[^>]*>/i;
  const AISTUDIO_PREPAY_WIDGET_TOKEN_PATTERN = /(?:^|\s)data-widget-reference-token="([^"]+)"/i;
  const AISTUDIO_PREPAY_DS0_PATTERN =
    /AF_initDataCallback\(\{key:\s*'ds:0'[^}]*data:\s*(\[[\s\S]*?\])\s*,\s*sideChannel/;

  const FAMILY_PROVIDERS = {
    Google: ['GeminiWeb', 'AntigravityWeb', 'StitchWeb', 'GoogleFlowWeb', 'AiStudioBillingWeb'],
    WorkBuddy: ['WorkBuddy'],
    DeepSeekWeb: ['DeepSeekWeb'],
  };
  const GOOGLE_PROVIDERS = new Set(FAMILY_PROVIDERS.Google);
  const GOOGLE_PROVIDER_ORDER = FAMILY_PROVIDERS.Google;
  const VALID_FAMILIES = new Set(['Google', 'WorkBuddy', 'DeepSeekWeb']);

  const FAMILY_LABELS = {
    Google: 'Google 账号',
    WorkBuddy: 'WorkBuddy',
    DeepSeekWeb: 'DeepSeek',
  };

  const FAMILY_BADGE_LABELS = {
    Google: 'Google',
    WorkBuddy: 'WorkBuddy',
    DeepSeekWeb: 'DeepSeek',
  };

  const PROVIDER_LABELS = {
    GeminiWeb: 'Gemini',
    AntigravityWeb: 'Antigravity',
    StitchWeb: 'Stitch',
    GoogleFlowWeb: 'Google Flow',
    AiStudioBillingWeb: 'Gemini API',
    WorkBuddy: 'WorkBuddy',
    DeepSeekWeb: 'DeepSeek',
  };

  const TRIGGER_LABELS = {
    schedule: '定时计划',
    manual: '手动直连',
  };

  let pollTimer = null;
  let pollInFlight = false;

  /* ---------------------------------------------------------------- 存储 */

  function readValue(key, fallback) {
    try {
      const value = GM_getValue(key, fallback);
      return value === undefined || value === null ? fallback : value;
    } catch (error) {
      return fallback;
    }
  }

  function writeValue(key, value) {
    try {
      GM_setValue(key, value);
    } catch (error) {
      // 存储不可用时跳过写入：同步继续执行，仅缺少跨标签页去重。
    }
  }

  function deleteValue(key) {
    try {
      GM_deleteValue(key);
    } catch (error) {
      // 同上。
    }
  }

  function readMap(key) {
    try {
      const parsed = JSON.parse(readValue(key, '{}'));
      return parsed && typeof parsed === 'object' ? parsed : {};
    } catch (error) {
      return {};
    }
  }

  function writeMap(key, map) {
    writeValue(key, JSON.stringify(map));
  }

  function currentToken() {
    return String(readValue(KEY.token, '') || '');
  }

  function currentPort() {
    const value = Number(readValue(KEY.port, DEFAULT_PORT));
    return Number.isInteger(value) && value >= PORT_MIN && value <= PORT_MAX ? value : DEFAULT_PORT;
  }

  /** 读取本地配置的计划轮询间隔（秒），不以服务端返回值覆盖。 */
  function currentPollSeconds() {
    const value = Number(readValue(KEY.pollSeconds, POLL_FALLBACK_SECONDS));
    if (!Number.isFinite(value)) {
      return POLL_FALLBACK_SECONDS;
    }

    return Math.min(POLL_MAX_SECONDS, Math.max(POLL_MIN_SECONDS, Math.round(value)));
  }

  /** 读取「允许本设置页参与后台定时轮询」开关状态，默认开启。 */
  function isSettingsPollEnabled() {
    return readValue(KEY.settingsPoll, true) !== false;
  }

  function normalizeAccountId(accountId) {
    const value = String(accountId === undefined || accountId === null ? '' : accountId).trim();
    return value || DEFAULT_ACCOUNT_ID;
  }

  function isGoogleProvider(provider) {
    return GOOGLE_PROVIDERS.has(String(provider || ''));
  }

  function resolveReauthUrl(provider, authUser) {
    const slot = Number.isInteger(authUser) && authUser >= 0 ? authUser : 0;
    if (provider === 'GeminiWeb') {
      return slot > 0 ? GEMINI_ORIGIN + '/u/' + slot + '/usage' : GEMINI_ORIGIN + '/';
    }
    if (provider === 'AntigravityWeb') {
      return ANTIGRAVITY_ORIGIN + '/';
    }
    if (provider === 'StitchWeb') {
      return STITCH_ORIGIN + '/u/' + slot + '/settings';
    }
    if (provider === 'GoogleFlowWeb') {
      return FLOW_ORIGIN + '/u/' + slot + '/';
    }
    if (provider === 'AiStudioBillingWeb') {
      return AISTUDIO_ORIGIN + '/u/' + slot + '/billing';
    }
    if (provider === 'WorkBuddy') {
      const host = String(readValue(KEY.workbuddyHost, '') || WORKBUDDY_DEFAULT_HOST);
      return 'https://' + host + WORKBUDDY_REFERER_PATH;
    }
    if (provider === 'DeepSeekWeb') {
      return 'https://' + DEEPSEEK_HOST + '/';
    }
    return '';
  }

  /* -------------------------------------------------------- 浏览器账号清单 */

  function generateAccountId(existingAccounts) {
    const used = new Set(
      (Array.isArray(existingAccounts) ? existingAccounts : [])
        .map((item) => String((item && item.accountId) || ''))
    );

    for (let attempt = 0; attempt < 16; attempt += 1) {
      let hex = '';
      try {
        if (window.crypto && typeof window.crypto.getRandomValues === 'function') {
          const bytes = new Uint8Array(4);
          window.crypto.getRandomValues(bytes);
          hex = Array.from(bytes)
            .map((byte) => byte.toString(16).padStart(2, '0'))
            .join('');
        }
      } catch (error) {
        hex = '';
      }

      if (!hex) {
        hex = Math.floor(Math.random() * 0xffffffff)
          .toString(16)
          .padStart(8, '0')
          .slice(0, 8);
      }

      const id = 'acc_' + hex;
      if (!used.has(id)) {
        return id;
      }
    }

    return 'acc_' + Date.now().toString(16).slice(-8).padStart(8, '0');
  }

  function normalizeBillingAccountId(raw) {
    const cleaned = sanitizeText(raw, 96).replace(/^billingAccounts\//i, '').trim();
    if (!cleaned || cleaned.indexOf('/') >= 0 || /\s/.test(cleaned)) {
      return null;
    }

    return cleaned.length <= MAX_BILLING_ACCOUNT_ID_LENGTH
      ? cleaned
      : cleaned.slice(0, MAX_BILLING_ACCOUNT_ID_LENGTH);
  }

  function normalizeManagedAccount(raw) {
    if (!raw || typeof raw !== 'object') {
      return null;
    }

    const family = String(raw.family || '').trim();
    if (!VALID_FAMILIES.has(family)) {
      return null;
    }

    const rawId = String(raw.accountId || '').trim();
    if (!rawId) {
      return null;
    }

    const accountId = normalizeAccountId(rawId);
    const label = sanitizeText(raw.label, MAX_ACCOUNT_LABEL_LENGTH) || '';
    const enabled = raw.enabled !== false;

    if (family === 'Google') {
      const accountHint = sanitizeText(raw.accountHint, MAX_GOOGLE_EMAIL_LENGTH) || null;
      const displayName = sanitizeText(raw.displayName, MAX_GOOGLE_DISPLAY_NAME_LENGTH) || null;
      const authUser = Number.isInteger(raw.authUser) && raw.authUser >= 0 && raw.authUser <= MAX_GOOGLE_AUTH_USER
        ? raw.authUser
        : 0;
      const avatarUrl = sanitizeAvatarUrl(raw.avatarUrl) || null;
      const rawProviders = Array.isArray(raw.providers) ? raw.providers : [];
      const enabledMap = new Map();

      rawProviders.forEach((item) => {
        if (!item || typeof item !== 'object') {
          return;
        }
        const provider = String(item.provider || '').trim();
        if (GOOGLE_PROVIDERS.has(provider) && !enabledMap.has(provider)) {
          enabledMap.set(provider, item.enabled !== false);
        }
      });

      const providers = GOOGLE_PROVIDER_ORDER
        .filter((provider) => enabledMap.has(provider))
        .map((provider) => ({ provider: provider, enabled: enabledMap.get(provider) }));

      if (providers.length === 0) {
        return null;
      }

      const hasAiStudio = enabledMap.has('AiStudioBillingWeb');
      const billingAccountId = hasAiStudio ? normalizeBillingAccountId(raw.billingAccountId) : null;
      const billingAccountName = billingAccountId
        ? (sanitizeText(raw.billingAccountName, MAX_GOOGLE_DISPLAY_NAME_LENGTH) || null)
        : null;

      return {
        accountId: accountId,
        family: 'Google',
        label: label,
        displayName: displayName,
        accountHint: accountHint,
        authUser: authUser,
        avatarUrl: avatarUrl,
        billingAccountId: billingAccountId,
        billingAccountName: billingAccountName,
        enabled: enabled,
        providers: providers,
      };
    }

    const singleProvider = family === 'WorkBuddy' ? 'WorkBuddy' : 'DeepSeekWeb';
    const firstRaw = Array.isArray(raw.providers)
      ? raw.providers.find((item) => item && item.provider === singleProvider)
      : null;
    const providerEnabled = firstRaw ? firstRaw.enabled !== false : true;

    return {
      accountId: accountId,
      family: family,
      label: label,
      displayName: null,
      accountHint: null,
      authUser: null,
      avatarUrl: null,
      billingAccountId: null,
      billingAccountName: null,
      enabled: enabled,
      providers: [{ provider: singleProvider, enabled: providerEnabled }],
    };
  }

  function readManagedAccounts() {
    let parsed;
    try {
      const raw = readValue(KEY.managedAccounts, '[]');
      parsed = typeof raw === 'string' ? JSON.parse(raw) : raw;
    } catch (error) {
      return [];
    }

    if (!Array.isArray(parsed)) {
      return [];
    }

    const result = [];
    const seen = new Set();

    for (let index = 0; index < parsed.length; index += 1) {
      if (result.length >= MAX_MANAGED_ACCOUNTS) {
        break;
      }

      const normalized = normalizeManagedAccount(parsed[index]);
      if (!normalized) {
        continue;
      }

      const key = normalized.family + '|' + normalized.accountId;
      if (seen.has(key)) {
        continue;
      }

      seen.add(key);
      result.push(normalized);
    }

    return result;
  }

  function writeManagedAccounts(accounts) {
    const cleaned = [];
    const seen = new Set();

    (Array.isArray(accounts) ? accounts : []).forEach((item) => {
      if (cleaned.length >= MAX_MANAGED_ACCOUNTS) {
        return;
      }

      const normalized = normalizeManagedAccount(item);
      if (!normalized) {
        return;
      }

      const key = normalized.family + '|' + normalized.accountId;
      if (seen.has(key)) {
        return;
      }

      seen.add(key);
      cleaned.push(normalized);
    });

    writeValue(KEY.managedAccounts, JSON.stringify(cleaned));
    return cleaned;
  }

  function buildEnabledEntryMap(accounts) {
    const map = new Map();
    accounts.forEach((account) => {
      if (account.enabled === false) {
        return;
      }

      account.providers.forEach((item) => {
        if (item.enabled === false) {
          return;
        }

        map.set(account.accountId + '|' + item.provider, {
          account: account,
          provider: item.provider,
        });
      });
    });
    return map;
  }

  function buildSyncAccountsPayload(accounts) {
    return accounts
      .filter((account) => VALID_FAMILIES.has(account.family) && account.providers.length > 0)
      .slice(0, MAX_MANAGED_ACCOUNTS)
      .map((account) => {
        const record = {
          accountId: account.accountId,
          family: account.family,
          label: account.label || '',
          providers: account.providers.map((item) => ({
            provider: item.provider,
            enabled: account.enabled !== false && item.enabled !== false,
          })),
        };

        if (account.family === 'Google') {
          record.accountHint = account.accountHint || null;
          record.authUser = Number.isInteger(account.authUser) ? account.authUser : 0;
          record.avatarUrl = sanitizeAvatarUrl(account.avatarUrl) || null;
        }

        return record;
      });
  }

  /** 将本地浏览器账号清单原子同步至本机 Pawland（PUT /v1/bridge/accounts）。 */
  async function syncManagedAccountsToDesktop(tokenOverride, portOverride) {
    const token = tokenOverride || currentToken();
    const port = portOverride || currentPort();

    if (!token) {
      return { ok: false, message: UNPAIRED_HINT };
    }

    const managed = readManagedAccounts();
    const payload = { accounts: buildSyncAccountsPayload(managed) };

    let response;
    try {
      response = await request({
        method: 'PUT',
        url: bridgeUrl(port, '/v1/bridge/accounts'),
        headers: bridgeHeaders(token, { 'Content-Type': 'application/json' }),
        data: JSON.stringify(payload),
        timeout: 10000,
      });
    } catch (error) {
      return { ok: false, message: '同步账号清单失败：' + describeError(error) + '。' };
    }

    if (response.status === 401) {
      markUnpaired();
      if (isSettingsPage()) {
        applyUnpairedState(UNPAIRED_HINT);
      }
      return { ok: false, unauthorized: true, message: UNPAIRED_HINT };
    }

    if (response.status !== 200) {
      let detail = '';
      try {
        const parsed = JSON.parse(response.responseText);
        if (parsed && typeof parsed.error === 'string') {
          detail = clampText(sanitizeText(parsed.error, LOG_MESSAGE_LIMIT), LOG_MESSAGE_LIMIT);
        }
      } catch (error) {
        detail = '';
      }

      return {
        ok: false,
        message: detail || ('同步账号清单失败（HTTP ' + response.status + '）。'),
      };
    }

    writeValue(KEY.lastAutoResyncAt, Date.now());
    let result = null;
    try {
      result = JSON.parse(response.responseText);
    } catch (error) {
      result = null;
    }

    return {
      ok: Boolean(result && result.accepted),
      data: result,
    };
  }

  function isAutoResyncAllowed() {
    const last = Number(readValue(KEY.lastAutoResyncAt, 0)) || 0;
    return Date.now() - last >= AUTO_RESYNC_COOLDOWN_MS;
  }

  /* ---------------------------------------------------------------- 请求 */

  /**
   * 经扩展后台发起请求：浏览器自动附带目标站点最新 Cookie，不受页面同源策略限制。
   */
  function request(options) {
    return new Promise((resolve, reject) => {
      GM_xmlhttpRequest({
        method: options.method || 'GET',
        url: options.url,
        headers: options.headers || {},
        data: options.data,
        timeout: options.timeout || 20000,
        anonymous: Boolean(options.anonymous),
        onload: (response) => {
          resolve({
            status: response.status,
            responseText: typeof response.responseText === 'string' ? response.responseText : '',
          });
        },
        onerror: () => reject(new Error('网络请求失败')),
        ontimeout: () => reject(new Error('请求超时')),
        onabort: () => reject(new Error('请求被中断')),
      });
    });
  }

  function bridgeUrl(port, path) {
    return 'http://127.0.0.1:' + port + path;
  }

  /** 构造发往本机 Pawland 的公共请求头（含配对令牌、轮询间隔、版本与客户端类型）。 */
  function bridgeHeaders(token, extra, pollSecondsOverride) {
    const headers = Object.assign({ Accept: 'application/json' }, extra || {});
    headers[TOKEN_HEADER] = token;
    headers[POLL_HEADER] = String(pollSecondsOverride || currentPollSeconds());
    headers[VERSION_HEADER] = SCRIPT_VERSION;
    headers[CLIENT_KIND_HEADER] = CLIENT_KIND;
    return headers;
  }

  /* ---------------------------------------------------- Stitch 多账号令牌 */

  function readStitchTokensMap() {
    return readMap(KEY.stitchTokens);
  }

  /** 按 accountId 读取 Stitch 令牌；若账号登录顺序已变化则视为失效。 */
  function readStitchToken(accountId, authUser) {
    const map = readStitchTokensMap();
    const entry = map[normalizeAccountId(accountId)];
    if (typeof entry === 'string') {
      return entry;
    }

    if (entry && typeof entry === 'object' && typeof entry.token === 'string' && entry.token) {
      if (Number.isInteger(authUser) && Number.isInteger(entry.authUser) && entry.authUser !== authUser) {
        return '';
      }

      return entry.token;
    }

    return '';
  }

  function hasStitchToken(accountId) {
    const map = readStitchTokensMap();
    const entry = map[normalizeAccountId(accountId)];
    if (typeof entry === 'string') {
      return entry.length > 0;
    }

    return Boolean(entry && typeof entry === 'object' && typeof entry.token === 'string' && entry.token);
  }

  function writeStitchToken(accountId, token, authUser) {
    const map = readStitchTokensMap();
    map[normalizeAccountId(accountId)] = {
      token: String(token || ''),
      authUser: Number.isInteger(authUser) && authUser >= 0 ? authUser : 0,
    };
    writeMap(KEY.stitchTokens, map);

    if (readValue(LEGACY_STITCH_AT_KEY, '')) {
      deleteValue(LEGACY_STITCH_AT_KEY);
    }
  }

  function deleteStitchToken(accountId) {
    const key = normalizeAccountId(accountId);
    const map = readStitchTokensMap();
    if (!Object.prototype.hasOwnProperty.call(map, key)) {
      return;
    }

    delete map[key];
    if (Object.keys(map).length === 0) {
      deleteValue(KEY.stitchTokens);
    } else {
      writeMap(KEY.stitchTokens, map);
    }
  }

  /* ----------------------------------------------- Google Flow 多账号令牌 */

  function readFlowAuthMap() {
    return readMap(KEY.flowTokens);
  }

  /** 按 accountId 读取 Google Flow 令牌与页面构建参数；账号登录顺序变化时视为失效。 */
  function readFlowAuth(accountId, authUser) {
    const map = readFlowAuthMap();
    const entry = map[normalizeAccountId(accountId)];
    if (!entry || typeof entry !== 'object' || typeof entry.snlm0e !== 'string' || !entry.snlm0e) {
      return null;
    }

    if (Number.isInteger(authUser) && Number.isInteger(entry.authUser) && entry.authUser !== authUser) {
      return null;
    }

    return {
      snlm0e: entry.snlm0e,
      bl: typeof entry.bl === 'string' ? entry.bl : '',
      fsid: typeof entry.fsid === 'string' ? entry.fsid : '',
    };
  }

  function hasFlowAuth(accountId) {
    const map = readFlowAuthMap();
    const entry = map[normalizeAccountId(accountId)];
    return Boolean(entry && typeof entry === 'object' && typeof entry.snlm0e === 'string' && entry.snlm0e);
  }

  function writeFlowAuth(accountId, snlm0e, bl, fsid, authUser) {
    const map = readFlowAuthMap();
    map[normalizeAccountId(accountId)] = {
      snlm0e: String(snlm0e || ''),
      bl: String(bl || ''),
      fsid: String(fsid || ''),
      authUser: Number.isInteger(authUser) && authUser >= 0 ? authUser : 0,
    };
    writeMap(KEY.flowTokens, map);
  }

  function deleteFlowAuth(accountId) {
    const key = normalizeAccountId(accountId);
    const map = readFlowAuthMap();
    if (!Object.prototype.hasOwnProperty.call(map, key)) {
      return;
    }

    delete map[key];
    if (Object.keys(map).length === 0) {
      deleteValue(KEY.flowTokens);
    } else {
      writeMap(KEY.flowTokens, map);
    }
  }

  /* ------------------------------------------------------- 页面上下文缓存 */

  function readCookie(name) {
    const prefix = name + '=';
    const all = document.cookie ? document.cookie.split(';') : [];

    for (let index = 0; index < all.length; index += 1) {
      const item = all[index].trim();
      if (item.indexOf(prefix) === 0) {
        return item.substring(prefix.length);
      }
    }

    return '';
  }

  function hostIs(host, domain) {
    return host === domain || host.endsWith('.' + domain);
  }

  function isGoogleHost(host) {
    return hostIs(host, 'google.com');
  }

  function isWorkBuddyHost(host) {
    return hostIs(host, 'workbuddy.cn') || hostIs(host, 'codebuddy.cn');
  }

  function readSapisid() {
    return readCookie('SAPISID') || readCookie('__Secure-3PAPISID') || readCookie('__Secure-1PAPISID');
  }

  /**
   * 判断当前页面是否为 Gemini 用量页（含 /u/<数字>/usage 多账号形态）。
   * 只有这里才会出现账号邮箱，聊天页一律不读正文。
   */
  function isGeminiUsagePage() {
    const path = String(location.pathname || '');
    return path === '/usage'
      || path === '/usage/'
      || /^\/u\/\d+\/usage\/?$/.test(path);
  }

  /**
   * 从 Gemini 用量页读取默认账号邮箱，用作无多账号发现结果时的回退提示。
   *
   * 仅在默认账号用量页读取：聊天页正文可能出现他人邮箱，非默认账号不写入单值缓存。
   */
  function readAccountEmail() {
    if (!isGeminiUsagePage()) {
      return '';
    }

    const slotMatch = String(location.pathname || '').match(/^\/u\/(\d+)\/usage\/?$/);
    if (slotMatch && Number(slotMatch[1]) !== 0) {
      return '';
    }

    try {
      const link = document.querySelector('a[href^="mailto:"]');
      let email = link ? String(link.getAttribute('href') || '') : '';

      if (email.toLowerCase().indexOf('mailto:') === 0) {
        email = email.substring('mailto:'.length);
      }

      if (!email && document.body) {
        const match = String(document.body.innerText || '')
          .match(/[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}/);
        if (match) {
          email = match[0];
        }
      }

      return String(email || '').trim();
    } catch (error) {
      return '';
    }
  }

  /**
   * 解包 DeepSeek 页面的 localStorage.userToken：
   * 页面存储的是 {"value":"…","__version":"0"} 包装结构，直接用作 Bearer 会返回 40003。
   */
  function unpackDeepSeekToken(raw) {
    const text = String(raw || '').trim();
    if (!text) {
      return '';
    }

    if (text.charAt(0) !== '{') {
      return text;
    }

    try {
      const parsed = JSON.parse(text);
      return parsed && typeof parsed.value === 'string' ? parsed.value.trim() : '';
    } catch (error) {
      return '';
    }
  }

  function readDeepSeekToken() {
    try {
      return unpackDeepSeekToken(window.localStorage.getItem('userToken'));
    } catch (error) {
      return '';
    }
  }

  /**
   * 从设置页 HTML 提取 Wiz XSRF 令牌（SNlM0e）与可选的构建标识（cfb2h）。
   *
   * 只做正则提取，不渲染、不缓存整页正文；提取的令牌仅用于发起对应账号的额度请求。
   */
  function extractStitchAuth(html) {
    const source = String(html || '');
    const token = source.match(/"SNlM0e"\s*:\s*"([^"]+)"/);
    const build = source.match(/"cfb2h"\s*:\s*"([^"]+)"/);

    return {
      token: token ? token[1] : '',
      bl: build ? build[1] : '',
    };
  }

  function extractFlowAuth(html) {
    const source = String(html || '');
    const snlm0e = source.match(/"SNlM0e"\s*:\s*"([^"]+)"/);
    const bl = source.match(/"cfb2h"\s*:\s*"([^"]+)"/);
    const fsid = source.match(/"FdrFJe"\s*:\s*"([^"]+)"/) || source.match(/"FdrFJe"\s*:\s*(-?\d+)/);

    return {
      snlm0e: snlm0e ? snlm0e[1] : '',
      bl: bl ? bl[1] : '',
      fsid: fsid ? String(fsid[1]) : '',
    };
  }

  function extractAiStudioApiKey(html) {
    const match = String(html || '').match(AISTUDIO_API_KEY_PATTERN);
    return match ? match[1] : '';
  }

  function readPageFlowAuth() {
    try {
      const data = window.WIZ_global_data;
      if (data && typeof data.SNlM0e === 'string' && data.SNlM0e) {
        return {
          snlm0e: data.SNlM0e,
          bl: typeof data.cfb2h === 'string' ? data.cfb2h : '',
          fsid: data.FdrFJe !== undefined && data.FdrFJe !== null ? String(data.FdrFJe) : '',
        };
      }
    } catch (error) {
      // 页面未暴露 WIZ_global_data 时继续扫描内联脚本。
    }

    try {
      const scripts = document.querySelectorAll('script');
      for (let index = 0; index < scripts.length; index += 1) {
        const text = scripts[index].textContent || '';
        if (text.indexOf('SNlM0e') < 0) {
          continue;
        }

        const parsed = extractFlowAuth(text);
        if (parsed.snlm0e) {
          return parsed;
        }
      }
    } catch (error) {
      // 页面结构异常时按未读取处理，缺失令牌的同步会自动请求对应页面。
    }

    return null;
  }

  function readPageAiStudioApiKey() {
    try {
      const scripts = document.querySelectorAll('script');
      for (let index = 0; index < scripts.length; index += 1) {
        const text = scripts[index].textContent || '';
        if (text.indexOf('WIu0Nc') < 0) {
          continue;
        }

        const key = extractAiStudioApiKey(text);
        if (key) {
          return key;
        }
      }
    } catch (error) {
      // 页面结构异常时忽略，待同步或扫描时主动拉取。
    }

    return '';
  }

  /**
   * 在 Stitch 页面中优先读取 window.WIZ_global_data.SNlM0e；无法读取时回退至扫描内联脚本。
   *
   * 仅读取 <script> 文本，不读取页面可见正文，也不修改页面。
   * 篡改猴沙箱中的 window 通常为隔离副本而无法访问页面全局变量，因此主要回退路径为脚本扫描。
   */
  function readPageStitchToken() {
    try {
      const data = window.WIZ_global_data;
      if (data && typeof data.SNlM0e === 'string' && data.SNlM0e) {
        return data.SNlM0e;
      }
    } catch (error) {
      // 页面未暴露 WIZ_global_data 时继续扫描内联脚本。
    }

    try {
      const scripts = document.querySelectorAll('script');
      for (let index = 0; index < scripts.length; index += 1) {
        const text = scripts[index].textContent || '';
        if (text.indexOf('SNlM0e') < 0) {
          continue;
        }

        const parsed = extractStitchAuth(text);
        if (parsed.token) {
          return parsed.token;
        }
      }
    } catch (error) {
      // 页面结构异常时按未读取处理，缺失令牌的同步会自动请求设置页。
    }

    return '';
  }

  /**
   * 访问对应站点页面时同步刷新篡改猴私有缓存；缓存仅保留在扩展存储中，不写入任何请求体。
   */
  function cacheSiteCredentials() {
    const host = location.hostname;

    if (isGoogleHost(host)) {
      const sapisid = readSapisid();
      if (sapisid) {
        writeValue(KEY.sapisid, sapisid);
      }

      if (host === 'gemini.google.com') {
        const email = readAccountEmail();
        if (email) {
          writeValue(KEY.accountHint, email);
        }
      }
    }

    if (host === DEEPSEEK_HOST) {
      const token = readDeepSeekToken();
      if (token) {
        writeValue(KEY.deepseekToken, token);
      }
    }

    if (host === STITCH_HOST) {
      const stitchToken = readPageStitchToken();
      if (stitchToken) {
        const slotMatch = String(location.pathname || '').match(/^\/u\/(\d+)(?:\/|$)/);
        const pageAuthUser = slotMatch ? Number(slotMatch[1]) : 0;
        const map = readStitchTokensMap();
        let updated = false;

        Object.keys(map).forEach((id) => {
          const item = map[id];
          if (item && typeof item === 'object' && item.authUser === pageAuthUser && item.token !== stitchToken) {
            item.token = stitchToken;
            updated = true;
          }
        });

        if (updated) {
          writeMap(KEY.stitchTokens, map);
        }
      }
    }

    if (host === FLOW_HOST) {
      const flowAuth = readPageFlowAuth();
      if (flowAuth && flowAuth.snlm0e) {
        const slotMatch = String(location.pathname || '').match(/^\/u\/(\d+)(?:\/|$)/);
        const pageAuthUser = slotMatch ? Number(slotMatch[1]) : 0;
        const map = readFlowAuthMap();
        let updated = false;

        Object.keys(map).forEach((id) => {
          const item = map[id];
          if (item && typeof item === 'object' && item.authUser === pageAuthUser && item.snlm0e !== flowAuth.snlm0e) {
            item.snlm0e = flowAuth.snlm0e;
            item.bl = flowAuth.bl || item.bl || '';
            item.fsid = flowAuth.fsid || item.fsid || '';
            updated = true;
          }
        });

        if (updated) {
          writeMap(KEY.flowTokens, map);
        }
      }
    }

    if (host === AISTUDIO_HOST) {
      const apiKey = readPageAiStudioApiKey();
      if (apiKey) {
        writeValue(KEY.aistudioApiKey, apiKey);
      }
    }

    if (isWorkBuddyHost(host)) {
      writeValue(KEY.workbuddyHost, host);
    }
  }

  /* ------------------------------------------------------------ 脱敏与日志 */

  function clampText(value, limit) {
    const text = String(value === undefined || value === null ? '' : value)
      .replace(/\s+/g, ' ')
      .trim();

    return text.length > limit ? text.substring(0, limit) + '…' : text;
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

  /** 对邮箱进行脱敏处理，避免在本地日志中写入完整邮箱原文。 */
  function maskEmail(email) {
    const raw = String(email || '').trim();
    if (!raw) {
      return '';
    }

    const at = raw.indexOf('@');
    if (at <= 0 || at === raw.length - 1) {
      return raw.length <= 2 ? raw.charAt(0) + '***' : raw.slice(0, 2) + '***';
    }

    const local = raw.substring(0, at);
    const domain = raw.substring(at + 1);
    if (local.length === 1) {
      return local + '***@' + domain;
    }
    if (local.length === 2) {
      return local.charAt(0) + '*@' + domain;
    }

    return local.slice(0, 2) + '***' + local.slice(-1) + '@' + domain;
  }

  function maskEmailsInText(text) {
    return String(text === undefined || text === null ? '' : text).replace(
      /[A-Za-z0-9._%+\-*]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}/g,
      (match) => (match.indexOf('*') >= 0 ? match : maskEmail(match))
    );
  }

  /** 构造写入本地日志的脱敏短账号标识，绝不包含邮箱原文或凭据。 */
  function buildSafeAccountTag(task) {
    if (!task || typeof task !== 'object') {
      return '';
    }

    const label = typeof task.label === 'string' ? maskEmailsInText(task.label).trim() : '';
    if (label) {
      return clampText(label, 24);
    }

    const hint = typeof task.accountHint === 'string' ? task.accountHint.trim() : '';
    if (hint) {
      return clampText(maskEmail(hint), 32);
    }

    if (Number.isInteger(task.authUser) && task.authUser >= 0) {
      return '账号 ' + (task.authUser + 1);
    }

    const accountId = normalizeAccountId(task.accountId);
    if (accountId !== DEFAULT_ACCOUNT_ID) {
      return '#' + accountId.slice(0, 6);
    }

    return '';
  }

  function readLogs() {
    try {
      const parsed = JSON.parse(readValue(KEY.logs, '[]'));
      if (!Array.isArray(parsed)) {
        return [];
      }

      return parsed.filter((entry) => entry && typeof entry === 'object' && Number(entry.at) > 0);
    } catch (error) {
      return [];
    }
  }

  /** 追加一条脱敏同步日志（不含邮箱原文、凭据与原始响应正文）。 */
  function appendLog(entry) {
    const list = readLogs();
    list.push({
      at: Date.now(),
      provider: clampText(entry.provider, 32),
      accountTag: clampText(maskEmailsInText(entry.accountTag || ''), 32),
      trigger: entry.trigger === 'manual' ? 'manual' : 'schedule',
      ok: Boolean(entry.ok),
      message: clampText(maskEmailsInText(entry.message), LOG_MESSAGE_LIMIT),
    });

    writeValue(KEY.logs, JSON.stringify(list.slice(-LOG_LIMIT)));

    if (isSettingsPage() && consoleState.els.logList) {
      renderLogs();
    }
  }

  function clearLogs() {
    deleteValue(KEY.logs);
  }

  /* ------------------------------------------------------------ 计划轮询 */

  function stopPolling() {
    if (pollTimer !== null) {
      window.clearTimeout(pollTimer);
      pollTimer = null;
    }
  }

  function scheduleNext() {
    stopPolling();

    pollTimer = window.setTimeout(() => {
      pollTimer = null;
      void runPoll();
    }, currentPollSeconds() * 1000);
  }

  function markUnpaired() {
    deleteValue(KEY.token);
  }

  function describeError(error) {
    return error && error.message ? String(error.message) : '未知错误';
  }

  /**
   * 单任务的跨标签页租约：同一任务正在被某个标签页抓取时，其他标签页不重复发起。
   *
   * 租约在同步结束（成功或失败）后立即释放，45 秒仅为标签页异常关闭或请求悬挂时的超时保护时长；
   * 若不立即释放，手动刷新会在该时长内被阻塞。
   */
  function acquireLease(task) {
    const key = leaseKey(task);
    const now = Date.now();
    const map = readMap(KEY.leases);

    Object.keys(map).forEach((name) => {
      if (!(Number(map[name]) > now)) {
        delete map[name];
      }
    });

    if (Number(map[key]) > now) {
      writeMap(KEY.leases, map);
      return false;
    }

    map[key] = now + LEASE_MS;
    writeMap(KEY.leases, map);
    return true;
  }

  function leaseKey(task) {
    return normalizeAccountId(task && task.accountId) + '|' + String((task && task.provider) || '');
  }

  function releaseLease(task) {
    const key = leaseKey(task);
    const map = readMap(KEY.leases);

    if (Object.prototype.hasOwnProperty.call(map, key)) {
      delete map[key];
      writeMap(KEY.leases, map);
    }
  }

  /* --------------------------------------------------- Google 多账号发现 */

  /**
   * 解析 accounts.google.com/ListAccounts 响应，提取当前浏览器已登录 Google 账号列表。
   * 仅解析 authUserIndex、email、displayName 与头像地址，不写入控制台或本地日志。
   */
  function parseGoogleListAccounts(responseText) {
    const cleaned = String(responseText || '').replace(/^\)\]\}'\s*/, '').trim();
    if (!cleaned) {
      return null;
    }

    let root;
    try {
      root = JSON.parse(cleaned);
    } catch (error) {
      return null;
    }

    const list = Array.isArray(root) && Array.isArray(root[1]) ? root[1] : null;
    if (!list) {
      return null;
    }

    const accounts = [];
    for (let index = 0; index < list.length; index += 1) {
      const item = list[index];
      if (!Array.isArray(item)) {
        continue;
      }

      // item[9] === 0 或 item[14] === 1 表示该登录项已退出登录或会话失效，但仍占用数组下标。
      if (item[9] === 0 || item[14] === 1) {
        continue;
      }

      const displayName = sanitizeText(item[2], 64);
      let email = sanitizeText(item[3], 254);
      if (!email) {
        for (let fieldIndex = 0; fieldIndex < item.length; fieldIndex += 1) {
          const candidate = item[fieldIndex];
          if (typeof candidate === 'string' && /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(candidate.trim())) {
            email = sanitizeText(candidate, 254);
            break;
          }
        }
      }

      if (!email && !displayName) {
        continue;
      }

      let avatarUrl = sanitizeAvatarUrl(item[4]);
      if (!avatarUrl) {
        for (let fieldIndex = 0; fieldIndex < item.length; fieldIndex += 1) {
          const candidate = sanitizeAvatarUrl(item[fieldIndex]);
          if (candidate) {
            avatarUrl = candidate;
            break;
          }
        }
      }

      accounts.push({
        authUserIndex: index,
        email: email,
        displayName: displayName,
        avatarUrl: avatarUrl,
      });
    }

    return accounts;
  }

  /**
   * 通过只读 ListAccounts 接口发现当前浏览器已登录的 Google 账号列表。
   * 请求失败或响应无法解析时返回 null，避免覆盖 Pawland 侧已缓存的账号列表。
   */
  async function discoverGoogleAccounts() {
    try {
      const response = await request({
        method: 'POST',
        url: GOOGLE_LIST_ACCOUNTS_URL,
        data: ' ',
        headers: {
          'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
          Origin: GEMINI_ORIGIN,
          Referer: GEMINI_ORIGIN + '/',
          Accept: '*/*',
        },
        timeout: 12000,
      });

      if (response.status !== 200) {
        return null;
      }

      return parseGoogleListAccounts(response.responseText);
    } catch (error) {
      return null;
    }
  }

  function normalizeDiagTrigger(trigger) {
    return trigger === 'manual' ? 'manual' : 'auto';
  }

  /**
   * 解析目标 Google 任务对应的 authuser 索引与匹配来源：
   * 优先按 task.accountHint（邮箱）大小写不敏感匹配实时发现列表，未命中时回退 task.authUser，最后回退 0。
   */
  function resolveGoogleAuthUserDetail(task, discovered) {
    const hint = task && typeof task.accountHint === 'string'
      ? task.accountHint.trim().toLowerCase()
      : '';

    if (hint && Array.isArray(discovered)) {
      for (let index = 0; index < discovered.length; index += 1) {
        const item = discovered[index];
        if (!item || typeof item.email !== 'string') {
          continue;
        }

        if (item.email.trim().toLowerCase() === hint
          && Number.isInteger(item.authUserIndex)
          && item.authUserIndex >= 0) {
          return { authUserIndex: item.authUserIndex, match: 'email' };
        }
      }
    }

    if (task && Number.isInteger(task.authUser) && task.authUser >= 0) {
      return { authUserIndex: task.authUser, match: 'fallback' };
    }

    return { authUserIndex: 0, match: 'default' };
  }

  function resolveGoogleAuthUser(task, discovered) {
    return resolveGoogleAuthUserDetail(task, discovered).authUserIndex;
  }

  function findDiscoveredEmailByIndex(discovered, authUser) {
    if (!Array.isArray(discovered)) {
      return '';
    }

    for (let index = 0; index < discovered.length; index += 1) {
      const item = discovered[index];
      if (item && item.authUserIndex === authUser && typeof item.email === 'string' && item.email.trim()) {
        return item.email.trim();
      }
    }

    return '';
  }

  async function runPoll() {
    if (pollInFlight) {
      return;
    }

    const root = getSettingsRoot();
    if (root && root.dataset.pawlandOwner === 'extension') {
      stopPolling();
      return;
    }

    if (isSettingsPage() && !isSettingsPollEnabled()) {
      return;
    }

    pollInFlight = true;
    try {
      await checkPlan();
    } catch (error) {
      // 未运行、超时或接口异常安静忽略，不在页面上留下痕迹。
    } finally {
      pollInFlight = false;
      const latestRoot = getSettingsRoot();
      const yielded = Boolean(latestRoot && latestRoot.dataset.pawlandOwner === 'extension');
      if (!yielded && (!isSettingsPage() || isSettingsPollEnabled())) {
        scheduleNext();
      }
    }
  }

  /** 检查桌面端账号清单是否为空；若本地已有配置且超出冷却时间，则补发一次同步。 */
  async function ensureDesktopAccountsSynced(token, port) {
    const now = Date.now();
    const lastCheck = Number(readValue(KEY.lastDesktopCheckAt, 0)) || 0;
    if (now - lastCheck < DESKTOP_EMPTY_CHECK_INTERVAL_MS) {
      return false;
    }

    writeValue(KEY.lastDesktopCheckAt, now);

    let response;
    try {
      response = await request({
        url: bridgeUrl(port, '/v1/bridge/accounts'),
        headers: bridgeHeaders(token),
        timeout: 8000,
      });
    } catch (error) {
      return false;
    }

    if (response.status === 401) {
      markUnpaired();
      if (isSettingsPage()) {
        applyUnpairedState(UNPAIRED_HINT);
      }
      return false;
    }

    if (response.status !== 200) {
      return false;
    }

    let payload;
    try {
      payload = JSON.parse(response.responseText);
    } catch (error) {
      return false;
    }

    const remoteAccounts = payload && Array.isArray(payload.accounts) ? payload.accounts : [];
    if (remoteAccounts.length === 0 && isAutoResyncAllowed()) {
      const result = await syncManagedAccountsToDesktop(token, port);
      return result.ok;
    }

    return false;
  }

  /** 拉取刷新计划并按本地已启用账号执行同步（后台标签页同样持续执行）。 */
  async function checkPlan() {
    const token = currentToken();
    if (!token) {
      return;
    }

    if (isSettingsPage() && consoleState.busy) {
      return;
    }

    const now = Date.now();
    const last = Number(readValue(KEY.lastPlanAt, 0)) || 0;

    // 跨标签页节流：全浏览器每个周期仅查询一次计划。
    if (now - last < currentPollSeconds() * 900) {
      return;
    }

    writeValue(KEY.lastPlanAt, now);

    const port = currentPort();
    let response;

    try {
      response = await request({
        url: bridgeUrl(port, '/v1/bridge/plan'),
        headers: bridgeHeaders(token),
        timeout: 8000,
      });
    } catch (error) {
      return;
    }

    if (response.status === 401) {
      markUnpaired();
      if (isSettingsPage()) {
        applyUnpairedState(UNPAIRED_HINT);
      }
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

    const managed = readManagedAccounts();
    if (managed.length === 0) {
      return;
    }

    const enabledMap = buildEnabledEntryMap(managed);
    if (enabledMap.size === 0) {
      return;
    }

    const rawTasks = plan && Array.isArray(plan.tasks) ? plan.tasks : [];
    const due = [];

    rawTasks.forEach((task) => {
      if (!task || !task.provider || task.due !== true) {
        return;
      }

      const accountId = normalizeAccountId(task.accountId);
      const entry = enabledMap.get(accountId + '|' + String(task.provider));
      if (!entry) {
        return;
      }

      due.push({
        accountId: accountId,
        provider: entry.provider,
        accountHint: entry.account.accountHint || task.accountHint || null,
        authUser: Number.isInteger(entry.account.authUser) ? entry.account.authUser : task.authUser,
        billingAccountId: entry.account.billingAccountId || null,
        label: entry.account.label || '',
        manual: task.manual === true,
      });
    });

    if (rawTasks.length === 0) {
      await ensureDesktopAccountsSynced(token, port);
      if (!currentToken()) {
        return;
      }
    }

    const hasGoogleTask = due.some((task) => isGoogleProvider(task.provider));
    let discovered = null;
    if (hasGoogleTask) {
      discovered = await discoverGoogleAccounts();
      if (Array.isArray(discovered)) {
        consoleState.discoveredGoogleAccounts = discovered;
      }
    }

    let executed = false;
    for (let index = 0; index < due.length; index += 1) {
      const task = due[index];
      if (!acquireLease(task)) {
        continue;
      }

      try {
        await syncTask(task, token, port, 'schedule', discovered || []);
        executed = true;
      } finally {
        releaseLease(task);
      }

      if (!currentToken()) {
        if (isSettingsPage()) {
          applyUnpairedState(UNPAIRED_HINT);
        }
        return;
      }
    }

    if (executed && isSettingsPage() && !consoleState.busy && currentToken()) {
      void refreshAccounts(false, { preserveEditing: true });
    }
  }

  /** 执行单源同步并记录脱敏日志。 */
  async function syncTask(task, token, port, trigger, discovered) {
    const provider = String((task && task.provider) || '');
    const accountId = normalizeAccountId(task && task.accountId);
    let googleAccounts = Array.isArray(discovered) ? discovered : null;
    let result;

    try {
      if (isGoogleProvider(provider) && googleAccounts === null) {
        googleAccounts = (await discoverGoogleAccounts()) || [];
      }

      const diagTrigger = normalizeDiagTrigger(trigger);
      if (provider === 'GeminiWeb') {
        result = await syncGemini(token, port, task, googleAccounts || [], diagTrigger);
      } else if (provider === 'AntigravityWeb') {
        result = await syncAntigravity(token, port, task, googleAccounts || [], diagTrigger);
      } else if (provider === 'StitchWeb') {
        result = await syncStitch(token, port, task, googleAccounts || [], diagTrigger);
      } else if (provider === 'GoogleFlowWeb') {
        result = await syncGoogleFlow(token, port, task, googleAccounts || [], diagTrigger);
      } else if (provider === 'AiStudioBillingWeb') {
        result = await syncAiStudioBilling(token, port, task, googleAccounts || [], diagTrigger);
      } else if (provider === 'WorkBuddy') {
        result = await syncWorkBuddy(token, port, accountId, diagTrigger);
      } else if (provider === 'DeepSeekWeb') {
        result = await syncDeepSeek(token, port, accountId, diagTrigger);
      } else {
        result = { ok: false, message: '未知来源，已跳过（请升级脚本）。' };
      }
    } catch (error) {
      result = { ok: false, message: '同步失败：' + describeError(error) + '。' };
    }

    appendLog({
      provider: provider,
      accountTag: buildSafeAccountTag(task),
      trigger: trigger,
      ok: result.ok,
      message: result.message,
    });
    return result;
  }

  /** 将采集结果推送至本机 Pawland（请求体不含任何凭据）。 */
  async function pushSnapshot(port, token, payload) {
    const body = Object.assign(
      { scriptVersion: SCRIPT_VERSION, fetchedAt: new Date().toISOString() },
      payload
    );
    if (!body.diag) {
      delete body.diag;
    }

    const response = await request({
      method: 'POST',
      url: bridgeUrl(port, '/v1/bridge/ingest'),
      headers: bridgeHeaders(token, { 'Content-Type': 'application/json' }),
      data: JSON.stringify(body),
      timeout: 15000,
    });

    if (response.status === 401) {
      markUnpaired();
      return { ok: false, message: UNPAIRED_HINT };
    }

    try {
      const parsed = JSON.parse(response.responseText);
      if (parsed && typeof parsed.message === 'string' && parsed.message) {
        return { ok: parsed.succeeded === true, message: parsed.message };
      }
    } catch (error) {
      // 响应不是 JSON 时退回状态码。
    }

    return { ok: response.status >= 200 && response.status < 300, message: 'HTTP ' + response.status };
  }

  /* ---------------------------------------------------------------- 各来源 */

  function resolveGoogleAccountHint(task, discovered, authUser) {
    const taskHint = task && typeof task.accountHint === 'string' ? task.accountHint.trim() : '';
    const discoveredHint = findDiscoveredEmailByIndex(discovered, authUser);
    const fallbackHint = authUser === 0 ? String(readValue(KEY.accountHint, '') || '') : '';
    return taskHint || discoveredHint || fallbackHint;
  }

  function resolveGoogleSapisid() {
    const live = isGoogleHost(location.hostname) ? readSapisid() : '';
    const cached = String(readValue(KEY.sapisid, '') || '');
    const sapisid = live || cached;
    const source = live ? 'live' : (cached ? 'cache' : 'none');

    // 页面上的 SAPISID 与缓存不一致说明期间重新登录过：立刻回写，避免非 Google 常驻页继续使用失效值。
    if (live && live !== cached) {
      writeValue(KEY.sapisid, live);
    }

    return { sapisid: sapisid, source: source };
  }

  async function buildSapisidAuthorization(origin, sapisid) {
    const timestamp = Math.floor(Date.now() / 1000);
    const digest = await sha1Hex(timestamp + ' ' + sapisid + ' ' + origin);
    return (
      'SAPISIDHASH ' + timestamp + '_' + digest +
      ' SAPISID1PHASH ' + timestamp + '_' + digest +
      ' SAPISID3PHASH ' + timestamp + '_' + digest
    );
  }

  async function syncGemini(token, port, task, discovered, trigger) {
    const accountId = normalizeAccountId(task && task.accountId);
    const resolved = resolveGoogleAuthUserDetail(task, discovered);
    const authUser = resolved.authUserIndex;
    const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
    const diag =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';authUser=' + authUser +
      ';match=' + resolved.match +
      ';discovered=' + discoveredCount;
    const accountHint = resolveGoogleAccountHint(task, discovered, authUser);

    const url =
      GEMINI_ORIGIN + GEMINI_PATH +
      '?query_signature=' + encodeURIComponent(GEMINI_SIGNATURE) +
      '&variables=' + encodeURIComponent(GEMINI_VARIABLES) +
      '&authuser=' + encodeURIComponent(String(authUser));

    const response = await request({
      url: url,
      // 携带对应账号的 Referer，避免跨站调用被判定为来源不明并被拒绝。
      headers: { Accept: 'application/json', Referer: GEMINI_ORIGIN + '/u/' + authUser + '/usage' },
      timeout: 25000,
    });

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'GeminiWeb',
      statusCode: response.status,
      body: response.responseText,
      accountHint: accountHint || null,
      diag: diag,
    });
  }

  async function syncAntigravity(token, port, task, discovered, trigger) {
    const accountId = normalizeAccountId(task && task.accountId);
    const resolved = resolveGoogleAuthUserDetail(task, discovered);
    const authUser = resolved.authUserIndex;
    const sapisidInfo = resolveGoogleSapisid();
    const sapisid = sapisidInfo.sapisid;
    const sapisidSource = sapisidInfo.source;

    if (!sapisid) {
      return {
        ok: false,
        message: '未缓存 Google 凭据：请先打开一次 antigravity.google.com、gemini.google.com 或 stitch.google.com。',
      };
    }

    let authorization;
    try {
      authorization = await buildSapisidAuthorization(ANTIGRAVITY_ORIGIN, sapisid);
    } catch (error) {
      return { ok: false, message: '当前环境无法计算请求签名：' + describeError(error) + '。' };
    }

    const response = await request({
      method: 'POST',
      url: ANTIGRAVITY_API,
      data: '',
      headers: {
        'Content-Type': 'application/json+protobuf',
        'x-goog-api-key': ANTIGRAVITY_API_KEY,
        'x-user-agent': ANTIGRAVITY_USER_AGENT,
        'x-goog-authuser': String(authUser),
        Origin: ANTIGRAVITY_ORIGIN,
        Authorization: authorization,
      },
      timeout: 25000,
    });

    const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
    const diag =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';authUser=' + authUser +
      ';match=' + resolved.match +
      ';discovered=' + discoveredCount +
      ';sapisid=' + sapisidSource;

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'AntigravityWeb',
      statusCode: response.status,
      body: response.responseText,
      diag: diag,
    });
  }

  function stitchSettingsPath(authUser) {
    return '/u/' + authUser + '/settings';
  }

  function stitchBatchUrl(authUser, bl) {
    const sourcePath = encodeURIComponent(stitchSettingsPath(authUser));
    let url =
      STITCH_ORIGIN + '/u/' + authUser + '/_/Nemo/data/batchexecute' +
      '?rpcids=' + encodeURIComponent(STITCH_RPC_ID) +
      '&source-path=' + sourcePath +
      '&rt=c';

    if (bl) {
      url += '&bl=' + encodeURIComponent(bl);
    }

    return url;
  }

  /**
   * 请求对应 Google 账号的 Stitch 设置页，提取该账号专属 Wiz XSRF 令牌。
   *
   * 无法获取令牌时仅保留用于判定登录失效的短标识，不回传整页 HTML：
   * 设置页正文体积较大且包含页面内嵌数据，不应进入发往 127.0.0.1 的请求体。
   */
  async function fetchStitchAuth(accountId, authUser) {
    const response = await request({
      url: STITCH_ORIGIN + stitchSettingsPath(authUser),
      headers: { Accept: 'text/html,application/xhtml+xml' },
      timeout: 20000,
    });

    const parsed = extractStitchAuth(response.responseText);

    if (response.status === 200 && parsed.token) {
      writeStitchToken(accountId, parsed.token, authUser);
      return { token: parsed.token, bl: parsed.bl, status: response.status, body: '' };
    }

    return {
      token: '',
      bl: '',
      status: response.status,
      body: describeWizSetupFailure(response),
    };
  }

  /**
   * 将无法获取令牌的响应裁剪为可判定短文本：
   * 登录页仅保留一个 HTML 标记（Pawland 据此判定登录失效），其余情况保留响应头部片段。
   */
  function describeWizSetupFailure(response) {
    const body = String(response.responseText || '').trimStart();
    const isLoginPage = body.charAt(0) === '<' || body.indexOf('accounts.google.com') >= 0;

    if (isLoginPage) {
      return STITCH_LOGIN_MARKER;
    }

    return body.length <= STITCH_FAILURE_BODY_LIMIT
      ? body
      : body.substring(0, STITCH_FAILURE_BODY_LIMIT);
  }

  /** 用 Wiz 令牌请求对应账号的 Stitch 额度接口；表单为 f.req + at。 */
  function postStitchBatch(auth, authUser) {
    return request({
      method: 'POST',
      url: stitchBatchUrl(authUser, auth.bl),
      data: 'f.req=' + encodeURIComponent(STITCH_FREQ) + '&at=' + encodeURIComponent(auth.token),
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
        Referer: STITCH_ORIGIN + stitchSettingsPath(authUser),
        Accept: '*/*',
      },
      timeout: 25000,
    });
  }

  /**
   * 只有「令牌可能过期」时才刷新重试：
   * 400 / 401 / 403，或 2xx 但响应里不含目标 RPC。429 与 5xx 属于站点侧问题，直接透传给 Pawland。
   */
  function needsWizBatchRetry(response, rpcId) {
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

  async function syncStitch(token, port, task, discovered, trigger) {
    const accountId = normalizeAccountId(task && task.accountId);
    const resolved = resolveGoogleAuthUserDetail(task, discovered);
    const authUser = resolved.authUserIndex;
    const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
    const diagPrefix =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';authUser=' + authUser +
      ';match=' + resolved.match +
      ';discovered=' + discoveredCount;

    // Stitch 按 accountId 隔离缓存短命 Wiz XSRF 令牌，账号登录顺序变化时自动失效重取。
    const cached = readStitchToken(accountId, authUser);
    const usedCachedToken = Boolean(cached);
    let auth = { token: cached, bl: '', status: 0, body: '' };

    if (!auth.token) {
      auth = await fetchStitchAuth(accountId, authUser);
    }

    if (!auth.token) {
      // 从设置页仍无法获取令牌时上报裁剪后的结果，由 Pawland 返回具体失效原因。
      return pushSnapshot(port, token, {
        accountId: accountId,
        provider: 'StitchWeb',
        statusCode: auth.status,
        body: auth.body,
        diag: diagPrefix + ';token=none',
      });
    }

    // 本次新提取的令牌无需重复刷新：仅在使用缓存令牌失败时重试一次。
    let response = await postStitchBatch(auth, authUser);
    let retried = false;

    if (usedCachedToken && needsWizBatchRetry(response, STITCH_RPC_ID)) {
      retried = true;
      deleteStitchToken(accountId);
      const refreshed = await fetchStitchAuth(accountId, authUser);

      response = refreshed.token
        ? await postStitchBatch(refreshed, authUser)
        : { status: refreshed.status, responseText: refreshed.body };
    }

    const tokenSource = retried ? 'retry' : (usedCachedToken ? 'cache' : 'live');
    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'StitchWeb',
      statusCode: response.status,
      body: response.responseText,
      diag: diagPrefix + ';token=' + tokenSource,
    });
  }

  function flowPagePath(authUser) {
    return '/u/' + authUser + '/';
  }

  function flowBatchUrl(authUser, bl, fsid) {
    const sourcePath = encodeURIComponent(flowPagePath(authUser));
    let url =
      FLOW_ORIGIN + '/u/' + authUser + '/_/AiSandboxAngularFrontend/data/batchexecute' +
      '?rpcids=' + encodeURIComponent(FLOW_RPC_ID) +
      '&source-path=' + sourcePath;

    if (bl) {
      url += '&bl=' + encodeURIComponent(bl);
    }

    if (fsid) {
      url += '&f.sid=' + encodeURIComponent(fsid);
    }

    url += '&hl=zh-CN&rt=c';
    return url;
  }

  async function fetchFlowAuth(accountId, authUser) {
    const response = await request({
      url: FLOW_ORIGIN + flowPagePath(authUser),
      headers: { Accept: 'text/html,application/xhtml+xml' },
      timeout: 20000,
    });

    const parsed = extractFlowAuth(response.responseText);

    if (response.status === 200 && parsed.snlm0e) {
      writeFlowAuth(accountId, parsed.snlm0e, parsed.bl, parsed.fsid, authUser);
      return {
        snlm0e: parsed.snlm0e,
        bl: parsed.bl,
        fsid: parsed.fsid,
        status: response.status,
        body: '',
      };
    }

    return {
      snlm0e: '',
      bl: '',
      fsid: '',
      status: response.status,
      body: describeWizSetupFailure(response),
    };
  }

  function postFlowBatch(auth, authUser) {
    const form = new URLSearchParams({
      'f.req': FLOW_FREQ,
      at: auth.snlm0e,
    }).toString();

    return request({
      method: 'POST',
      url: flowBatchUrl(authUser, auth.bl, auth.fsid),
      data: form,
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
        Origin: FLOW_ORIGIN,
        Referer: FLOW_ORIGIN + flowPagePath(authUser),
        Accept: '*/*',
      },
      timeout: 25000,
    });
  }

  async function syncGoogleFlow(token, port, task, discovered, trigger) {
    const accountId = normalizeAccountId(task && task.accountId);
    const resolved = resolveGoogleAuthUserDetail(task, discovered);
    const authUser = resolved.authUserIndex;
    const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
    const accountHint = resolveGoogleAccountHint(task, discovered, authUser);
    const diagPrefix =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';authUser=' + authUser +
      ';match=' + resolved.match +
      ';discovered=' + discoveredCount;

    const cached = readFlowAuth(accountId, authUser);
    const usedCachedToken = Boolean(cached && cached.snlm0e);
    let auth = usedCachedToken
      ? { snlm0e: cached.snlm0e, bl: cached.bl, fsid: cached.fsid, status: 0, body: '' }
      : await fetchFlowAuth(accountId, authUser);

    if (!auth.snlm0e) {
      return pushSnapshot(port, token, {
        accountId: accountId,
        provider: 'GoogleFlowWeb',
        statusCode: auth.status,
        body: auth.body,
        accountHint: accountHint || null,
        diag: diagPrefix + ';token=none',
      });
    }

    let response = await postFlowBatch(auth, authUser);
    let retried = false;

    if (usedCachedToken && needsWizBatchRetry(response, FLOW_RPC_ID)) {
      retried = true;
      deleteFlowAuth(accountId);
      const refreshed = await fetchFlowAuth(accountId, authUser);

      response = refreshed.snlm0e
        ? await postFlowBatch(refreshed, authUser)
        : { status: refreshed.status, responseText: refreshed.body };
    }

    const tokenSource = retried ? 'retry' : (usedCachedToken ? 'cache' : 'live');
    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'GoogleFlowWeb',
      statusCode: response.status,
      body: response.responseText,
      accountHint: accountHint || null,
      diag: diagPrefix + ';token=' + tokenSource,
    });
  }

  async function ensureAiStudioApiKey(authUser, forceRefresh) {
    if (!forceRefresh) {
      const cached = sanitizeText(readValue(KEY.aistudioApiKey, ''), 64);
      if (AISTUDIO_API_KEY_VALID_PATTERN.test(cached)) {
        return { ok: true, key: cached, source: 'cache', status: 200, body: '' };
      }
    }

    const response = await request({
      url: AISTUDIO_ORIGIN + '/u/' + authUser + '/billing',
      headers: { Accept: 'text/html,application/xhtml+xml' },
      timeout: 20000,
    });

    const extracted = extractAiStudioApiKey(response.responseText);
    if (response.status === 200 && extracted) {
      writeValue(KEY.aistudioApiKey, extracted);
      return { ok: true, key: extracted, source: 'live', status: response.status, body: '' };
    }

    return {
      ok: false,
      key: '',
      source: 'none',
      status: response.status,
      body: describeWizSetupFailure(response),
    };
  }

  async function buildAiStudioHeaders(authUser, sapisid, apiKey) {
    const authorization = await buildSapisidAuthorization(AISTUDIO_ORIGIN, sapisid);
    return {
      Authorization: authorization,
      'Content-Type': 'application/json+protobuf',
      Origin: AISTUDIO_ORIGIN,
      Referer: AISTUDIO_ORIGIN + '/',
      'X-User-Agent': AISTUDIO_USER_AGENT,
      'X-Goog-Api-Key': apiKey,
      'X-Goog-AuthUser': String(authUser),
    };
  }

  function parseAiStudioBillingAccounts(responseText) {
    const cleaned = String(responseText || '').replace(/^\)\]\}'\s*/, '').trim();
    if (!cleaned) {
      return [];
    }

    let root;
    try {
      root = JSON.parse(cleaned);
    } catch (error) {
      return null;
    }

    if (!Array.isArray(root) || !Array.isArray(root[0])) {
      return [];
    }

    const accounts = [];
    const seen = new Set();

    for (let index = 0; index < root[0].length; index += 1) {
      const row = root[0][index];
      if (!Array.isArray(row)) {
        continue;
      }

      const id = normalizeBillingAccountId(row[0]);
      if (!id || seen.has(id)) {
        continue;
      }

      seen.add(id);
      accounts.push({
        id: id,
        name: sanitizeText(row[1], MAX_GOOGLE_DISPLAY_NAME_LENGTH) || '未命名结算账号',
        currency: sanitizeText(row[2], 16) || '',
      });
    }

    return accounts;
  }

  async function listAiStudioBillingAccounts(authUserOrTask, discovered) {
    const authUser = Number.isInteger(authUserOrTask) && authUserOrTask >= 0
      ? authUserOrTask
      : resolveGoogleAuthUser(authUserOrTask, discovered);

    const sapisidInfo = resolveGoogleSapisid();
    if (!sapisidInfo.sapisid) {
      return {
        ok: false,
        status: 0,
        body: '',
        accounts: [],
        sapisidSource: sapisidInfo.source,
        message: '未缓存 Google 凭据：请先打开一次 aistudio.google.com、gemini.google.com 或 antigravity.google.com。',
      };
    }

    let keyInfo = await ensureAiStudioApiKey(authUser, false);
    if (!keyInfo.ok) {
      return {
        ok: false,
        status: keyInfo.status,
        body: keyInfo.body,
        accounts: [],
        sapisidSource: sapisidInfo.source,
        message: keyInfo.status === 401 || keyInfo.status === 403 || keyInfo.body === STITCH_LOGIN_MARKER
          ? 'Gemini API 网页登录已失效，请在浏览器中重新登录 aistudio.google.com 后重试。'
          : '无法提取 Gemini API 前端密钥，请先打开一次 aistudio.google.com 后重试。',
      };
    }

    const postList = async (apiKey) => {
      let headers;
      try {
        headers = await buildAiStudioHeaders(authUser, sapisidInfo.sapisid, apiKey);
      } catch (error) {
        return { errorMessage: '当前环境无法计算请求签名：' + describeError(error) + '。' };
      }

      const response = await request({
        method: 'POST',
        url: AISTUDIO_LIST_BILLING_ACCOUNTS_API,
        data: '[]',
        headers: headers,
        timeout: 20000,
      });
      return { response: response };
    };

    let call = await postList(keyInfo.key);
    if (call.errorMessage) {
      return {
        ok: false,
        status: 0,
        body: '',
        accounts: [],
        sapisidSource: sapisidInfo.source,
        message: call.errorMessage,
      };
    }

    let response = call.response;
    if (keyInfo.source === 'cache' && (response.status === 400 || response.status === 403)) {
      const refreshed = await ensureAiStudioApiKey(authUser, true);
      if (refreshed.ok) {
        keyInfo = refreshed;
        call = await postList(keyInfo.key);
        if (call.response) {
          response = call.response;
        }
      }
    }

    if (response.status === 401 || response.status === 403) {
      return {
        ok: false,
        status: response.status,
        body: response.responseText,
        accounts: [],
        sapisidSource: sapisidInfo.source,
        message: 'Gemini API 网页登录已失效，请在浏览器中重新登录 aistudio.google.com 后重试。',
      };
    }

    if (response.status < 200 || response.status >= 300) {
      return {
        ok: false,
        status: response.status,
        body: response.responseText,
        accounts: [],
        sapisidSource: sapisidInfo.source,
        message: '扫描结算账号失败（HTTP ' + response.status + '）。',
      };
    }

    const accounts = parseAiStudioBillingAccounts(response.responseText);
    if (accounts === null) {
      return {
        ok: false,
        status: response.status,
        body: response.responseText,
        accounts: [],
        sapisidSource: sapisidInfo.source,
        message: '结算账号列表响应无法解析。',
      };
    }

    return {
      ok: true,
      status: response.status,
      body: '',
      accounts: accounts,
      apiKey: keyInfo.key,
      keySource: keyInfo.source,
      sapisidInfo: sapisidInfo,
      sapisidSource: sapisidInfo.source,
      message: '',
    };
  }

  function buildAiStudioCostSduiBody(billingAccountId, now) {
    const year = now.getFullYear();
    const month = now.getMonth() + 1;
    return JSON.stringify([
      'BILLING_OVERVIEW_AI_STUDIO',
      [
        [
          ['customer', [null, null, 'aistudio']],
          ['billingAccountId', [null, null, billingAccountId]],
          ['serviceIds', [null, null, null, null, null, [[[null, null, AISTUDIO_SERVICE_ID]]]]],
          ['startDate', [null, null, null, null, [[['year', [null, year]], ['month', [null, month]], ['day', [null, 1]]]]]],
          [
            'featureFlags',
            [
              null,
              null,
              null,
              null,
              null,
              [
                [
                  [null, null, 'BillingCostOverview_EnableCharting:true'],
                  [null, null, 'BillingCostOverview_AutoflexCalculation:true'],
                ],
              ],
            ],
          ],
          ['chartTitle', [null, null, '结算账号的 Gemini API 费用']],
        ],
      ],
      [null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, ['zh-CN']],
      '14',
      null,
      null,
      null,
      [4, '14'],
    ]);
  }

  /** 将自动匹配到的结算账号仅写入浏览器本地账号清单，绝不上报至桌面端。 */
  function saveLocalBillingBinding(accountId, billingAccountId, billingAccountName) {
    const normalizedId = normalizeAccountId(accountId);
    const cleanBillingId = normalizeBillingAccountId(billingAccountId);
    if (!cleanBillingId) {
      return;
    }

    const cleanBillingName = sanitizeText(billingAccountName, MAX_GOOGLE_DISPLAY_NAME_LENGTH) || null;
    const current = readManagedAccounts();
    let changed = false;

    const updated = current.map((account) => {
      if (account.accountId !== normalizedId || account.family !== 'Google') {
        return account;
      }

      if (account.billingAccountId === cleanBillingId && account.billingAccountName === cleanBillingName) {
        return account;
      }

      changed = true;
      return normalizeManagedAccount(Object.assign({}, account, {
        billingAccountId: cleanBillingId,
        billingAccountName: cleanBillingName,
      })) || account;
    });

    if (changed) {
      consoleState.managedAccounts = writeManagedAccounts(updated);
    }
  }

  const BASIC_HTML_ENTITIES = {
    '&nbsp;': ' ',
    '&#36;': '$',
    '&amp;': '&',
    '&lt;': '<',
    '&gt;': '>',
    '&quot;': '"',
    '&#39;': "'",
  };

  function decodeBasicHtmlEntities(text) {
    return String(text || '').replace(
      /&(?:nbsp|#36|amp|lt|gt|quot|#39);/gi,
      (entity) => BASIC_HTML_ENTITIES[entity.toLowerCase()] || entity
    );
  }

  function cleanPrepayText(value) {
    if (typeof value !== 'string') {
      return '';
    }
    return decodeBasicHtmlEntities(value)
      .replace(/[\u0000-\u001F\u007F]/g, '')
      .replace(/\s+/g, ' ')
      .trim();
  }

  async function fetchAiStudioPrepayBody(authorization, apiKey, authUserIndex, billingAccountId) {
    let portalResponse;
    try {
      portalResponse = await request({
        method: 'POST',
        url: AISTUDIO_PORTAL_PARAMS_API,
        data: JSON.stringify(['billingAccounts/' + billingAccountId, 1]),
        headers: {
          Authorization: authorization,
          'Content-Type': 'application/json+protobuf',
          Origin: AISTUDIO_ORIGIN,
          Referer: AISTUDIO_ORIGIN + '/',
          'X-User-Agent': AISTUDIO_USER_AGENT,
          'X-Goog-Api-Key': apiKey,
          'X-Goog-AuthUser': String(authUserIndex),
        },
        anonymous: false,
        timeout: 20000,
      });
    } catch (error) {
      return null;
    }

    if (!portalResponse || portalResponse.status < 200 || portalResponse.status >= 300) {
      return null;
    }

    const cleaned = String(portalResponse.responseText || '').replace(/^\)\]\}'\s*/, '').trim();
    if (!cleaned) {
      return null;
    }

    let parsed;
    try {
      parsed = JSON.parse(cleaned);
    } catch (error) {
      return null;
    }

    const landingEbp = Array.isArray(parsed) && typeof parsed[0] === 'string' ? parsed[0].trim() : '';
    if (!landingEbp) {
      return null;
    }

    let landingResponse;
    try {
      landingResponse = await request({
        method: 'GET',
        url: `${AISTUDIO_PAYMENTS_ORIGIN}/payments/u/${authUserIndex}/embedded_landing_page?ebp=${encodeURIComponent(landingEbp)}&eo=${encodeURIComponent(AISTUDIO_ORIGIN)}&origin=${encodeURIComponent(AISTUDIO_ORIGIN)}&mm=e&hl=en`,
        headers: { Accept: 'text/html,application/xhtml+xml' },
        anonymous: false,
        timeout: 20000,
      });
    } catch (error) {
      return null;
    }

    if (!landingResponse || landingResponse.status < 200 || landingResponse.status >= 300) {
      return null;
    }

    const landingHtml = String(landingResponse.responseText || '');
    const headlineMatch = landingHtml.match(AISTUDIO_PREPAY_HEADLINE_PATTERN);
    const headline = headlineMatch && headlineMatch[1] ? cleanPrepayText(headlineMatch[1]) : '';

    let summaryEbp = '';
    const hintLinkMatch = landingHtml.match(AISTUDIO_PREPAY_HINT_LINK_PATTERN);
    const tokenMatch = hintLinkMatch ? hintLinkMatch[0].match(AISTUDIO_PREPAY_WIDGET_TOKEN_PATTERN) : null;
    if (tokenMatch && tokenMatch[1]) {
      try {
        const tokenParsed = JSON.parse(decodeBasicHtmlEntities(tokenMatch[1]));
        summaryEbp = Array.isArray(tokenParsed) && typeof tokenParsed[1] === 'string'
          ? tokenParsed[1].trim()
          : '';
      } catch (error) {
        summaryEbp = '';
      }
    }

    const lots = [];
    if (summaryEbp) {
      try {
        const prepayUrl =
          `${AISTUDIO_PAYMENTS_ORIGIN}/gp/w/u/${authUserIndex}/embedded/prepaycredits`
          + `?ebp=${encodeURIComponent(summaryEbp)}`
          + `&origin=${encodeURIComponent(AISTUDIO_ORIGIN)}`
          + `&style=${encodeURIComponent(':nav=PT;tn=ais;m2')}`
          + '&hl=en';
        const prepayResponse = await request({
          method: 'GET',
          url: prepayUrl,
          headers: { Accept: 'text/html,application/xhtml+xml' },
          anonymous: false,
          timeout: 20000,
        });

        if (prepayResponse && prepayResponse.status >= 200 && prepayResponse.status < 300) {
          const prepayHtml = String(prepayResponse.responseText || '');
          const dsMatch = prepayHtml.match(AISTUDIO_PREPAY_DS0_PATTERN);
          if (dsMatch && dsMatch[1]) {
            const data = JSON.parse(dsMatch[1]);
            const rows = Array.isArray(data) && Array.isArray(data[0]) ? data[0] : [];
            for (const row of rows) {
              if (!Array.isArray(row)) {
                continue;
              }
              const amount = cleanPrepayText(row[1]);
              if (!amount) {
                continue;
              }
              lots.push({
                purchased: cleanPrepayText(row[0]),
                amount,
                expires: cleanPrepayText(row[2]),
              });
            }
          }
        }
      } catch (error) {
        // 降级处理：批次明细提取失败时仅保留 headline
      }
    }

    if (lots.length > 0) {
      return JSON.stringify({ headline: headline || null, lots });
    }
    return headline ? JSON.stringify({ headline }) : null;
  }

  async function syncAiStudioBilling(token, port, task, discovered, trigger) {
    const accountId = normalizeAccountId(task && task.accountId);
    const resolved = resolveGoogleAuthUserDetail(task, discovered);
    const authUser = resolved.authUserIndex;
    const discoveredCount = Array.isArray(discovered) ? discovered.length : 0;
    const accountHint = resolveGoogleAccountHint(task, discovered, authUser);

    const sapisidInfo = resolveGoogleSapisid();
    if (!sapisidInfo.sapisid) {
      return {
        ok: false,
        message: '未缓存 Google 凭据：请先打开一次 aistudio.google.com、gemini.google.com 或 antigravity.google.com。',
      };
    }

    let keyInfo = await ensureAiStudioApiKey(authUser, false);
    const diagBase =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';authUser=' + authUser +
      ';match=' + resolved.match +
      ';discovered=' + discoveredCount +
      ';sapisid=' + sapisidInfo.source;

    if (!keyInfo.ok) {
      if (keyInfo.status >= 400 || keyInfo.body === STITCH_LOGIN_MARKER) {
        return pushSnapshot(port, token, {
          accountId: accountId,
          provider: 'AiStudioBillingWeb',
          statusCode: keyInfo.status,
          body: keyInfo.body,
          costBody: null,
          prepayBody: null,
          accountHint: accountHint || null,
          diag: diagBase + ';key=none',
        });
      }

      return {
        ok: false,
        message: '无法提取 Gemini API 前端密钥，请先打开一次 aistudio.google.com 后重试。',
      };
    }

    const storedAccount = readManagedAccounts().find((item) => item.accountId === accountId);
    let billingAccountId = normalizeBillingAccountId(
      (task && task.billingAccountId) || (storedAccount && storedAccount.billingAccountId)
    );

    if (!billingAccountId) {
      const scanResult = await listAiStudioBillingAccounts(authUser, discovered);
      if (!scanResult.ok) {
        if (scanResult.status >= 400) {
          return pushSnapshot(port, token, {
            accountId: accountId,
            provider: 'AiStudioBillingWeb',
            statusCode: scanResult.status,
            body: scanResult.body || '',
            costBody: null,
            prepayBody: null,
            accountHint: accountHint || null,
            diag: diagBase + ';billing=scan-error',
          });
        }

        return { ok: false, message: scanResult.message };
      }

      if (scanResult.accounts.length === 0) {
        return { ok: false, message: '该 Google 账号尚未关联 Gemini API 结算账号。' };
      }

      const first = scanResult.accounts[0];
      billingAccountId = first.id;
      saveLocalBillingBinding(accountId, first.id, first.name);
      if (scanResult.apiKey) {
        keyInfo = { ok: true, key: scanResult.apiKey, source: scanResult.keySource || keyInfo.source };
      }
    }

    const fetchBillingBundle = async (apiKey) => {
      const headers = await buildAiStudioHeaders(authUser, sapisidInfo.sapisid, apiKey);
      const creditsPromise = request({
        method: 'POST',
        url: AISTUDIO_BATCH_GET_CREDITS_API,
        data: JSON.stringify([['billingAccounts/' + billingAccountId]]),
        headers: headers,
        timeout: 25000,
      });
      const costPromise = request({
        method: 'POST',
        url: AISTUDIO_SDUI_API,
        data: buildAiStudioCostSduiBody(billingAccountId, new Date()),
        headers: headers,
        timeout: 20000,
      }).catch(() => null);
      const prepayPromise = fetchAiStudioPrepayBody(
        headers.Authorization,
        apiKey,
        authUser,
        billingAccountId
      ).catch(() => null);

      return Promise.all([creditsPromise, costPromise, prepayPromise]);
    };

    let creditsResponse;
    let costResponse;
    let prepayBody;
    try {
      [creditsResponse, costResponse, prepayBody] = await fetchBillingBundle(keyInfo.key);
    } catch (error) {
      return { ok: false, message: '当前环境无法计算请求签名：' + describeError(error) + '。' };
    }

    if (keyInfo.source === 'cache' && (creditsResponse.status === 400 || creditsResponse.status === 403)) {
      const refreshed = await ensureAiStudioApiKey(authUser, true);
      if (refreshed.ok) {
        keyInfo = refreshed;
        try {
          [creditsResponse, costResponse, prepayBody] = await fetchBillingBundle(keyInfo.key);
        } catch (error) {
          return { ok: false, message: '当前环境无法计算请求签名：' + describeError(error) + '。' };
        }
      }
    }

    const costBody = costResponse && costResponse.status >= 200 && costResponse.status < 300
      ? costResponse.responseText
      : null;

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'AiStudioBillingWeb',
      statusCode: creditsResponse.status,
      body: creditsResponse.responseText,
      costBody: costBody,
      prepayBody: prepayBody || null,
      accountHint: accountHint || null,
      diag: diagBase + ';key=' + keyInfo.source + ';prepay=' + (prepayBody ? '1' : '0'),
    });
  }

  function postWorkBuddy(origin, path, payload) {
    return request({
      method: 'POST',
      url: origin + path,
      data: JSON.stringify(payload),
      headers: {
        'Content-Type': 'application/json',
        'X-Client-Platform': 'web',
        Origin: origin,
        Referer: origin + WORKBUDDY_REFERER_PATH,
      },
      timeout: 25000,
    });
  }

  async function syncWorkBuddy(token, port, accountId, trigger) {
    const isLiveHost = isWorkBuddyHost(location.hostname);
    const cachedHost = String(readValue(KEY.workbuddyHost, '') || '');
    const host = isLiveHost
      ? location.hostname
      : (cachedHost || WORKBUDDY_DEFAULT_HOST);
    const hostSource = isLiveHost ? 'live' : (cachedHost ? 'cache' : 'default');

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
    const diag =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';host=' + hostSource;

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'WorkBuddy',
      statusCode: response.status,
      body: response.responseText,
      freePackagesBody: freePackagesBody,
      paidPackagesBody: paidPackagesBody,
      diag: diag,
    });
  }

  async function syncDeepSeek(token, port, accountId, trigger) {
    const live = location.hostname === DEEPSEEK_HOST ? readDeepSeekToken() : '';
    const cached = String(readValue(KEY.deepseekToken, '') || '');
    const bearer = live || cached;
    const tokenSource = live ? 'live' : (cached ? 'cache' : 'none');

    // 与 Antigravity 一致：页面令牌变更时回写缓存，避免非本站常驻页在重新登录后继续使用旧令牌收到 401。
    if (live && live !== cached) {
      writeValue(KEY.deepseekToken, live);
    }

    if (!bearer) {
      return { ok: false, message: '未缓存登录令牌：请先打开一次 platform.deepseek.com。' };
    }

    const range = buildDeepSeekRange(new Date());
    const query = '?start=' + range.start + '&end=' + range.end + '&tz=' + range.tz;
    const headers = { Authorization: 'Bearer ' + bearer, Accept: 'application/json' };
    const base = 'https://' + DEEPSEEK_HOST;

    const results = await Promise.all(
      [DEEPSEEK_SUMMARY_PATH, DEEPSEEK_AMOUNT_PATH + query, DEEPSEEK_COST_PATH + query].map((path) =>
        request({ url: base + path, headers: headers, timeout: 25000 }).catch(() => null)
      )
    );

    const [summary, amount, cost] = results;

    if (!summary || !amount || !cost) {
      return { ok: false, message: 'DeepSeek 额度接口请求失败，请检查网络后重试。' };
    }

    const statusCode = firstFailureStatus([summary.status, amount.status, cost.status]);
    const diag =
      'client=' + CLIENT_KIND +
      ';trigger=' + normalizeDiagTrigger(trigger) +
      ';token=' + tokenSource;

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'DeepSeekWeb',
      statusCode: statusCode,
      summaryBody: summary.responseText,
      amountBody: amount.responseText,
      costBody: cost.responseText,
      diag: diag,
    });
  }

  /**
   * 与 DeepSeekWebQuotaProvider.BuildRange 同口径：当地零点到次日零点，tz 为与 UTC 的秒差。
   */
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

  /**
   * SAPISIDHASH 的 SHA-1 摘要：算法由 Google 站点协议规定，仅用于本次请求校验。
   */
  async function sha1Hex(text) {
    const subtle = window.crypto && window.crypto.subtle;
    if (!subtle) {
      throw new Error('当前页面不是安全上下文，无法计算请求签名');
    }

    const data = new TextEncoder().encode(text);
    const digest = await subtle.digest('SHA-1', data);

    return Array.from(new Uint8Array(digest))
      .map((byte) => byte.toString(16).padStart(2, '0'))
      .join('');
  }

  /* ---------------------------------------------------------------- 配对页 */

  function isPairPage() {
    return location.hostname === '127.0.0.1' && location.pathname.indexOf('/pair') === 0;
  }

  function setPairState(text, tone) {
    const node = document.querySelector('.state');
    if (!node) {
      return;
    }

    node.textContent = text;
    node.className = tone ? 'state ' + tone : 'state';
  }

  async function runPairing() {
    const code = String(new URLSearchParams(location.search).get('code') || '').trim();
    const port = location.port || String(DEFAULT_PORT);

    if (!code) {
      setPairState('未收到配对码。请返回 Pawland 设置页「模型用量」，点击「一键配对」重新打开本页。', 'bad');
      return;
    }

    setPairState('正在与本机 Pawland 配对…', '');

    let response;
    try {
      response = await request({
        method: 'POST',
        url: bridgeUrl(port, '/v1/bridge/pair'),
        headers: { 'Content-Type': 'application/json' },
        data: JSON.stringify({ code: code, scriptVersion: SCRIPT_VERSION }),
        timeout: 8000,
      });
    } catch (error) {
      setPairState(
        '无法连接本机 Pawland（' + describeError(error) + '）。请确认 Pawland 正在运行，且桥接端口为 ' + port + '。',
        'bad'
      );
      return;
    }

    if (response.status !== 200) {
      setPairState(
        '配对失败（HTTP ' + response.status + '）：配对码可能已过期或已被使用，请返回 Pawland 设置页重新生成。',
        'bad'
      );
      return;
    }

    let payload;
    try {
      payload = JSON.parse(response.responseText);
    } catch (error) {
      setPairState('配对响应无法解析，请返回 Pawland 设置页重试。', 'bad');
      return;
    }

    if (!payload || typeof payload.token !== 'string' || !payload.token) {
      setPairState('配对响应缺少令牌，请返回 Pawland 设置页重试。', 'bad');
      return;
    }

    const pairedPort = Number(payload.port) || Number(port);
    writeValue(KEY.token, payload.token);
    writeValue(KEY.port, pairedPort);

    if (readManagedAccounts().length > 0) {
      void syncManagedAccountsToDesktop(payload.token, pairedPort);
    }

    const version = payload.appVersion ? '，Pawland ' + payload.appVersion : '';
    setPairState(
      '配对成功（脚本 ' + SCRIPT_VERSION + version + '）。现在可以关闭本页，脚本将在后台按计划同步额度。',
      'ok'
    );
  }

  /* ------------------------------------------------------ 设置页：页面骨架 */

  function getSettingsRoot() {
    if (location.hostname !== '127.0.0.1' || location.pathname.indexOf('/settings') !== 0) {
      return null;
    }

    return document.getElementById('pawland-settings-root');
  }

  function isSettingsPage() {
    const root = getSettingsRoot();
    return Boolean(root && consoleState.mounted && root.dataset.pawlandOwner !== 'extension');
  }

  let accountsRequestSeq = 0;
  let scanRequestSeq = 0;
  let billingScanRequestSeq = 0;

  const consoleState = {
    mounted: false,
    port: DEFAULT_PORT,
    paired: false,
    bridgeOk: false,
    bridgeTone: '',
    bridgeText: '尚未连接',
    accounts: [],
    managedAccounts: [],
    discoveredGoogleAccounts: null,
    lastSilentDiscoverAt: 0,
    silentDiscoverInFlight: false,
    updateIntervalMinutes: null,
    lastAccountsError: '',
    editingAccountId: '',
    confirmDeleteId: '',
    busy: false,
    addForm: createBlankAddFormState(),
    editForm: null,
    els: {},
  };

  function createBlankAddFormState() {
    return {
      family: 'Google',
      email: '',
      order: '1',
      label: '',
      displayName: '',
      avatarUrl: '',
      selectedEmail: '',
      providers: {
        GeminiWeb: false,
        AntigravityWeb: false,
        StitchWeb: false,
        GoogleFlowWeb: false,
        AiStudioBillingWeb: false,
      },
      billingAccountId: '',
      billingAccountName: '',
      billingAccounts: null,
      billingScanning: false,
      billingScanHint: '',
      billingScanTone: '',
      candidates: null,
      scanning: false,
      scanHint: '',
      scanTone: '',
    };
  }

  function create(tag, className, text) {
    const node = document.createElement(tag);
    if (className) {
      node.className = className;
    }

    if (text !== undefined && text !== null) {
      node.textContent = String(text);
    }

    return node;
  }

  function button(label, className) {
    const node = document.createElement('button');
    node.type = 'button';
    node.className = className || 'pw-btn';
    node.textContent = label;
    return node;
  }

  function externalLink(label, url, className) {
    const link = document.createElement('a');
    link.href = url;
    link.target = '_blank';
    link.rel = 'noreferrer noopener';
    link.className = className || 'pw-link';
    link.textContent = label;
    return link;
  }

  function familyLabel(family) {
    return FAMILY_LABELS[family] || String(family || '未知类型');
  }

  function familyBadgeLabel(family) {
    return FAMILY_BADGE_LABELS[family] || familyLabel(family);
  }

  function providerLabel(name) {
    return PROVIDER_LABELS[name] || String(name || '未知来源');
  }

  function formatManagedAccountTitle(account) {
    const base = familyLabel(account && account.family);
    const label = account && typeof account.label === 'string' ? account.label.trim() : '';
    return label ? base + ' · ' + label : base;
  }

  function formatEntryTitle(account, provider) {
    const base = providerLabel(provider);
    const label = account && typeof account.label === 'string' ? account.label.trim() : '';
    return label ? base + ' · ' + label : base;
  }

  function buildManualTask(account, provider) {
    return {
      provider: String(provider || ''),
      accountId: normalizeAccountId(account && account.accountId),
      accountHint: account && typeof account.accountHint === 'string' ? account.accountHint : null,
      authUser: account && Number.isInteger(account.authUser) ? account.authUser : null,
      billingAccountId: account && typeof account.billingAccountId === 'string' ? account.billingAccountId : null,
      label: account && typeof account.label === 'string' ? account.label : '',
    };
  }

  function formatMoment(value) {
    if (!value) {
      return '尚未同步';
    }

    const date = new Date(value);
    if (Number.isNaN(date.getTime())) {
      return '尚未同步';
    }

    return date.toLocaleString();
  }

  function injectConsoleStyle() {
    if (document.getElementById('pawland-console-style')) {
      return;
    }

    const style = document.createElement('style');
    style.id = 'pawland-console-style';
    style.textContent = `
:root{color-scheme:dark light;--pw-bg:#101014;--pw-card:#1b1b21;--pw-line:#2c2c35;--pw-text:#f3f3f7;--pw-muted:#b9b9c6;--pw-faint:#8f8f9e;--pw-accent:#7cb8ff;--pw-ok:#7ddc9a;--pw-bad:#ffb4a8;--pw-warn:#ffd479;--pw-input:#111116;--pw-accent-text:#0b1420;}
@media (prefers-color-scheme:light){:root{--pw-bg:#f4f4f7;--pw-card:#ffffff;--pw-line:#e2e2e8;--pw-text:#1b1b21;--pw-muted:#4d4d59;--pw-faint:#71717f;--pw-accent:#0a63c9;--pw-ok:#177a43;--pw-bad:#b3261e;--pw-warn:#8a5a00;--pw-input:#f5f5f8;--pw-accent-text:#ffffff;}}
*{box-sizing:border-box;}
body{margin:0;padding:40px 20px;min-height:100vh;background:var(--pw-bg);color:var(--pw-text);font-family:"Segoe UI Variable Text","Segoe UI","Microsoft YaHei UI",sans-serif;display:flex;justify-content:center;align-items:flex-start;}
.pw-root{width:100%;max-width:780px;display:flex;flex-direction:column;gap:16px;padding:0;background:transparent;border:none;border-radius:0;}
.pw-header{padding:0 4px;}
.pw-title{margin:0;font-size:24px;font-weight:600;}
.pw-card{padding:20px 22px;background:var(--pw-card);border:1px solid var(--pw-line);border-radius:14px;}
.pw-h2{margin:0 0 12px;font-size:15px;font-weight:600;}
.pw-desc{margin:0 0 12px;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-section-head{display:flex;justify-content:space-between;align-items:flex-start;gap:12px;flex-wrap:wrap;}
.pw-actions{display:flex;gap:8px;flex-wrap:wrap;align-items:center;}
.pw-row{display:flex;justify-content:space-between;align-items:center;gap:16px;padding:9px 0;border-bottom:1px solid var(--pw-line);}
.pw-row:last-child{border-bottom:none;}
.pw-row-label{font-size:13px;color:var(--pw-muted);}
.pw-row-value{display:flex;align-items:center;gap:8px;font-size:13px;text-align:right;}
.pw-field{padding:14px 0;border-bottom:1px solid var(--pw-line);}
.pw-field:last-child{border-bottom:none;}
.pw-field-label{margin:0 0 4px;font-size:13px;font-weight:600;}
.pw-subhead{margin:16px 0 8px;font-size:13px;font-weight:600;}
.pw-field-desc{margin:0 0 10px;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-controls{display:flex;flex-wrap:wrap;gap:8px;align-items:center;}
.pw-input{width:130px;padding:7px 10px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-input);color:var(--pw-text);font-size:13px;font-family:inherit;}
.pw-input-wide{width:240px;max-width:100%;}
.pw-input-sm{width:86px;}
.pw-input:focus{outline:2px solid var(--pw-accent);outline-offset:1px;}
.pw-toggle{display:inline-flex;align-items:center;gap:8px;font-size:13px;color:var(--pw-text);cursor:pointer;user-select:none;}
.pw-toggle input{width:16px;height:16px;margin:0;accent-color:var(--pw-accent);cursor:pointer;}
.pw-btn{padding:7px 14px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-input);color:var(--pw-text);font-size:13px;font-family:inherit;cursor:pointer;}
.pw-btn:hover:not(:disabled){border-color:var(--pw-accent);}
.pw-btn:disabled{opacity:.45;cursor:default;}
.pw-btn-sm{padding:4px 10px;font-size:12px;}
.pw-btn-primary{border-color:var(--pw-accent);background:var(--pw-accent);color:var(--pw-accent-text);font-weight:600;}
.pw-btn-danger{border-color:var(--pw-bad);color:var(--pw-bad);}
.pw-hint{margin:8px 0 0;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-hint:empty{display:none;}
.pw-hint-bad{color:var(--pw-bad);}
.pw-hint-ok{color:var(--pw-ok);}
.pw-hint-warn{color:var(--pw-warn);}
.pw-toast-container{position:fixed;top:20px;right:20px;z-index:9999;pointer-events:none;display:flex;flex-direction:column;align-items:flex-end;gap:8px;max-width:min(360px,calc(100vw - 40px));}
.pw-toast{pointer-events:auto;max-width:100%;padding:10px 14px;border-radius:10px;border:1px solid var(--pw-line);background:var(--pw-card);color:var(--pw-text);font-size:12px;line-height:1.6;box-shadow:0 8px 24px rgba(0,0,0,.22);cursor:pointer;word-break:break-word;opacity:0;transform:translateY(-8px);transition:opacity .2s ease,transform .2s ease;}
.pw-toast-show{opacity:1;transform:translateY(0);}
.pw-toast-hide{opacity:0;transform:translateY(-6px);}
.pw-toast-ok{border-color:var(--pw-ok);color:var(--pw-ok);}
.pw-toast-warn{border-color:var(--pw-warn);color:var(--pw-warn);}
.pw-toast-bad{border-color:var(--pw-bad);color:var(--pw-bad);}
.pw-badge{display:inline-block;padding:2px 9px;border-radius:999px;border:1px solid var(--pw-line);font-size:11px;color:var(--pw-muted);}
.pw-badge-ok{border-color:var(--pw-ok);color:var(--pw-ok);}
.pw-badge-bad{border-color:var(--pw-bad);color:var(--pw-bad);}
.pw-badge-warn{border-color:var(--pw-warn);color:var(--pw-warn);}
.pw-subcard{margin-top:4px;margin-bottom:16px;padding:14px 16px;border:1px solid var(--pw-line);border-radius:10px;background:var(--pw-input);}
.pw-seg{display:flex;flex-wrap:wrap;gap:6px;margin:8px 0 12px;}
.pw-seg-btn{padding:6px 12px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-card);color:var(--pw-muted);font-size:12px;font-family:inherit;cursor:pointer;}
.pw-seg-btn-active{border-color:var(--pw-accent);background:var(--pw-accent);color:var(--pw-accent-text);font-weight:600;}
.pw-form-stack{display:flex;flex-direction:column;gap:10px;}
.pw-form-row{display:flex;flex-wrap:wrap;gap:10px;align-items:center;}
.pw-form-label{font-size:12px;color:var(--pw-muted);min-width:78px;}
.pw-check-list{display:flex;flex-wrap:wrap;gap:12px;align-items:center;}
.pw-check-item{display:inline-flex;align-items:center;gap:6px;font-size:13px;}
.pw-link{color:var(--pw-accent);text-decoration:none;font-size:12px;}
.pw-link:hover{text-decoration:underline;}
.pw-candidates{display:flex;flex-direction:column;gap:6px;margin-top:6px;}
.pw-candidate{display:flex;align-items:center;gap:10px;width:100%;padding:8px 10px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-card);color:var(--pw-text);text-align:left;cursor:pointer;font-family:inherit;font-size:12px;}
.pw-candidate:hover{border-color:var(--pw-accent);}
.pw-candidate-active{border-color:var(--pw-accent);}
.pw-candidate-meta{display:flex;flex-direction:column;gap:2px;flex:1 1 auto;min-width:0;}
.pw-candidate-title{font-weight:600;word-break:break-word;}
.pw-candidate-sub{color:var(--pw-faint);word-break:break-word;}
.pw-avatar{width:28px;height:28px;border-radius:50%;object-fit:cover;flex:0 0 28px;border:1px solid var(--pw-line);}
.pw-accounts{display:flex;flex-direction:column;gap:10px;margin-top:12px;}
.pw-account{padding:14px 16px;border:1px solid var(--pw-line);border-radius:10px;background:var(--pw-input);}
.pw-account-top{display:flex;justify-content:space-between;align-items:flex-start;gap:12px;flex-wrap:wrap;}
.pw-account-head{display:flex;align-items:flex-start;gap:12px;min-width:0;flex:1 1 240px;}
.pw-account-head .pw-avatar{width:36px;height:36px;flex-basis:36px;margin-top:2px;}
.pw-account-info{display:flex;flex-direction:column;gap:4px;min-width:0;flex:1 1 auto;}
.pw-account-title-row{display:flex;align-items:center;gap:8px;flex-wrap:wrap;}
.pw-account-name{margin:0;font-size:14px;font-weight:600;line-height:1.4;word-break:break-word;}
.pw-account-subtitle{margin:0;font-size:12px;line-height:1.5;color:var(--pw-muted);word-break:break-word;}
.pw-plan-badge{display:inline-flex;align-items:center;padding:2px 8px;border-radius:999px;font-size:11px;font-weight:600;line-height:1.4;}
.pw-plan-ultra{border:1px solid rgba(255,255,255,.18);background:linear-gradient(135deg,#4f6ef7 0%,#8b5cf6 100%);color:#ffffff;}
.pw-plan-pro{border:1px solid rgba(139,146,255,.38);background:rgba(124,140,255,.16);color:#b7c4ff;}
.pw-plan-neutral{border:1px solid var(--pw-line);background:var(--pw-card);color:var(--pw-muted);}
@media (prefers-color-scheme:light){.pw-plan-pro{border-color:rgba(99,102,241,.32);background:rgba(79,110,247,.12);color:#4338ca;}}
.pw-account-meta{margin:5px 0 0;font-size:12px;line-height:1.7;color:var(--pw-faint);}
.pw-tags{display:flex;gap:6px;flex-wrap:wrap;margin-top:2px;}
.pw-provider-list{display:flex;flex-direction:column;gap:8px;margin-top:10px;padding-top:10px;border-top:1px solid var(--pw-line);}
.pw-provider-row{padding:9px 11px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-card);}
.pw-provider-head{display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;}
.pw-provider-title{display:flex;align-items:center;gap:6px;flex-wrap:wrap;font-size:13px;font-weight:600;}
.pw-edit-box{margin-top:10px;padding:12px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-card);}
.pw-confirm-bar{margin-top:10px;padding:10px 12px;border:1px solid var(--pw-bad);border-radius:8px;background:var(--pw-card);display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;font-size:12px;}
.pw-list{margin:10px 0 0;padding-left:18px;font-size:12px;line-height:1.9;color:var(--pw-muted);}
.pw-li-code{font-family:"Cascadia Mono",Consolas,monospace;color:var(--pw-text);}
.pw-logs{display:flex;flex-direction:column;gap:2px;margin-top:12px;}
.pw-log{display:flex;gap:10px;align-items:baseline;padding:7px 0;border-bottom:1px solid var(--pw-line);font-size:12px;color:var(--pw-muted);}
.pw-log:last-child{border-bottom:none;}
.pw-log-time{flex:0 0 74px;color:var(--pw-faint);font-family:"Cascadia Mono",Consolas,monospace;}
.pw-log-ok{flex:0 0 34px;color:var(--pw-ok);}
.pw-log-bad{flex:0 0 34px;color:var(--pw-bad);}
.pw-log-text{flex:1 1 auto;line-height:1.7;word-break:break-word;}
.pw-empty{margin:12px 0 0;font-size:12px;line-height:1.8;color:var(--pw-faint);}
`;

    document.head.appendChild(style);
  }

  /* ------------------------------------------------------ 设置页：分区配置 */

  function statusRow(label, valueNode) {
    const row = create('div', 'pw-row');
    row.appendChild(create('span', 'pw-row-label', label));

    const value = create('div', 'pw-row-value');
    value.appendChild(valueNode);
    row.appendChild(value);
    return row;
  }

  function hintNode(text) {
    return create('p', 'pw-hint', text);
  }

  const toastTimers = new WeakMap();

  function replaceContainerChildren(container, fragment) {
    if (!container) {
      return;
    }

    const savedScrollX = window.scrollX;
    const savedScrollY = window.scrollY;
    container.replaceChildren(fragment);
    if (window.scrollX !== savedScrollX || window.scrollY !== savedScrollY) {
      window.scrollTo(savedScrollX, savedScrollY);
    }
  }

  function ensureToastContainer() {
    if (consoleState.els.toastContainer && consoleState.els.toastContainer.isConnected) {
      return consoleState.els.toastContainer;
    }

    let container = document.getElementById('pawland-toast-container');
    if (!container) {
      container = create('div', 'pw-toast-container');
      container.id = 'pawland-toast-container';
      document.body.appendChild(container);
    }
    consoleState.els.toastContainer = container;
    return container;
  }

  function dismissToast(toast) {
    if (!toast || !toast.isConnected || toast.dataset.toastLeaving === '1') {
      return;
    }

    toast.dataset.toastLeaving = '1';
    const timer = toastTimers.get(toast);
    if (timer !== undefined) {
      window.clearTimeout(timer);
      toastTimers.delete(toast);
    }

    toast.classList.remove('pw-toast-show');
    toast.classList.add('pw-toast-hide');
    window.setTimeout(() => {
      if (toast.isConnected) {
        toast.remove();
      }
    }, TOAST_FADE_MS);
  }

  function scheduleToastDismiss(toast) {
    const prevTimer = toastTimers.get(toast);
    if (prevTimer !== undefined) {
      window.clearTimeout(prevTimer);
    }

    const timer = window.setTimeout(() => {
      dismissToast(toast);
    }, TOAST_DURATION_MS);
    toastTimers.set(toast, timer);
  }

  function resolveToastClass(tone) {
    return 'pw-toast'
      + (tone === 'ok'
        ? ' pw-toast-ok'
        : tone === 'warn'
          ? ' pw-toast-warn'
          : tone === 'bad'
            ? ' pw-toast-bad'
            : '');
  }

  function showToast(message, tone, options) {
    const text = String(message || '').trim();
    if (!text || !isSettingsPage()) {
      return;
    }

    const container = ensureToastContainer();
    const key = options && typeof options.key === 'string' ? options.key : '';

    if (key) {
      const existing = Array.from(container.children).find(
        (node) => node.dataset && node.dataset.toastKey === key && node.dataset.toastLeaving !== '1'
      );
      if (existing) {
        existing.className = resolveToastClass(tone) + ' pw-toast-show';
        existing.setAttribute('role', tone === 'bad' ? 'alert' : 'status');
        existing.textContent = text;
        scheduleToastDismiss(existing);
        return;
      }
    }

    while (container.children.length >= TOAST_MAX_VISIBLE && container.firstElementChild) {
      container.firstElementChild.remove();
    }

    const toast = create('div', resolveToastClass(tone), text);
    toast.setAttribute('role', tone === 'bad' ? 'alert' : 'status');
    toast.title = '点击关闭';
    if (key) {
      toast.dataset.toastKey = key;
    }
    toast.addEventListener('click', () => {
      dismissToast(toast);
    });

    container.appendChild(toast);
    void toast.offsetWidth;
    toast.classList.add('pw-toast-show');
    scheduleToastDismiss(toast);
  }

  function setHint(node, text, tone) {
    if (!node) {
      return;
    }

    node.textContent = text;
    node.className = 'pw-hint' + (tone === 'bad' ? ' pw-hint-bad' : tone === 'ok' ? ' pw-hint-ok' : tone === 'warn' ? ' pw-hint-warn' : '');
  }

  function fieldBlock(label, description, controls) {
    const field = create('div', 'pw-field');
    field.appendChild(create('p', 'pw-field-label', label));

    if (description) {
      field.appendChild(create('p', 'pw-field-desc', description));
    }

    const row = create('div', 'pw-controls');
    controls.forEach((control) => row.appendChild(control));
    field.appendChild(row);
    return field;
  }

  function numberInput(value, min, max, step) {
    const input = document.createElement('input');
    input.type = 'number';
    input.className = 'pw-input';
    input.min = String(min);
    input.max = String(max);
    input.step = String(step || 1);
    input.value = String(value);
    return input;
  }

  function textInput(value, placeholder, maxLength, className) {
    const input = document.createElement('input');
    input.type = 'text';
    input.className = className || 'pw-input pw-input-wide';
    input.value = String(value || '');
    if (placeholder) {
      input.placeholder = placeholder;
    }
    if (maxLength) {
      input.maxLength = maxLength;
    }
    return input;
  }

  function createAvatarNode(avatarUrl) {
    const safeUrl = sanitizeAvatarUrl(avatarUrl);
    if (!safeUrl) {
      return null;
    }

    const img = document.createElement('img');
    img.className = 'pw-avatar';
    img.src = safeUrl;
    img.alt = '';
    img.referrerPolicy = 'no-referrer';
    img.addEventListener('error', () => {
      img.remove();
    });
    return img;
  }

  function buildConnectionSection() {
    const section = create('section', 'pw-card');
    section.appendChild(create('h2', 'pw-h2', '连接与基础设置'));

    const body = create('div');
    consoleState.els.pairStatus = create('span', 'pw-badge', '未配对');
    consoleState.els.bridgeStatus = create('span', 'pw-badge', '尚未连接');
    consoleState.els.intervalValue = create('span', '', '—');

    body.appendChild(statusRow('配对状态', consoleState.els.pairStatus));
    body.appendChild(statusRow('脚本版本', create('span', '', SCRIPT_VERSION)));
    body.appendChild(statusRow('桥接连接', consoleState.els.bridgeStatus));
    body.appendChild(statusRow('Pawland 更新间隔', consoleState.els.intervalValue));
    section.appendChild(body);

    const settingsPollToggle = create('label', 'pw-toggle');
    const settingsPollCheckbox = document.createElement('input');
    settingsPollCheckbox.type = 'checkbox';
    settingsPollCheckbox.checked = isSettingsPollEnabled();
    settingsPollToggle.appendChild(settingsPollCheckbox);
    settingsPollToggle.appendChild(create('span', '', '允许本设置页参与后台定时轮询'));

    const settingsPollHint = hintNode(
      settingsPollCheckbox.checked
        ? '已开启：本设置页将按轮询间隔在后台参与同步'
        : '已关闭：本设置页仅用于账号管理与手动同步'
    );
    if (settingsPollCheckbox.checked) {
      settingsPollHint.className = 'pw-hint pw-hint-ok';
    }

    settingsPollCheckbox.addEventListener('change', () => {
      const enabled = settingsPollCheckbox.checked;
      writeValue(KEY.settingsPoll, enabled);

      if (enabled) {
        if (currentToken()) {
          startPolling();
        }
        setHint(settingsPollHint, '已开启：本设置页将按轮询间隔在后台参与同步', 'ok');
        showToast('已开启本设置页后台定时轮询。', 'ok', { key: 'settings-poll' });
      } else {
        stopPolling();
        setHint(settingsPollHint, '已关闭：本设置页仅用于账号管理与手动同步');
        showToast('已关闭本设置页后台定时轮询。', '', { key: 'settings-poll' });
      }
    });

    const settingsPollField = fieldBlock(
      '本设置页后台常驻',
      '开启后，直接固定本设置页即可作为低内存的后台常驻同步页持续更新，无需在用户匹配中添加其他网址。',
      [settingsPollToggle]);
    settingsPollField.appendChild(settingsPollHint);
    section.appendChild(settingsPollField);

    const pollInput = numberInput(currentPollSeconds(), POLL_MIN_SECONDS, POLL_MAX_SECONDS, 5);
    const pollSave = button('保存', 'pw-btn pw-btn-primary');
    pollSave.addEventListener('click', () => {
      void savePollSeconds(pollInput);
    });

    const pollField = fieldBlock(
      '脚本轮询间隔（秒）',
      '脚本向本机 Pawland 查询同步计划的间隔，也是点击「立即刷新」后的最长等待时长。',
      [pollInput, pollSave]);
    const pollHint = hintNode('可调范围 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 秒，默认 ' + POLL_FALLBACK_SECONDS + ' 秒');
    pollField.appendChild(pollHint);
    section.appendChild(pollField);

    const portInput = numberInput(consoleState.port, PORT_MIN, PORT_MAX, 1);
    const portSave = button('保存', 'pw-btn pw-btn-primary');
    portSave.addEventListener('click', () => {
      savePort(portInput);
    });

    const portField = fieldBlock(
      '本地桥接端口',
      '需与 Pawland 设置页「模型用量」中的本地桥接端口保持一致，默认 ' + DEFAULT_PORT + '。',
      [portInput, portSave]);
    const portHint = hintNode('');
    portField.appendChild(portHint);
    section.appendChild(portField);
    consoleState.els.portHint = portHint;

    // 页面端口来自地址栏，脚本已保存端口可能仍为旧值，需提示用户点击保存以完成切换。
    if (consoleState.port !== currentPort()) {
      setHint(
        portHint,
        '脚本当前保存的端口为 ' + currentPort() + '，与本页不一致；点击「保存」后切换至当前端口。',
        'warn');
    }

    const clear = button('清空无效凭据与缓存', 'pw-btn');
    clear.addEventListener('click', () => {
      void clearStaleCredentials();
    });
    consoleState.els.clearButton = clear;
    const clearField = fieldBlock(
      '清空无效凭据与缓存',
      '清除已移除账号残留的本地凭据缓存，不影响配对状态与当前已配置账号。',
      [clear]);
    clearField.appendChild(hintNode(
      '如需解除与 Pawland 的配对，请在 Pawland 设置页「模型用量」中点击「取消配对」。'));
    section.appendChild(clearField);

    return section;
  }

  function buildAccountsSection() {
    const section = create('section', 'pw-card');
    section.appendChild(create('h2', 'pw-h2', '浏览器账号管理'));

    consoleState.els.addFormBox = create('div', 'pw-subcard');
    section.appendChild(consoleState.els.addFormBox);

    const listHead = create('div', 'pw-section-head');
    listHead.appendChild(create('p', 'pw-subhead', '已配置账号'));

    const actions = create('div', 'pw-actions');
    const syncAll = button('全部立即同步', 'pw-btn');
    syncAll.addEventListener('click', () => {
      void syncAllAccounts(syncAll);
    });
    const reload = button('刷新状态', 'pw-btn');
    reload.addEventListener('click', () => {
      void (async () => {
        await refreshAccounts();
        if (!consoleState.paired) {
          showToast('尚未与 Pawland 配对，仅显示本地账号配置。', 'warn', { key: 'reload-status' });
        } else if (consoleState.bridgeOk) {
          showToast('已刷新账号状态。', 'ok', { key: 'reload-status' });
        } else if (consoleState.lastAccountsError) {
          showToast(consoleState.lastAccountsError, 'bad', { key: 'reload-status' });
        }
      })();
    });
    actions.appendChild(syncAll);
    actions.appendChild(reload);
    listHead.appendChild(actions);
    section.appendChild(listHead);

    consoleState.els.accountList = create('div', 'pw-accounts');
    section.appendChild(consoleState.els.accountList);

    consoleState.els.syncAll = syncAll;
    consoleState.els.reload = reload;
    return section;
  }

  function buildResidentSection() {
    const section = create('section', 'pw-card');
    section.appendChild(create('h2', 'pw-h2', '常驻网页后台同步'));

    section.appendChild(create(
      'p',
      'pw-desc',
      '后台标签页支持持续定时同步；开启上方「允许本设置页参与后台定时轮询」后，直接固定本设置页即可持续更新。' +
      '如需 0 标签页后台常驻，也可改用 Pawland 浏览器同步扩展（两者同时启用时由扩展优先接管本页）。'));

    section.appendChild(create('p', 'pw-subhead', '已配置的常驻网页'));

    const matches = readUserMatches();
    if (!matches || matches.length === 0) {
      section.appendChild(hintNode('尚未添加常驻网页'));
    } else {
      const list = create('ul', 'pw-list');
      matches.forEach((entry) => list.appendChild(create('li', 'pw-li-code', entry)));
      section.appendChild(list);
    }

    section.appendChild(create('p', 'pw-subhead', '添加常驻网页'));
    section.appendChild(hintNode(
      '点击浏览器右上角篡改猴图标，展开「Pawland 额度同步桥接」右侧箭头并点击「编辑」，切换至脚本编辑器顶部的「设置」页签，' +
      '在「包括/排除 → 用户匹配」中添加常用网址并保存（脚本更新不会覆盖此列表）。'));

    return section;
  }

  function buildLogSection() {
    const section = create('section', 'pw-card');

    const head = create('div', 'pw-section-head');
    head.appendChild(create('h2', 'pw-h2', '最近同步日志'));

    const actions = create('div', 'pw-actions');
    const clear = button('清空日志', 'pw-btn');
    clear.addEventListener('click', () => {
      clearLogs();
      renderLogs();
      showToast('已清空同步日志。', 'ok', { key: 'clear-logs' });
    });
    actions.appendChild(clear);
    head.appendChild(actions);
    section.appendChild(head);

    section.appendChild(create(
      'p',
      'pw-desc',
      '保留最近 ' + LOG_LIMIT + ' 条，显示最近 ' + LOG_VIEW_LIMIT + ' 条。'));

    consoleState.els.logList = create('div', 'pw-logs');
    section.appendChild(consoleState.els.logList);

    return section;
  }

  /* ------------------------------------------------------ 设置页：表单与列表 */

  function buildGoogleCandidateList(formState, onSelect) {
    const container = create('div', 'pw-candidates');
    if (!Array.isArray(formState.candidates) || formState.candidates.length === 0) {
      return container;
    }

    const existingEmails = new Set(
      consoleState.managedAccounts
        .filter((item) => item.family === 'Google' && item.accountHint)
        .map((item) => String(item.accountHint).trim().toLowerCase())
    );

    formState.candidates.forEach((candidate) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      const candidateEmail = String(candidate.email || '').trim();
      const isSelected = candidateEmail && formState.email.trim().toLowerCase() === candidateEmail.toLowerCase();
      btn.className = 'pw-candidate' + (isSelected ? ' pw-candidate-active' : '');

      const avatar = createAvatarNode(candidate.avatarUrl);
      if (avatar) {
        btn.appendChild(avatar);
      }

      const meta = create('div', 'pw-candidate-meta');
      const titleText = candidate.displayName
        ? candidate.displayName + (candidateEmail ? ' · ' + candidateEmail : '')
        : (candidateEmail || 'Google 账号');
      meta.appendChild(create('span', 'pw-candidate-title', titleText));
      meta.appendChild(create('span', 'pw-candidate-sub', '登录顺序 ' + (candidate.authUserIndex + 1)));
      btn.appendChild(meta);

      if (candidateEmail && existingEmails.has(candidateEmail.toLowerCase())) {
        btn.appendChild(create('span', 'pw-badge', '已添加'));
      }

      btn.addEventListener('click', () => {
        onSelect(candidate);
      });

      container.appendChild(btn);
    });

    return container;
  }

  async function scanGoogleCandidates(formState, rerenderFn) {
    if (formState.scanning) {
      return;
    }

    const seq = ++scanRequestSeq;
    formState.scanning = true;
    formState.scanHint = '正在扫描当前浏览器已登录的 Google 账号…';
    formState.scanTone = '';
    rerenderFn();

    const discovered = await discoverGoogleAccounts();
    if (seq !== scanRequestSeq) {
      return;
    }

    formState.scanning = false;
    if (discovered === null) {
      formState.candidates = null;
      formState.scanHint = '未能读取浏览器 Google 登录列表，请手动填写邮箱与登录顺序。';
      formState.scanTone = 'warn';
      rerenderFn();
      return;
    }

    consoleState.discoveredGoogleAccounts = discovered;
    formState.candidates = discovered;
    if (enrichGoogleAccountsFromCache() && !consoleState.editingAccountId) {
      renderAccounts();
    }

    if (discovered.length === 0) {
      formState.scanHint = '当前浏览器尚未登录 Google 账号，请先登录后重试或手动填写。';
      formState.scanTone = 'warn';
    } else {
      formState.scanHint = '已扫描到 ' + discovered.length + ' 个 Google 账号，点击下方候选可自动填入邮箱与登录顺序。';
      formState.scanTone = 'ok';
    }

    rerenderFn();
  }

  async function scanBillingAccounts(formState, rerenderFn) {
    if (formState.billingScanning) {
      return;
    }

    const seq = ++billingScanRequestSeq;
    formState.billingScanning = true;
    formState.billingScanHint = '正在扫描该 Google 账号下的 Gemini API 结算账号…';
    formState.billingScanTone = '';
    rerenderFn();

    const orderNum = Number(String(formState.order || '').trim());
    const fallbackAuthUser = Number.isInteger(orderNum) && orderNum >= AUTH_ORDER_MIN && orderNum <= AUTH_ORDER_MAX
      ? orderNum - 1
      : 0;
    const email = sanitizeText(formState.email, MAX_GOOGLE_EMAIL_LENGTH);
    let discovered = Array.isArray(consoleState.discoveredGoogleAccounts)
      ? consoleState.discoveredGoogleAccounts
      : null;

    if (email && !discovered) {
      discovered = await discoverGoogleAccounts();
      if (seq !== billingScanRequestSeq) {
        return;
      }
      if (Array.isArray(discovered)) {
        consoleState.discoveredGoogleAccounts = discovered;
      }
    }

    const targetAuthUser = resolveGoogleAuthUser(
      { accountHint: email || null, authUser: fallbackAuthUser },
      discovered || []
    );

    let result;
    try {
      result = await listAiStudioBillingAccounts(targetAuthUser, discovered || []);
    } catch (error) {
      result = { ok: false, accounts: [], message: '扫描结算账号失败：' + describeError(error) + '。' };
    }

    if (seq !== billingScanRequestSeq) {
      return;
    }

    formState.billingScanning = false;
    if (!result.ok) {
      formState.billingAccounts = null;
      formState.billingScanHint = result.message || '扫描结算账号失败。';
      formState.billingScanTone = 'bad';
      rerenderFn();
      return;
    }

    formState.billingAccounts = result.accounts;
    if (result.accounts.length === 0) {
      formState.billingScanHint = '未扫描到关联的 Gemini API 结算账号，请确认该账号已在 AI Studio 开通结算。';
      formState.billingScanTone = 'warn';
      rerenderFn();
      return;
    }

    const currentId = normalizeBillingAccountId(formState.billingAccountId);
    const matched = currentId ? result.accounts.find((item) => item.id === currentId) : null;
    if (matched) {
      formState.billingAccountName = matched.name;
    } else if (result.accounts.length === 1) {
      formState.billingAccountId = result.accounts[0].id;
      formState.billingAccountName = result.accounts[0].name;
    }

    formState.billingScanHint = '已扫描到 ' + result.accounts.length + ' 个结算账号，请选择需要绑定的结算账号。';
    formState.billingScanTone = 'ok';
    rerenderFn();
  }

  function buildBillingAccountSection(formState, rerenderFn) {
    const box = create('div', 'pw-subcard');
    const head = create('div', 'pw-section-head');
    head.appendChild(create('span', 'pw-form-label', 'Gemini API 结算账号'));

    const actions = create('div', 'pw-actions');
    const scanBtn = button(
      formState.billingScanning ? '扫描中…' : '扫描结算账号',
      'pw-btn pw-btn-sm'
    );
    scanBtn.disabled = formState.billingScanning || consoleState.busy;
    scanBtn.addEventListener('click', () => {
      void scanBillingAccounts(formState, rerenderFn);
    });
    actions.appendChild(scanBtn);

    if (formState.billingAccountId) {
      const clearBtn = button('清除绑定', 'pw-btn pw-btn-sm');
      clearBtn.disabled = consoleState.busy;
      clearBtn.addEventListener('click', () => {
        formState.billingAccountId = '';
        formState.billingAccountName = '';
        rerenderFn();
      });
      actions.appendChild(clearBtn);
    }

    head.appendChild(actions);
    box.appendChild(head);

    const boundText = formState.billingAccountId
      ? '当前绑定：' + (formState.billingAccountName || '已绑定结算账号')
      : '未指定结算账号时，同步将自动选取首个可用结算账号';
    const boundHint = hintNode(boundText);
    if (formState.billingAccountId) {
      boundHint.className = 'pw-hint pw-hint-ok';
    }
    box.appendChild(boundHint);

    if (formState.billingScanHint) {
      const scanHint = hintNode(formState.billingScanHint);
      setHint(scanHint, formState.billingScanHint, formState.billingScanTone);
      box.appendChild(scanHint);
    }

    if (Array.isArray(formState.billingAccounts) && formState.billingAccounts.length > 0) {
      const list = create('div', 'pw-candidates');
      const radioGroupName = 'pw-billing-' + (formState.accountId || 'add');
      const selectedId = normalizeBillingAccountId(formState.billingAccountId);

      formState.billingAccounts.forEach((item) => {
        const option = create('label', 'pw-candidate' + (selectedId === item.id ? ' pw-candidate-active' : ''));
        const radio = document.createElement('input');
        radio.type = 'radio';
        radio.name = radioGroupName;
        radio.checked = selectedId === item.id;
        radio.addEventListener('change', () => {
          if (!radio.checked) {
            return;
          }
          formState.billingAccountId = item.id;
          formState.billingAccountName = item.name;
          rerenderFn();
        });
        option.appendChild(radio);

        const meta = create('div', 'pw-candidate-meta');
        meta.appendChild(create('span', 'pw-candidate-title', item.name));
        const suffix = item.id.length > 4 ? '尾号 ' + item.id.slice(-4) : '已识别';
        const subText = item.currency ? item.currency + ' · ' + suffix : suffix;
        meta.appendChild(create('span', 'pw-candidate-sub', subText));
        option.appendChild(meta);

        list.appendChild(option);
      });

      box.appendChild(list);
    }

    return box;
  }

  function buildGoogleFields(formState, rerenderFn) {
    const stack = create('div', 'pw-form-stack');

    const scanRow = create('div', 'pw-form-row');
    const scanBtn = button(
      formState.scanning ? '扫描中…' : '扫描当前浏览器已登录账号',
      'pw-btn pw-btn-sm'
    );
    scanBtn.disabled = formState.scanning || consoleState.busy;
    scanBtn.addEventListener('click', () => {
      void scanGoogleCandidates(formState, rerenderFn);
    });
    scanRow.appendChild(scanBtn);
    stack.appendChild(scanRow);

    if (formState.scanHint) {
      const scanHint = hintNode(formState.scanHint);
      setHint(scanHint, formState.scanHint, formState.scanTone);
      stack.appendChild(scanHint);
    }

    if (Array.isArray(formState.candidates) && formState.candidates.length > 0) {
      stack.appendChild(buildGoogleCandidateList(formState, (candidate) => {
        const prevEmail = String(formState.email || '').trim().toLowerCase();
        const nextEmail = String(candidate.email || '').trim().toLowerCase();
        if (prevEmail !== nextEmail) {
          formState.billingAccountId = '';
          formState.billingAccountName = '';
          formState.billingAccounts = null;
          formState.billingScanHint = '';
          formState.billingScanTone = '';
        }

        formState.email = candidate.email || '';
        formState.selectedEmail = candidate.email || '';
        formState.order = String(Math.min(AUTH_ORDER_MAX, Math.max(AUTH_ORDER_MIN, candidate.authUserIndex + 1)));
        formState.displayName = sanitizeText(candidate.displayName, MAX_GOOGLE_DISPLAY_NAME_LENGTH);
        formState.avatarUrl = sanitizeAvatarUrl(candidate.avatarUrl);
        rerenderFn();
      }));
    }

    const emailRow = create('div', 'pw-form-row');
    emailRow.appendChild(create('span', 'pw-form-label', 'Google 邮箱'));
    const emailInput = textInput(formState.email, '例如：name@example.com（可选）', MAX_GOOGLE_EMAIL_LENGTH, 'pw-input pw-input-wide');
    emailInput.addEventListener('input', () => {
      formState.email = emailInput.value;
      const selectedEmail = String(formState.selectedEmail || '').trim().toLowerCase();
      if (emailInput.value.trim().toLowerCase() !== selectedEmail) {
        formState.displayName = '';
        formState.avatarUrl = '';
      }
    });
    emailRow.appendChild(emailInput);

    emailRow.appendChild(create('span', 'pw-form-label', '登录顺序（1–20）'));
    const orderInput = numberInput(formState.order || '1', AUTH_ORDER_MIN, AUTH_ORDER_MAX, 1);
    orderInput.className = 'pw-input pw-input-sm';
    orderInput.addEventListener('input', () => {
      formState.order = orderInput.value;
    });
    emailRow.appendChild(orderInput);
    stack.appendChild(emailRow);

    const servicesRow = create('div', 'pw-form-row');
    servicesRow.appendChild(create('span', 'pw-form-label', '开通服务'));
    const checks = create('div', 'pw-check-list');

    GOOGLE_PROVIDER_ORDER.forEach((provider) => {
      const item = create('div', 'pw-check-item');
      const label = create('label', 'pw-toggle');
      const checkbox = document.createElement('input');
      checkbox.type = 'checkbox';
      checkbox.checked = Boolean(formState.providers[provider]);
      checkbox.addEventListener('change', () => {
        formState.providers[provider] = checkbox.checked;
        if (provider === 'AiStudioBillingWeb') {
          rerenderFn();
        }
      });
      label.appendChild(checkbox);
      label.appendChild(create('span', '', providerLabel(provider)));
      item.appendChild(label);
      item.appendChild(externalLink('去开通', resolveReauthUrl(provider, 0)));
      checks.appendChild(item);
    });

    servicesRow.appendChild(checks);
    stack.appendChild(servicesRow);

    if (formState.providers.AiStudioBillingWeb) {
      stack.appendChild(buildBillingAccountSection(formState, rerenderFn));
    }

    return stack;
  }

  function renderAddAccountForm() {
    const box = consoleState.els.addFormBox;
    if (!box) {
      return;
    }

    const fragment = document.createDocumentFragment();
    const form = consoleState.addForm;
    fragment.appendChild(create('p', 'pw-field-label', '添加账号'));
    fragment.appendChild(create(
      'p',
      'pw-field-desc',
      '选择要接入的账号类型并保存至本机浏览器清单；保存后将同步至 Pawland 并立即采集一次额度。'
    ));

    const seg = create('div', 'pw-seg');
    ['Google', 'WorkBuddy', 'DeepSeekWeb'].forEach((family) => {
      const btn = button(
        familyLabel(family),
        'pw-seg-btn' + (form.family === family ? ' pw-seg-btn-active' : '')
      );
      btn.addEventListener('click', () => {
        if (form.family === family) {
          return;
        }
        form.family = family;
        renderAddAccountForm();
      });
      seg.appendChild(btn);
    });
    fragment.appendChild(seg);

    const stack = create('div', 'pw-form-stack');

    if (form.family === 'Google') {
      stack.appendChild(buildGoogleFields(form, renderAddAccountForm));
    } else {
      const siteProvider = form.family === 'WorkBuddy' ? 'WorkBuddy' : 'DeepSeekWeb';
      const loginRow = create('div', 'pw-form-row');
      loginRow.appendChild(create('span', 'pw-form-label', '登录站点'));
      loginRow.appendChild(externalLink(
        '前往 ' + providerLabel(siteProvider) + ' 登录页',
        resolveReauthUrl(siteProvider, 0)
      ));
      stack.appendChild(loginRow);
    }

    const labelRow = create('div', 'pw-form-row');
    labelRow.appendChild(create('span', 'pw-form-label', '备注（可选）'));
    const labelInput = textInput(form.label, '例如：主力账号（最多 24 字）', MAX_ACCOUNT_LABEL_LENGTH, 'pw-input pw-input-wide');
    labelInput.addEventListener('input', () => {
      form.label = labelInput.value;
    });
    labelRow.appendChild(labelInput);
    stack.appendChild(labelRow);

    const submitRow = create('div', 'pw-form-row');
    const submitBtn = button('添加账号', 'pw-btn pw-btn-primary');
    submitBtn.disabled = consoleState.busy;
    submitBtn.addEventListener('click', () => {
      void submitAddAccount();
    });
    submitRow.appendChild(submitBtn);
    stack.appendChild(submitRow);

    fragment.appendChild(stack);
    replaceContainerChildren(box, fragment);
  }

  function validateAccountForm(form) {
    const label = sanitizeText(form.label, MAX_ACCOUNT_LABEL_LENGTH) || '';

    if (form.family === 'Google') {
      const selectedProviders = GOOGLE_PROVIDER_ORDER.filter((provider) => Boolean(form.providers[provider]));
      if (selectedProviders.length === 0) {
        return { ok: false, message: '请至少勾选一个 Google 服务。' };
      }

      const order = Number(String(form.order || '').trim());
      if (!Number.isInteger(order) || order < AUTH_ORDER_MIN || order > AUTH_ORDER_MAX) {
        return { ok: false, message: '登录顺序须为 ' + AUTH_ORDER_MIN + '–' + AUTH_ORDER_MAX + ' 之间的整数。' };
      }

      const email = sanitizeText(form.email, MAX_GOOGLE_EMAIL_LENGTH) || '';
      if (email && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) {
        return { ok: false, message: '请输入有效的邮箱地址，或留空仅按登录顺序匹配。' };
      }

      const matchesSelected = email.toLowerCase() === String(form.selectedEmail || '').trim().toLowerCase();
      const displayName = matchesSelected
        ? (sanitizeText(form.displayName, MAX_GOOGLE_DISPLAY_NAME_LENGTH) || null)
        : null;
      const avatarUrl = email && matchesSelected
        ? (sanitizeAvatarUrl(form.avatarUrl) || null)
        : null;
      const includeBilling = Boolean(form.providers.AiStudioBillingWeb);
      const billingAccountId = includeBilling ? normalizeBillingAccountId(form.billingAccountId) : null;
      const billingAccountName = includeBilling && billingAccountId
        ? (sanitizeText(form.billingAccountName, MAX_GOOGLE_DISPLAY_NAME_LENGTH) || null)
        : null;

      return {
        ok: true,
        value: {
          family: 'Google',
          label: label,
          displayName: displayName,
          accountHint: email || null,
          authUser: order - 1,
          avatarUrl: avatarUrl,
          billingAccountId: billingAccountId,
          billingAccountName: billingAccountName,
          selectedProviders: selectedProviders,
        },
      };
    }

    const singleProvider = form.family === 'WorkBuddy' ? 'WorkBuddy' : 'DeepSeekWeb';
    return {
      ok: true,
      value: {
        family: form.family,
        label: label,
        displayName: null,
        accountHint: null,
        authUser: null,
        avatarUrl: null,
        billingAccountId: null,
        billingAccountName: null,
        selectedProviders: [singleProvider],
      },
    };
  }

  async function submitAddAccount() {
    if (consoleState.busy) {
      return;
    }

    const current = readManagedAccounts();
    if (current.length >= MAX_MANAGED_ACCOUNTS) {
      showToast('最多支持配置 ' + MAX_MANAGED_ACCOUNTS + ' 个浏览器账号。', 'bad');
      return;
    }

    const parsed = validateAccountForm(consoleState.addForm);
    if (!parsed.ok) {
      showToast(parsed.message, 'bad');
      return;
    }

    const data = parsed.value;
    const newAccount = normalizeManagedAccount({
      accountId: generateAccountId(current),
      family: data.family,
      label: data.label,
      displayName: data.displayName,
      accountHint: data.accountHint,
      authUser: data.authUser,
      avatarUrl: data.avatarUrl,
      billingAccountId: data.billingAccountId,
      billingAccountName: data.billingAccountName,
      enabled: true,
      providers: data.selectedProviders.map((provider) => ({ provider: provider, enabled: true })),
    });

    if (!newAccount) {
      showToast('账号配置无效，请检查后重试。', 'bad');
      return;
    }

    consoleState.managedAccounts = writeManagedAccounts(current.concat([newAccount]));
    consoleState.addForm = createBlankAddFormState();
    consoleState.addForm.family = data.family;

    if (!currentToken()) {
      showToast('已保存至本地列表；当前尚未配对，将在配对后同步至 Pawland。', 'warn');
      renderAddAccountForm();
      renderAccounts();
      return;
    }

    consoleState.busy = true;
    renderAddAccountForm();
    renderAccounts();
    showToast('正在将新账号同步至 Pawland…', '', { key: 'sync-progress' });

    try {
      const syncResult = await syncManagedAccountsToDesktop();
      if (!syncResult.ok) {
        showToast(syncResult.message || '账号清单同步失败。', 'bad', { key: 'sync-progress' });
        return;
      }

      await syncManagedAccountEntries(newAccount);
    } finally {
      consoleState.busy = false;
      renderAddAccountForm();
      renderLogs();
      if (currentToken()) {
        await refreshAccounts();
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
    }
  }

  function startEditAccount(account) {
    const providerFlags = {
      GeminiWeb: false,
      AntigravityWeb: false,
      StitchWeb: false,
      GoogleFlowWeb: false,
      AiStudioBillingWeb: false,
    };
    const enabledMap = {};

    account.providers.forEach((item) => {
      providerFlags[item.provider] = true;
      enabledMap[item.provider] = item.enabled !== false;
    });

    consoleState.confirmDeleteId = '';
    consoleState.editingAccountId = account.accountId;
    consoleState.editForm = {
      accountId: account.accountId,
      family: account.family,
      email: account.accountHint || '',
      selectedEmail: account.accountHint || '',
      order: Number.isInteger(account.authUser) ? String(account.authUser + 1) : '1',
      label: account.label || '',
      displayName: account.displayName || '',
      avatarUrl: account.avatarUrl || '',
      billingAccountId: account.billingAccountId || '',
      billingAccountName: account.billingAccountName || '',
      billingAccounts: null,
      billingScanning: false,
      billingScanHint: '',
      billingScanTone: '',
      providers: providerFlags,
      providerEnabledMap: enabledMap,
      candidates: null,
      scanning: false,
      scanHint: '',
      scanTone: '',
    };
    renderAccounts();
  }

  async function saveEditAccount(account) {
    if (consoleState.busy || !consoleState.editForm) {
      return;
    }

    const parsed = validateAccountForm(consoleState.editForm);
    if (!parsed.ok) {
      showToast(parsed.message, 'bad');
      return;
    }

    const data = parsed.value;
    const prevAuthUser = account.authUser;
    const enabledMap = consoleState.editForm.providerEnabledMap || {};

    const updatedAccount = normalizeManagedAccount({
      accountId: account.accountId,
      family: account.family,
      label: data.label,
      displayName: data.displayName,
      accountHint: data.accountHint,
      authUser: data.authUser,
      avatarUrl: data.avatarUrl || (data.accountHint && account.accountHint === data.accountHint ? account.avatarUrl : null),
      billingAccountId: data.billingAccountId,
      billingAccountName: data.billingAccountName,
      enabled: account.enabled !== false,
      providers: data.selectedProviders.map((provider) => ({
        provider: provider,
        enabled: Object.prototype.hasOwnProperty.call(enabledMap, provider) ? enabledMap[provider] : true,
      })),
    });

    if (!updatedAccount) {
      showToast('账号配置无效，请检查后重试。', 'bad');
      return;
    }

    if (account.family === 'Google' && prevAuthUser !== updatedAccount.authUser) {
      deleteStitchToken(account.accountId);
      deleteFlowAuth(account.accountId);
    }

    const nextList = readManagedAccounts().map((item) =>
      item.accountId === account.accountId ? updatedAccount : item
    );
    consoleState.managedAccounts = writeManagedAccounts(nextList);
    consoleState.editingAccountId = '';
    consoleState.editForm = null;

    if (!currentToken()) {
      showToast('已更新本地账号配置；当前尚未配对，将在配对后同步至 Pawland。', 'warn');
      renderAccounts();
      return;
    }

    consoleState.busy = true;
    renderAccounts();
    showToast('正在保存账号配置并同步至 Pawland…', '', { key: 'edit-save' });

    try {
      const syncResult = await syncManagedAccountsToDesktop();
      if (!syncResult.ok) {
        showToast(syncResult.message || '账号清单同步失败。', 'bad', { key: 'edit-save' });
      } else {
        showToast('已保存账号配置并同步至 Pawland。', 'ok', { key: 'edit-save' });
      }
    } finally {
      consoleState.busy = false;
      if (currentToken()) {
        await refreshAccounts();
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
    }
  }

  /** 恢复同步后在后台异步采集额度，完成后静默刷新账号状态。 */
  async function syncProvidersInBackground(account, providers) {
    if (!isSettingsPage() || !currentToken() || !Array.isArray(providers) || providers.length === 0) {
      return;
    }

    let discovered = null;
    if (providers.some((provider) => isGoogleProvider(provider))) {
      discovered = await discoverGoogleAccounts();
      if (Array.isArray(discovered)) {
        consoleState.discoveredGoogleAccounts = discovered;
      }
    }

    for (let index = 0; index < providers.length; index += 1) {
      if (!currentToken()) {
        break;
      }

      const provider = providers[index];
      const latestAccount = readManagedAccounts().find((item) => item.accountId === account.accountId);
      const latestProvider = latestAccount && Array.isArray(latestAccount.providers)
        ? latestAccount.providers.find((item) => item.provider === provider)
        : null;
      if (!latestAccount || latestAccount.enabled === false || !latestProvider || latestProvider.enabled === false) {
        continue;
      }

      await syncTask(
        buildManualTask(latestAccount, provider),
        currentToken(),
        consoleState.port,
        'manual',
        discovered || []
      );
    }

    if (!isSettingsPage()) {
      return;
    }

    if (!currentToken()) {
      applyUnpairedState(UNPAIRED_HINT);
      return;
    }

    await refreshAccountsSilently();
  }

  /** 先切换本地状态并同步清单，成功后立即解除禁用并在需要时后台采集。 */
  async function applyAccountToggleMutation(options) {
    consoleState.managedAccounts = writeManagedAccounts(options.nextList);

    if (!currentToken()) {
      renderAccounts();
      showToast(options.unpairedMessage, 'warn');
      return;
    }

    consoleState.busy = true;
    renderAccounts();

    let syncResult;
    try {
      syncResult = await syncManagedAccountsToDesktop();
    } finally {
      consoleState.busy = false;
    }

    if (!syncResult.ok) {
      consoleState.managedAccounts = writeManagedAccounts(options.prevList);
      renderAccounts();
      showToast(syncResult.message || options.errorMessage, 'bad');
      return;
    }

    renderAccounts();

    if (options.shouldSync) {
      if (options.syncProviders.length > 0 && currentToken()) {
        showToast(options.resumedMessage, 'ok');
        void syncProvidersInBackground(options.targetAccount, options.syncProviders);
        return;
      }
      showToast(options.resumedNoProviderMessage || options.resumedMessage, 'warn');
      void refreshAccountsSilently();
      return;
    }

    showToast(options.pausedMessage, 'ok');
    void refreshAccountsSilently();
  }

  async function toggleAccountEnabled(account) {
    if (consoleState.busy) {
      return;
    }

    const nextEnabled = account.enabled === false;
    const prevList = readManagedAccounts();
    const nextList = prevList.map((item) => {
      if (item.accountId !== account.accountId) {
        return item;
      }

      const nextProviders = item.family === 'Google'
        ? item.providers
        : item.providers.map((p) => ({ provider: p.provider, enabled: nextEnabled }));

      return normalizeManagedAccount(Object.assign({}, item, {
        enabled: nextEnabled,
        providers: nextProviders,
      }));
    }).filter(Boolean);

    const updatedAccount = nextList.find((item) => item.accountId === account.accountId) || account;
    const syncProviders = nextEnabled
      ? updatedAccount.providers.filter((item) => item.enabled !== false).map((item) => item.provider)
      : [];
    const title = formatManagedAccountTitle(updatedAccount);

    await applyAccountToggleMutation({
      prevList: prevList,
      nextList: nextList,
      shouldSync: nextEnabled,
      targetAccount: updatedAccount,
      syncProviders: syncProviders,
      pausedMessage: '已暂停「' + title + '」同步。',
      resumedMessage: '已恢复「' + title + '」同步，正在后台采集额度…',
      resumedNoProviderMessage: '已恢复「' + title + '」同步；该账号暂无已启用的子服务。',
      unpairedMessage: (nextEnabled ? '已恢复「' : '已暂停「') + title + '」同步；当前尚未配对，将在配对后同步至 Pawland。',
      errorMessage: '同步启停状态失败。',
    });
  }

  async function toggleProviderEnabled(account, provider, enabled) {
    if (consoleState.busy) {
      return;
    }

    const prevList = readManagedAccounts();
    const nextList = prevList.map((item) => {
      if (item.accountId !== account.accountId) {
        return item;
      }

      const nextProviders = item.providers.map((p) =>
        p.provider === provider ? { provider: p.provider, enabled: enabled } : p
      );

      return normalizeManagedAccount(Object.assign({}, item, {
        enabled: enabled ? true : item.enabled !== false,
        providers: nextProviders,
      }));
    }).filter(Boolean);

    const updatedAccount = nextList.find((item) => item.accountId === account.accountId) || account;
    const title = formatEntryTitle(updatedAccount, provider);

    await applyAccountToggleMutation({
      prevList: prevList,
      nextList: nextList,
      shouldSync: enabled,
      targetAccount: updatedAccount,
      syncProviders: enabled ? [provider] : [],
      pausedMessage: '已暂停「' + title + '」同步。',
      resumedMessage: '已恢复「' + title + '」同步，正在后台采集额度…',
      unpairedMessage: (enabled ? '已恢复「' : '已暂停「') + title + '」同步；当前尚未配对，将在配对后同步至 Pawland。',
      errorMessage: '同步服务开关失败。',
    });
  }

  async function deleteManagedAccount(account) {
    if (consoleState.busy) {
      return;
    }

    deleteStitchToken(account.accountId);
    deleteFlowAuth(account.accountId);
    const nextList = readManagedAccounts().filter((item) => item.accountId !== account.accountId);
    consoleState.managedAccounts = writeManagedAccounts(nextList);
    consoleState.confirmDeleteId = '';
    if (consoleState.editingAccountId === account.accountId) {
      consoleState.editingAccountId = '';
      consoleState.editForm = null;
    }

    if (!currentToken()) {
      showToast('已移除账号配置。', 'ok');
      renderAccounts();
      return;
    }

    consoleState.busy = true;
    renderAccounts();
    showToast('正在移除账号并更新 Pawland 清单…', '', { key: 'account-delete' });

    try {
      const syncResult = await syncManagedAccountsToDesktop();
      if (!syncResult.ok) {
        showToast(syncResult.message || '同步移除结果失败。', 'bad', { key: 'account-delete' });
      } else {
        showToast('已移除账号并同步至 Pawland。', 'ok', { key: 'account-delete' });
      }
    } finally {
      consoleState.busy = false;
      if (currentToken()) {
        await refreshAccounts();
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
    }
  }

  /* ------------------------------------------------------ 设置页：渲染逻辑 */

  function renderStatus() {
    const els = consoleState.els;

    if (els.pairStatus) {
      els.pairStatus.textContent = consoleState.paired ? '已配对' : '未配对';
      els.pairStatus.className = 'pw-badge' + (consoleState.paired ? ' pw-badge-ok' : '');
    }

    if (els.bridgeStatus) {
      els.bridgeStatus.textContent = consoleState.bridgeText;
      els.bridgeStatus.className = 'pw-badge'
        + (consoleState.bridgeTone === 'ok'
          ? ' pw-badge-ok'
          : consoleState.bridgeTone === 'bad'
            ? ' pw-badge-bad'
            : consoleState.bridgeTone === 'warn'
              ? ' pw-badge-warn'
              : '');
    }

    if (els.intervalValue) {
      els.intervalValue.textContent = consoleState.updateIntervalMinutes
        ? '每 ' + consoleState.updateIntervalMinutes + ' 分钟（轮流更新）'
        : '—';
    }
  }

  function findDesktopItem(accountId, provider) {
    const normalizedId = normalizeAccountId(accountId);
    return consoleState.accounts.find(
      (item) => normalizeAccountId(item && item.accountId) === normalizedId && String((item && item.provider) || '') === provider
    ) || null;
  }

  function resolveMergedAccountEntries(account) {
    return account.providers.map((providerItem) => {
      const desktopItem = findDesktopItem(account.accountId, providerItem.provider);
      return {
        providerItem: providerItem,
        provider: providerItem.provider,
        desktopItem: desktopItem,
        planName: sanitizeText(desktopItem && desktopItem.planName, MAX_PLAN_NAME_LENGTH) || '',
      };
    });
  }

  function resolveAccountPlanName(entries) {
    if (!Array.isArray(entries) || entries.length === 0) {
      return '';
    }

    const flow = entries.find((entry) => entry.provider === 'GoogleFlowWeb' && entry.planName);
    if (flow) {
      return flow.planName;
    }

    const first = entries.find((entry) => Boolean(entry.planName));
    return first ? first.planName : '';
  }

  function resolvePlanBadgeClass(planName) {
    const lower = String(planName || '').trim().toLowerCase();
    if (lower.includes('ultra')) {
      return 'pw-plan-badge pw-plan-ultra';
    }
    if (lower.includes('pro')) {
      return 'pw-plan-badge pw-plan-pro';
    }
    return 'pw-plan-badge pw-plan-neutral';
  }

  function resolveAccountSubtitle(primaryTitle, displayName, email) {
    const cleanPrimary = String(primaryTitle || '').trim();
    const cleanName = String(displayName || '').trim();
    const cleanEmail = String(email || '').trim();

    if (cleanName && cleanName !== cleanPrimary) {
      if (cleanEmail
        && cleanEmail.toLowerCase() !== cleanPrimary.toLowerCase()
        && cleanEmail.toLowerCase() !== cleanName.toLowerCase()) {
        return cleanName + ' · ' + cleanEmail;
      }
      return cleanName;
    }

    if (cleanEmail && cleanEmail.toLowerCase() !== cleanPrimary.toLowerCase()) {
      return cleanEmail;
    }

    return '';
  }

  function findDiscoveredGoogleAccount(account, discovered) {
    if (!account || account.family !== 'Google' || !Array.isArray(discovered) || discovered.length === 0) {
      return null;
    }

    const hint = typeof account.accountHint === 'string'
      ? account.accountHint.trim().toLowerCase()
      : '';
    if (hint) {
      return discovered.find(
        (item) => item && typeof item.email === 'string' && item.email.trim().toLowerCase() === hint
      ) || null;
    }

    if (Number.isInteger(account.authUser) && account.authUser >= 0) {
      return discovered.find((item) => item && item.authUserIndex === account.authUser) || null;
    }

    return null;
  }

  /** 从已缓存的 Google 账号发现列表中补齐本地缺失的昵称与头像地址。 */
  function enrichGoogleAccountsFromCache() {
    const discovered = consoleState.discoveredGoogleAccounts;
    if (!Array.isArray(discovered) || discovered.length === 0) {
      return false;
    }

    const current = readManagedAccounts();
    let changed = false;

    const updated = current.map((account) => {
      if (account.family !== 'Google' || (account.displayName && account.avatarUrl)) {
        return account;
      }

      const matched = findDiscoveredGoogleAccount(account, discovered);
      if (!matched) {
        return account;
      }

      const nextDisplayName = account.displayName
        || sanitizeText(matched.displayName, MAX_GOOGLE_DISPLAY_NAME_LENGTH)
        || null;
      const nextAvatarUrl = account.avatarUrl
        || sanitizeAvatarUrl(matched.avatarUrl)
        || null;

      if (nextDisplayName === account.displayName && nextAvatarUrl === account.avatarUrl) {
        return account;
      }

      changed = true;
      return normalizeManagedAccount(Object.assign({}, account, {
        displayName: nextDisplayName,
        avatarUrl: nextAvatarUrl,
      })) || account;
    });

    if (changed) {
      consoleState.managedAccounts = writeManagedAccounts(updated);
    }

    return changed;
  }

  /** 发现缓存为空且存在缺少昵称的 Google 账号时，带 60 秒节流静默刷新一次缓存。 */
  async function refreshMissingGoogleProfilesSilently() {
    if (consoleState.silentDiscoverInFlight) {
      return;
    }

    const hasCached = Array.isArray(consoleState.discoveredGoogleAccounts)
      && consoleState.discoveredGoogleAccounts.length > 0;
    if (hasCached) {
      return;
    }

    const hasMissingName = readManagedAccounts().some(
      (account) => account.family === 'Google' && !account.displayName
    );
    if (!hasMissingName) {
      return;
    }

    const now = Date.now();
    if (now - consoleState.lastSilentDiscoverAt < SILENT_GOOGLE_DISCOVER_COOLDOWN_MS) {
      return;
    }

    consoleState.lastSilentDiscoverAt = now;
    consoleState.silentDiscoverInFlight = true;

    try {
      const discovered = await discoverGoogleAccounts();
      if (!Array.isArray(discovered) || !isSettingsPage()) {
        return;
      }

      consoleState.discoveredGoogleAccounts = discovered;
      const enriched = enrichGoogleAccountsFromCache();
      if ((enriched || discovered.length > 0) && !consoleState.editingAccountId) {
        renderAccounts();
      }
    } catch (error) {
      // 静默补齐失败时忽略，不阻塞已有账号卡片渲染。
    } finally {
      consoleState.silentDiscoverInFlight = false;
    }
  }

  function appendProviderCacheBadge(tags, account, provider) {
    if (provider === 'StitchWeb') {
      const cached = hasStitchToken(account.accountId);
      tags.appendChild(create(
        'span',
        'pw-badge' + (cached ? ' pw-badge-ok' : ''),
        '设置页令牌' + (cached ? '：已缓存' : '：未缓存')));
      return;
    }

    if (provider === 'GoogleFlowWeb') {
      const cached = hasFlowAuth(account.accountId);
      tags.appendChild(create(
        'span',
        'pw-badge' + (cached ? ' pw-badge-ok' : ''),
        '页面令牌' + (cached ? '：已缓存' : '：未缓存')));
      return;
    }

    if (provider === 'GeminiWeb') {
      const discovered = Array.isArray(consoleState.discoveredGoogleAccounts)
        && consoleState.discoveredGoogleAccounts.length > 0;
      if (discovered) {
        tags.appendChild(create('span', 'pw-badge pw-badge-ok', 'Google 账号：已发现'));
        return;
      }

      const cached = Boolean(account.accountHint || readValue(KEY.accountHint, ''));
      tags.appendChild(create(
        'span',
        'pw-badge' + (cached ? ' pw-badge-ok' : ''),
        '登录账号' + (cached ? '：已配置' : '：按登录顺序')));
      return;
    }

    if (provider === 'AiStudioBillingWeb') {
      const hasSapisid = Boolean(readValue(KEY.sapisid, ''));
      tags.appendChild(create(
        'span',
        'pw-badge' + (hasSapisid ? ' pw-badge-ok' : ''),
        'Google 凭据' + (hasSapisid ? '：已缓存' : '：未缓存')));
      if (account.billingAccountId) {
        tags.appendChild(create(
          'span',
          'pw-badge pw-badge-ok',
          '结算账号：' + (account.billingAccountName || '已绑定')));
      }
      return;
    }

    const cache = credentialCacheOf(provider);
    if (cache) {
      const cached = Boolean(readValue(cache.key, ''));
      tags.appendChild(create(
        'span',
        'pw-badge' + (cached ? ' pw-badge-ok' : ''),
        cache.name + (cached ? '：已缓存' : '：未缓存')));
    }
  }

  function buildProviderRow(account, providerItem, mergedEntry) {
    const provider = providerItem.provider;
    const effectiveEnabled = account.enabled !== false && providerItem.enabled !== false;
    const desktopItem = mergedEntry ? mergedEntry.desktopItem : findDesktopItem(account.accountId, provider);

    const row = create('div', 'pw-provider-row');
    const head = create('div', 'pw-provider-head');

    const titleWrap = create('div', 'pw-provider-title');
    titleWrap.appendChild(create('span', '', providerLabel(provider)));
    appendProviderCacheBadge(titleWrap, account, provider);

    if (!effectiveEnabled) {
      titleWrap.appendChild(create('span', 'pw-badge', '已暂停同步'));
    } else if (desktopItem && desktopItem.succeeded === false) {
      titleWrap.appendChild(create('span', 'pw-badge pw-badge-bad', '同步失败'));
    } else if (desktopItem && desktopItem.succeeded === true) {
      titleWrap.appendChild(create('span', 'pw-badge pw-badge-ok', '正常'));
    }

    head.appendChild(titleWrap);

    const actions = create('div', 'pw-actions');

    if (account.family === 'Google') {
      const providerEnabled = providerItem.enabled !== false;
      const subToggleBtn = button(providerEnabled ? '暂停同步' : '恢复同步', 'pw-btn pw-btn-sm');
      subToggleBtn.disabled = consoleState.busy;
      subToggleBtn.addEventListener('click', () => {
        void toggleProviderEnabled(account, provider, !providerEnabled);
      });
      actions.appendChild(subToggleBtn);
    }

    const hasError = Boolean(desktopItem && (desktopItem.succeeded === false || String(desktopItem.errorMessage || '').trim()));
    const linkLabel = hasError ? '重新登录' : '登录站点';
    const siteUrl = resolveReauthUrl(provider, account.authUser);
    if (siteUrl) {
      actions.appendChild(externalLink(linkLabel, siteUrl));
    }

    const syncOneBtn = button('立即同步', 'pw-btn pw-btn-sm');
    syncOneBtn.disabled = !effectiveEnabled || !consoleState.paired || consoleState.busy;
    syncOneBtn.addEventListener('click', () => {
      void syncSingleProvider(account, provider, syncOneBtn);
    });
    actions.appendChild(syncOneBtn);

    head.appendChild(actions);
    row.appendChild(head);

    const summary = desktopItem ? sanitizeText(desktopItem.summary, 160) : '';
    if (summary) {
      row.appendChild(create('p', 'pw-account-meta', '当前额度：' + summary));
    }

    const syncedText = desktopItem && desktopItem.lastSyncAt
      ? '最近同步：' + formatMoment(desktopItem.lastSyncAt)
      : '最近同步：尚未同步';
    row.appendChild(create('p', 'pw-account-meta', syncedText));

    const error = desktopItem ? clampText(sanitizeText(desktopItem.errorMessage, LOG_MESSAGE_LIMIT), LOG_MESSAGE_LIMIT) : '';
    if (error) {
      row.appendChild(create('p', 'pw-hint pw-hint-bad', error));
    }

    return row;
  }

  function buildEditBox(account) {
    const form = consoleState.editForm;
    const box = create('div', 'pw-edit-box');
    const stack = create('div', 'pw-form-stack');

    if (account.family === 'Google') {
      stack.appendChild(buildGoogleFields(form, renderAccounts));
    }

    const labelRow = create('div', 'pw-form-row');
    labelRow.appendChild(create('span', 'pw-form-label', '备注（可选）'));
    const labelInput = textInput(form.label, '例如：主力账号（最多 24 字）', MAX_ACCOUNT_LABEL_LENGTH, 'pw-input pw-input-wide');
    labelInput.addEventListener('input', () => {
      form.label = labelInput.value;
    });
    labelRow.appendChild(labelInput);
    stack.appendChild(labelRow);

    const btnRow = create('div', 'pw-actions');
    const saveBtn = button('保存', 'pw-btn pw-btn-sm pw-btn-primary');
    saveBtn.disabled = consoleState.busy;
    saveBtn.addEventListener('click', () => {
      void saveEditAccount(account);
    });
    const cancelBtn = button('取消', 'pw-btn pw-btn-sm');
    cancelBtn.disabled = consoleState.busy;
    cancelBtn.addEventListener('click', () => {
      consoleState.editingAccountId = '';
      consoleState.editForm = null;
      renderAccounts();
    });
    btnRow.appendChild(saveBtn);
    btnRow.appendChild(cancelBtn);
    stack.appendChild(btnRow);

    box.appendChild(stack);
    return box;
  }

  function buildAccountCard(account) {
    const enabled = account.enabled !== false;
    const hasEnabledProvider = account.providers.some((item) => item.enabled !== false);
    const canSyncAccount = enabled && hasEnabledProvider && consoleState.paired && !consoleState.busy;

    const mergedEntries = resolveMergedAccountEntries(account);
    const planName = resolveAccountPlanName(mergedEntries);
    const cleanLabel = sanitizeText(account.label, MAX_ACCOUNT_LABEL_LENGTH);
    const cleanDisplayName = account.family === 'Google'
      ? sanitizeText(account.displayName, MAX_GOOGLE_DISPLAY_NAME_LENGTH)
      : '';
    const cleanEmail = account.family === 'Google'
      ? sanitizeText(account.accountHint, MAX_GOOGLE_EMAIL_LENGTH)
      : '';

    const primaryTitle = cleanLabel || cleanDisplayName || cleanEmail || familyLabel(account.family);
    const subtitle = resolveAccountSubtitle(primaryTitle, cleanDisplayName, cleanEmail);

    const card = create('article', 'pw-account');
    const top = create('div', 'pw-account-top');
    const head = create('div', 'pw-account-head');

    if (account.family === 'Google') {
      const avatar = createAvatarNode(account.avatarUrl);
      if (avatar) {
        head.appendChild(avatar);
      }
    }

    const info = create('div', 'pw-account-info');

    const titleRow = create('div', 'pw-account-title-row');
    titleRow.appendChild(create('p', 'pw-account-name', primaryTitle));
    if (planName) {
      titleRow.appendChild(create('span', resolvePlanBadgeClass(planName), planName));
    }
    info.appendChild(titleRow);

    if (subtitle) {
      info.appendChild(create('p', 'pw-account-subtitle', subtitle));
    }

    const tags = create('div', 'pw-tags');
    tags.appendChild(create('span', 'pw-badge', familyBadgeLabel(account.family)));
    tags.appendChild(create('span', 'pw-badge' + (enabled ? ' pw-badge-ok' : ''), enabled ? '已启用' : '已暂停同步'));
    if (account.family === 'Google') {
      const order = Number.isInteger(account.authUser) ? account.authUser + 1 : 1;
      tags.appendChild(create('span', 'pw-badge', '登录顺序 ' + order));
    }
    info.appendChild(tags);
    head.appendChild(info);
    top.appendChild(head);

    const actions = create('div', 'pw-actions');

    const syncBtn = button('立即同步', 'pw-btn pw-btn-sm pw-btn-primary');
    syncBtn.disabled = !canSyncAccount;
    syncBtn.addEventListener('click', () => {
      void syncWholeAccount(account, syncBtn);
    });
    actions.appendChild(syncBtn);

    const toggleBtn = button(enabled ? '暂停同步' : '恢复同步', 'pw-btn pw-btn-sm');
    toggleBtn.disabled = consoleState.busy;
    toggleBtn.addEventListener('click', () => {
      void toggleAccountEnabled(account);
    });
    actions.appendChild(toggleBtn);

    const isEditing = consoleState.editingAccountId === account.accountId;
    const editBtn = button(isEditing ? '收起编辑' : '编辑', 'pw-btn pw-btn-sm');
    editBtn.disabled = consoleState.busy;
    editBtn.addEventListener('click', () => {
      if (consoleState.editingAccountId === account.accountId) {
        consoleState.editingAccountId = '';
        consoleState.editForm = null;
        renderAccounts();
      } else {
        startEditAccount(account);
      }
    });
    actions.appendChild(editBtn);

    const deleteBtn = button('删除', 'pw-btn pw-btn-sm pw-btn-danger');
    deleteBtn.disabled = consoleState.busy;
    deleteBtn.addEventListener('click', () => {
      consoleState.editingAccountId = '';
      consoleState.editForm = null;
      consoleState.confirmDeleteId = account.accountId;
      renderAccounts();
    });
    actions.appendChild(deleteBtn);

    top.appendChild(actions);
    card.appendChild(top);

    if (consoleState.confirmDeleteId === account.accountId) {
      const confirmBar = create('div', 'pw-confirm-bar');
      confirmBar.appendChild(create('span', '', '确认删除该账号？本地配置与对应缓存将一并移除。'));
      const confirmActions = create('div', 'pw-actions');
      const confirmYes = button('确认删除', 'pw-btn pw-btn-sm pw-btn-danger');
      confirmYes.disabled = consoleState.busy;
      confirmYes.addEventListener('click', () => {
        void deleteManagedAccount(account);
      });
      const confirmNo = button('取消', 'pw-btn pw-btn-sm');
      confirmNo.disabled = consoleState.busy;
      confirmNo.addEventListener('click', () => {
        consoleState.confirmDeleteId = '';
        renderAccounts();
      });
      confirmActions.appendChild(confirmYes);
      confirmActions.appendChild(confirmNo);
      confirmBar.appendChild(confirmActions);
      card.appendChild(confirmBar);
    }

    if (consoleState.editingAccountId === account.accountId && consoleState.editForm) {
      card.appendChild(buildEditBox(account));
    }

    const providerList = create('div', 'pw-provider-list');
    mergedEntries.forEach((entry) => {
      providerList.appendChild(buildProviderRow(account, entry.providerItem, entry));
    });
    card.appendChild(providerList);

    return card;
  }

  function renderAccounts() {
    const list = consoleState.els.accountList;
    if (!list) {
      return;
    }

    consoleState.managedAccounts = readManagedAccounts();
    const fragment = document.createDocumentFragment();

    if (consoleState.managedAccounts.length === 0) {
      fragment.appendChild(emptyNode('尚未配置任何浏览器账号，请先在上方添加账号。'));
      replaceContainerChildren(list, fragment);
      updateAccountButtons();
      return;
    }

    if (consoleState.paired && consoleState.lastAccountsError) {
      fragment.appendChild(create('p', 'pw-hint pw-hint-warn', consoleState.lastAccountsError));
    }

    consoleState.managedAccounts.forEach((account) => {
      fragment.appendChild(buildAccountCard(account));
    });

    replaceContainerChildren(list, fragment);
    updateAccountButtons();
  }

  function emptyNode(text) {
    return create('p', 'pw-empty', text);
  }

  function updateAccountButtons() {
    const enabledEntries = buildEnabledEntryMap(consoleState.managedAccounts);

    if (consoleState.els.syncAll) {
      consoleState.els.syncAll.disabled = consoleState.busy
        || !consoleState.paired
        || enabledEntries.size === 0;
    }

    if (consoleState.els.reload) {
      consoleState.els.reload.disabled = consoleState.busy;
    }

    if (consoleState.els.clearButton) {
      consoleState.els.clearButton.disabled = consoleState.busy;
    }
  }

  function renderLogs() {
    const list = consoleState.els.logList;
    if (!list) {
      return;
    }

    const fragment = document.createDocumentFragment();
    const entries = readLogs().slice(-LOG_VIEW_LIMIT).reverse();

    if (entries.length === 0) {
      fragment.appendChild(emptyNode('暂无同步记录'));
      replaceContainerChildren(list, fragment);
      return;
    }

    entries.forEach((entry) => {
      const row = create('div', 'pw-log');
      const at = new Date(Number(entry.at));
      row.appendChild(create('span', 'pw-log-time', Number.isNaN(at.getTime())
        ? '--:--:--'
        : at.toLocaleTimeString()));
      row.appendChild(create('span', entry.ok ? 'pw-log-ok' : 'pw-log-bad', entry.ok ? '成功' : '失败'));

      const accountTag = entry.accountTag ? '（' + entry.accountTag + '）' : '';
      const label = providerLabel(entry.provider)
        + accountTag
        + ' · ' + (TRIGGER_LABELS[entry.trigger] || TRIGGER_LABELS.schedule);
      row.appendChild(create('span', 'pw-log-text', label + '：' + (entry.message || '无附加说明')));

      fragment.appendChild(row);
    });

    replaceContainerChildren(list, fragment);
  }

  /* ------------------------------------------------------ 设置页：数据读取 */

  /** 读取 Tampermonkey 的用户匹配列表；引擎不支持时返回 null。 */
  function readUserMatches() {
    try {
      const info = typeof GM_info !== 'undefined' ? GM_info : null;
      const options = info && info.script ? info.script.options : null;
      const override = options ? options.override : null;
      const raw = override ? override.use_matches : null;

      if (!raw) {
        return null;
      }

      const list = Array.isArray(raw) ? raw : [raw];
      return list
        .map((item) => String(item || '').trim())
        .filter((item) => item.length > 0);
    } catch (error) {
      return null;
    }
  }

  function applyUnpairedState(note) {
    accountsRequestSeq += 1;
    markUnpaired();
    consoleState.paired = false;
    consoleState.accounts = [];
    consoleState.updateIntervalMinutes = null;
    consoleState.lastAccountsError = '';
    consoleState.bridgeText = '配对已失效';
    consoleState.bridgeOk = false;
    consoleState.bridgeTone = 'bad';

    if (note) {
      showToast(note, 'bad', { key: 'unpaired' });
    }

    renderStatus();
    renderAccounts();
  }

  function applyAccountsResponse(responseText, options) {
    const skipAccountsRender = Boolean(options && options.preserveEditing && consoleState.editingAccountId);
    let payload;
    try {
      payload = JSON.parse(responseText);
    } catch (error) {
      consoleState.accounts = [];
      consoleState.lastAccountsError = '账号清单响应无法解析。';
      consoleState.bridgeText = '连接异常';
      consoleState.bridgeOk = false;
      consoleState.bridgeTone = 'bad';
      renderStatus();
      if (!skipAccountsRender) {
        renderAccounts();
      }
      return false;
    }

    consoleState.paired = true;
    const rawAccounts = payload && Array.isArray(payload.accounts) ? payload.accounts : [];
    consoleState.accounts = rawAccounts.map((item) => {
      if (!item || typeof item !== 'object') {
        return item;
      }
      return Object.assign({}, item, {
        planName: sanitizeText(item.planName, MAX_PLAN_NAME_LENGTH) || null,
      });
    });
    const interval = Number(payload && payload.updateIntervalMinutes);
    consoleState.updateIntervalMinutes = Number.isFinite(interval) && interval > 0 ? Math.round(interval) : null;
    consoleState.lastAccountsError = '';
    consoleState.bridgeText = '已连接 127.0.0.1:' + consoleState.port;
    consoleState.bridgeOk = true;
    consoleState.bridgeTone = 'ok';

    enrichGoogleAccountsFromCache();
    renderStatus();
    if (!skipAccountsRender) {
      renderAccounts();
    }
    void refreshMissingGoogleProfilesSilently();
    return true;
  }

  async function refreshAccountsSilently() {
    if (!isSettingsPage() || !currentToken() || consoleState.busy) {
      return;
    }
    await refreshAccounts(false, { preserveEditing: true });
  }

  async function refreshAccounts(allowAutoResync, options) {
    const seq = ++accountsRequestSeq;
    const shouldResync = allowAutoResync !== false;
    const skipAccountsRender = Boolean(options && options.preserveEditing && consoleState.editingAccountId);

    if (!currentToken()) {
      consoleState.paired = false;
      consoleState.accounts = [];
      consoleState.updateIntervalMinutes = null;
      consoleState.bridgeText = '尚未配对';
      consoleState.bridgeOk = false;
      consoleState.bridgeTone = 'warn';
      consoleState.lastAccountsError = '';
      renderStatus();
      if (!skipAccountsRender) {
        renderAccounts();
      }
      return;
    }

    consoleState.paired = true;

    let response;
    try {
      response = await request({
        url: bridgeUrl(consoleState.port, '/v1/bridge/accounts'),
        headers: bridgeHeaders(currentToken()),
        timeout: 8000,
      });
    } catch (error) {
      if (seq !== accountsRequestSeq) {
        return;
      }

      consoleState.accounts = [];
      consoleState.lastAccountsError = 'Pawland 未运行或端口 ' + consoleState.port + ' 无响应（' + describeError(error) + '）。';
      consoleState.bridgeText = '连接失败';
      consoleState.bridgeOk = false;
      consoleState.bridgeTone = 'bad';
      renderStatus();
      if (!skipAccountsRender) {
        renderAccounts();
      }
      return;
    }

    if (seq !== accountsRequestSeq) {
      return;
    }

    if (response.status === 401) {
      applyUnpairedState(UNPAIRED_HINT);
      return;
    }

    if (response.status !== 200) {
      consoleState.accounts = [];
      consoleState.lastAccountsError = '账号清单返回 HTTP ' + response.status + '。';
      consoleState.bridgeText = '连接异常';
      consoleState.bridgeOk = false;
      consoleState.bridgeTone = 'bad';
      renderStatus();
      if (!skipAccountsRender) {
        renderAccounts();
      }
      return;
    }

    if (!applyAccountsResponse(response.responseText, options)) {
      return;
    }

    // 桌面端账号清单为空而本地已有账号配置时，自动补发一次同步以保持双端一致。
    const managed = readManagedAccounts();
    if (shouldResync && consoleState.accounts.length === 0 && managed.length > 0 && isAutoResyncAllowed()) {
      const syncResult = await syncManagedAccountsToDesktop();
      if (seq !== accountsRequestSeq) {
        return;
      }
      if (syncResult.ok && currentToken()) {
        await refreshAccounts(false, options);
      }
    }
  }

  /* ------------------------------------------------------ 设置页：主动操作 */

  /**
   * 保存轮询间隔并上报至 Pawland。
   *
   * 通过只读的账号清单端点上报：计划端点会消费手动队列并占用一次错峰门控，不应仅用于上报轮询间隔。
   */
  async function savePollSeconds(input) {
    const value = Number(String(input.value || '').trim());

    if (!Number.isInteger(value) || value < POLL_MIN_SECONDS || value > POLL_MAX_SECONDS) {
      showToast('请输入 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 之间的整数。', 'bad', { key: 'poll-save' });
      input.value = String(currentPollSeconds());
      return;
    }

    writeValue(KEY.pollSeconds, value);
    input.value = String(value);

    if (isSettingsPage() && isSettingsPollEnabled() && currentToken() && !pollInFlight) {
      scheduleNext();
    }

    const token = currentToken();
    if (!token) {
      showToast('已保存为 ' + value + ' 秒；当前尚未配对，将在配对后自动上报。', 'warn', { key: 'poll-save' });
      return;
    }

    showToast('已保存为 ' + value + ' 秒，正在同步至 Pawland…', '', { key: 'poll-save' });

    const targetPort = consoleState.port;
    const seq = ++accountsRequestSeq;

    try {
      const response = await request({
        url: bridgeUrl(targetPort, '/v1/bridge/accounts'),
        headers: bridgeHeaders(token, null, value),
        timeout: 8000,
      });

      if (seq !== accountsRequestSeq) {
        if (response.status === 200 && currentPollSeconds() === value && consoleState.port === targetPort) {
          showToast('已保存为 ' + value + ' 秒，已同步至 Pawland。', 'ok', { key: 'poll-save' });
        }
        return;
      }

      if (response.status === 401) {
        applyUnpairedState(UNPAIRED_HINT);
        showToast('已保存为 ' + value + ' 秒；' + UNPAIRED_HINT, 'bad', { key: 'poll-save' });
        return;
      }

      if (response.status !== 200) {
        showToast(
          '已保存为 ' + value + ' 秒；Pawland 返回 HTTP ' + response.status + '，将在下次轮询时自动上报。',
          'warn',
          { key: 'poll-save' }
        );
        return;
      }

      if (applyAccountsResponse(response.responseText)) {
        showToast('已保存为 ' + value + ' 秒，已同步至 Pawland。', 'ok', { key: 'poll-save' });
      } else {
        showToast('已保存为 ' + value + ' 秒，但账号清单响应无法解析。', 'warn', { key: 'poll-save' });
      }
    } catch (error) {
      if (seq !== accountsRequestSeq) {
        return;
      }

      showToast(
        '已保存为 ' + value + ' 秒；Pawland 暂未响应（' + describeError(error) + '），将在下次轮询时自动上报。',
        'warn',
        { key: 'poll-save' }
      );
    }
  }

  function savePort(input) {
    const value = Number(String(input.value || '').trim());

    if (!Number.isInteger(value) || value < PORT_MIN || value > PORT_MAX) {
      showToast('端口须为 ' + PORT_MIN + '–' + PORT_MAX + ' 之间的整数。', 'bad', { key: 'port-save' });
      input.value = String(consoleState.port);
      return;
    }

    writeValue(KEY.port, value);
    consoleState.port = value;
    input.value = String(value);
    setHint(consoleState.els.portHint, '');
    void refreshAccounts();

    if (value === DEFAULT_PORT) {
      showToast('已保存默认端口 ' + DEFAULT_PORT + '，无需额外配置匹配规则。', 'ok', { key: 'port-save' });
      return;
    }

    showToast(
      '已保存端口 ' + value + '。请确保 Pawland 设置页中的本地桥接端口一致，' +
      '并在篡改猴「包括/排除 → 用户匹配」中添加 http://127.0.0.1:' + value + '/settings* 与 http://127.0.0.1:' + value + '/pair*。',
      'warn',
      { key: 'port-save' }
    );
  }

  function pruneAccountTokenMap(storageKey, activeIds) {
    const map = readMap(storageKey);
    let changed = false;
    let removed = 0;

    Object.keys(map).forEach((id) => {
      if (!activeIds.has(id)) {
        delete map[id];
        changed = true;
        removed += 1;
      }
    });

    if (changed) {
      if (Object.keys(map).length === 0) {
        deleteValue(storageKey);
      } else {
        writeMap(storageKey, map);
      }
    }

    return removed;
  }

  /**
   * 清空已移除账号所对应的本地凭据缓存。
   *
   * 判定依据为桌面端账号清单与本地 managedAccounts 的并集：单值缓存按来源集合核对，
   * Stitch 与 Google Flow 令牌按 accountId 集合精准清理，并清理单值 Stitch 令牌键的残留。
   */
  async function clearStaleCredentials() {
    if (consoleState.busy) {
      return;
    }

    consoleState.busy = true;
    updateAccountButtons();

    try {
      await refreshAccounts(false);

      if (!consoleState.paired) {
        showToast('尚未与 Pawland 配对，无法判断失效凭据。', 'warn', { key: 'clear-creds' });
        return;
      }

      if (!consoleState.bridgeOk) {
        showToast('未能读取 Pawland 的账号清单，请确认本机服务正在运行后重试。', 'bad', { key: 'clear-creds' });
        return;
      }

      const activeProviders = new Set(consoleState.accounts.map((account) => String(account.provider || '')));
      const activeStitchIds = new Set(
        consoleState.accounts
          .filter((account) => account.provider === 'StitchWeb')
          .map((account) => normalizeAccountId(account.accountId))
      );
      const activeFlowIds = new Set(
        consoleState.accounts
          .filter((account) => account.provider === 'GoogleFlowWeb')
          .map((account) => normalizeAccountId(account.accountId))
      );

      readManagedAccounts().forEach((account) => {
        account.providers.forEach((item) => {
          activeProviders.add(item.provider);
          if (item.provider === 'StitchWeb') {
            activeStitchIds.add(normalizeAccountId(account.accountId));
          }
          if (item.provider === 'GoogleFlowWeb') {
            activeFlowIds.add(normalizeAccountId(account.accountId));
          }
        });
      });

      let removedCount = 0;

      CREDENTIAL_CACHE.forEach((entry) => {
        const inUse = entry.providers.some((provider) => activeProviders.has(provider));
        if (Boolean(readValue(entry.key, '')) && !inUse) {
          deleteValue(entry.key);
          removedCount += 1;
        }
      });

      if (readValue(LEGACY_STITCH_AT_KEY, '')) {
        deleteValue(LEGACY_STITCH_AT_KEY);
        removedCount += 1;
      }

      removedCount += pruneAccountTokenMap(KEY.stitchTokens, activeStitchIds);
      removedCount += pruneAccountTokenMap(KEY.flowTokens, activeFlowIds);

      if (removedCount === 0) {
        showToast('没有失效凭据：本地缓存均对应当前已配置账号。', 'ok', { key: 'clear-creds' });
        return;
      }

      renderAccounts();
      showToast('已清除 ' + removedCount + ' 项失效凭据缓存。', 'ok', { key: 'clear-creds' });
    } finally {
      consoleState.busy = false;
      updateAccountButtons();
    }
  }

  /** 对单个账号下的全部已启用服务逐项发起采集并推送至 Pawland。 */
  async function syncManagedAccountEntries(account) {
    const enabledProviders = account.providers.filter((item) => item.enabled !== false);
    if (enabledProviders.length === 0) {
      showToast('该账号尚未启用任何服务。', 'warn', { key: 'sync-progress' });
      return;
    }

    let discovered = null;
    if (account.family === 'Google') {
      discovered = await discoverGoogleAccounts();
      if (Array.isArray(discovered)) {
        consoleState.discoveredGoogleAccounts = discovered;
      }
    }

    let succeeded = 0;
    let failed = 0;
    let lastMessage = '';

    for (let index = 0; index < enabledProviders.length; index += 1) {
      const provider = enabledProviders[index].provider;
      const title = formatEntryTitle(account, provider);
      showToast('正在同步 ' + title + '…', '', { key: 'sync-progress' });

      const result = await syncTask(
        buildManualTask(account, provider),
        currentToken(),
        consoleState.port,
        'manual',
        discovered || []);
      lastMessage = result.message;

      if (result.ok) {
        succeeded += 1;
      } else {
        failed += 1;
      }

      if (!currentToken()) {
        break;
      }
    }

    if (!currentToken()) {
      showToast(UNPAIRED_HINT, 'bad', { key: 'sync-progress' });
      return;
    }

    if (enabledProviders.length === 1) {
      showToast(
        formatEntryTitle(account, enabledProviders[0].provider) + '：' + lastMessage,
        failed === 0 ? 'ok' : 'bad',
        { key: 'sync-progress' }
      );
      return;
    }

    showToast(
      failed === 0
        ? '已完成「' + formatManagedAccountTitle(account) + '」共 ' + succeeded + ' 项服务的同步。'
        : '「' + formatManagedAccountTitle(account) + '」同步成功 ' + succeeded + ' 项，失败 ' + failed + ' 项。',
      failed === 0 ? 'ok' : 'bad',
      { key: 'sync-progress' }
    );
  }

  /** 对单个账号下的某个服务发起采集并推送至 Pawland。 */
  async function syncSingleProvider(account, provider, buttonNode) {
    if (consoleState.busy || !provider) {
      return;
    }

    const title = formatEntryTitle(account, provider);
    consoleState.busy = true;
    renderAccounts();
    if (buttonNode) {
      buttonNode.disabled = true;
      buttonNode.textContent = '同步中…';
    }

    showToast('正在同步 ' + title + '…', '', { key: 'sync-progress' });

    try {
      let discovered = null;
      if (isGoogleProvider(provider)) {
        discovered = await discoverGoogleAccounts();
        if (Array.isArray(discovered)) {
          consoleState.discoveredGoogleAccounts = discovered;
        }
      }

      const result = await syncTask(
        buildManualTask(account, provider),
        currentToken(),
        consoleState.port,
        'manual',
        discovered || []);
      showToast(title + '：' + result.message, result.ok ? 'ok' : 'bad', { key: 'sync-progress' });
    } finally {
      consoleState.busy = false;
      renderLogs();
      if (currentToken()) {
        await refreshAccounts(false);
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
      renderAddAccountForm();
    }
  }

  /** 对单个账号下的全部已启用服务发起同步。 */
  async function syncWholeAccount(account, buttonNode) {
    if (consoleState.busy) {
      return;
    }

    consoleState.busy = true;
    renderAccounts();
    if (buttonNode) {
      buttonNode.disabled = true;
      buttonNode.textContent = '同步中…';
    }

    try {
      await syncManagedAccountEntries(account);
    } finally {
      consoleState.busy = false;
      renderLogs();
      if (currentToken()) {
        await refreshAccounts(false);
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
      renderAddAccountForm();
    }
  }

  /** 依次同步全部已启用账号条目。 */
  async function syncAllAccounts(buttonNode) {
    if (consoleState.busy) {
      return;
    }

    const managed = readManagedAccounts();
    const targets = [];
    managed.forEach((account) => {
      if (account.enabled === false) {
        return;
      }
      account.providers.forEach((item) => {
        if (item.enabled !== false) {
          targets.push({ account: account, provider: item.provider });
        }
      });
    });

    if (targets.length === 0) {
      showToast('暂无可同步的账号。', 'warn', { key: 'sync-progress' });
      return;
    }

    consoleState.busy = true;
    renderAccounts();
    if (buttonNode) {
      buttonNode.disabled = true;
      buttonNode.textContent = '同步中…';
    }

    let succeeded = 0;
    let failed = 0;

    try {
      let discovered = null;
      if (targets.some((entry) => isGoogleProvider(entry.provider))) {
        discovered = await discoverGoogleAccounts();
        if (Array.isArray(discovered)) {
          consoleState.discoveredGoogleAccounts = discovered;
        }
      }

      for (let index = 0; index < targets.length; index += 1) {
        const entry = targets[index];
        const title = formatEntryTitle(entry.account, entry.provider);
        showToast('正在同步 ' + title + '（' + (index + 1) + '/' + targets.length + '）…', '', { key: 'sync-progress' });

        const result = await syncTask(
          buildManualTask(entry.account, entry.provider),
          currentToken(),
          consoleState.port,
          'manual',
          discovered || []);

        if (result.ok) {
          succeeded += 1;
        } else {
          failed += 1;
        }

        // 配对令牌失效后其余账号均会返回 401，立即终止循环以避免重复写入失败日志。
        if (!currentToken()) {
          break;
        }
      }

      if (!currentToken()) {
        showToast(UNPAIRED_HINT, 'bad', { key: 'sync-progress' });
      } else {
        showToast(
          failed === 0
            ? '已完成 ' + succeeded + ' 个条目的主动同步。'
            : '同步成功 ' + succeeded + ' 个，失败 ' + failed + ' 个。',
          failed === 0 ? 'ok' : 'bad',
          { key: 'sync-progress' }
        );
      }
    } finally {
      consoleState.busy = false;
      if (buttonNode) {
        buttonNode.textContent = '全部立即同步';
      }

      renderLogs();
      if (currentToken()) {
        await refreshAccounts(false);
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
      renderAddAccountForm();
    }
  }

  /* ------------------------------------------------------ 设置页：装载 */

  /** 接管 /settings 壳页并渲染脚本设置界面。 */
  function renderSettingsConsole(root) {
    const declared = Number(root.dataset.port);
    consoleState.port = Number.isInteger(declared) && declared >= PORT_MIN && declared <= PORT_MAX
      ? declared
      : currentPort();
    consoleState.paired = Boolean(currentToken());
    consoleState.managedAccounts = readManagedAccounts();

    injectConsoleStyle();

    const fragment = document.createDocumentFragment();
    const header = create('header', 'pw-header');
    header.appendChild(create('h1', 'pw-title', 'Pawland 额度同步 · 浏览器账号配置（篡改猴脚本）'));
    fragment.appendChild(header);

    fragment.appendChild(buildConnectionSection());
    fragment.appendChild(buildAccountsSection());
    fragment.appendChild(buildResidentSection());
    fragment.appendChild(buildLogSection());

    root.className = 'pw-root';
    replaceContainerChildren(root, fragment);
    ensureToastContainer();

    document.title = 'Pawland 额度同步 · 浏览器账号配置（篡改猴脚本）';

    renderStatus();
    renderAddAccountForm();
    renderAccounts();
    renderLogs();
    void refreshAccounts(true);
  }

  /**
   * 等待浏览器同步扩展接管窗口：若扩展已标记或窗口内接管，则立即退让；
   * 超过窗口仍未被接管，再声明归属并渲染篡改猴设置控制台。
   */
  function mountSettingsWithCoexistence(root) {
    if (!root || root.dataset.pawlandOwner === 'extension') {
      return;
    }

    let settled = false;
    let observer = null;
    let timer = null;

    function cleanup() {
      if (observer) {
        observer.disconnect();
        observer = null;
      }
      if (timer !== null) {
        window.clearTimeout(timer);
        timer = null;
      }
    }

    function yieldToExtension() {
      if (settled) {
        return;
      }
      settled = true;
      cleanup();
      stopPolling();
    }

    function mountUserscript() {
      if (settled) {
        return;
      }
      if (root.dataset.pawlandOwner === 'extension') {
        yieldToExtension();
        return;
      }

      settled = true;
      cleanup();
      root.dataset.pawlandOwner = 'userscript';
      consoleState.mounted = true;
      renderSettingsConsole(root);
      registerVisibilityListener();
      if (currentToken() && isSettingsPollEnabled()) {
        startPolling();
      }
    }

    if (typeof MutationObserver === 'function') {
      observer = new MutationObserver(() => {
        if (root.dataset.pawlandOwner === 'extension') {
          yieldToExtension();
        }
      });
      observer.observe(root, { attributes: true, attributeFilter: ['data-pawland-owner'] });
    }

    if (root.dataset.pawlandOwner === 'extension') {
      yieldToExtension();
      return;
    }

    timer = window.setTimeout(mountUserscript, SETTINGS_COEXISTENCE_WAIT_MS);
  }

  /* ---------------------------------------------------------------- 菜单 */

  function openSettingsConsole() {
    const url = bridgeUrl(currentPort(), '/settings');

    try {
      if (typeof GM_openInTab === 'function') {
        GM_openInTab(url, { active: true });
        return;
      }
    } catch (error) {
      // 未授权 GM_openInTab 时回退至 window.open。
    }

    window.open(url, '_blank');
  }

  function registerMenus() {
    GM_registerMenuCommand('管理浏览器账号与设置', openSettingsConsole);
  }

  /* ---------------------------------------------------------------- 启动 */

  /**
   * 安排一次延迟后的首次轮询；已有计划检查排队时不重复安排。
   * 配对前已打开的标签页在完成配对后可由此恢复轮询，无需手动刷新页面。
   */
  function startPolling() {
    const root = getSettingsRoot();
    if (root && root.dataset.pawlandOwner === 'extension') {
      return;
    }

    if (pollTimer !== null || pollInFlight) {
      return;
    }

    pollTimer = window.setTimeout(() => {
      pollTimer = null;
      void runPoll();
    }, START_DELAY_MS);
  }

  /**
   * 监听切回前台事件：若配对前打开的标签页已完成配对则自动启动轮询；
   * 若距上次检查已满轮询周期，则立即补触发一次同步。
   */
  function registerVisibilityListener() {
    document.addEventListener('visibilitychange', () => {
      const root = getSettingsRoot();
      if (root && root.dataset.pawlandOwner === 'extension') {
        stopPolling();
        return;
      }

      if (document.hidden || !currentToken()) {
        return;
      }

      if (isSettingsPage() && !isSettingsPollEnabled()) {
        return;
      }

      if (pollTimer === null && !pollInFlight) {
        startPolling();
        return;
      }

      const last = Number(readValue(KEY.lastPlanAt, 0)) || 0;
      if (Date.now() - last >= currentPollSeconds() * 900) {
        stopPolling();
        void runPoll();
      }
    });
  }

  function start() {
    if (isPairPage()) {
      void runPairing();
      return;
    }

    const settingsRoot = getSettingsRoot();
    if (settingsRoot) {
      mountSettingsWithCoexistence(settingsRoot);
      return;
    }

    try {
      cacheSiteCredentials();
    } catch (error) {
      // 页面结构异常时不影响轮询：缓存只是可选的加速项。
    }

    // 监听注册在未配对返回之前：配对前已打开的 AI 页或常驻页在完成配对后切回前台，
    // 也可自动恢复轮询，无需手动刷新页面。
    registerVisibilityListener();

    if (!currentToken()) {
      // 未配对时静默：不轮询、不发任何请求，只保留菜单入口供用户查看与配对。
      return;
    }

    startPolling();
  }

  registerMenus();
  start();
})();
