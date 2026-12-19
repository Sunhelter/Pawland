// ==UserScript==
// @name         Pawland 额度同步桥接
// @namespace    https://github.com/Sunhelter/Pawland
// @version      0.4.0
// @description  在浏览器内按需采集已登录站点的 AI 额度并推送至 Pawland 灵动岛，支持后台标签页轮询、Google 多账号识别与本机脚本设置页。Cookie 与会话令牌仅保留在浏览器中。
// @author       Sunhelter
// @license      MIT
// @run-at       document-idle
// @noframes
// @match        https://gemini.google.com/*
// @match        https://antigravity.google.com/*
// @match        https://stitch.google.com/*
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
 * 3. 仅对计划下发的来源发起额度接口请求，将原始响应正文与状态码推送至 POST /v1/bridge/ingest，
 *    业务解析完全由 Pawland 端完成。
 * 4. Google 体系来源通过 accounts.google.com/ListAccounts 动态解析 email 与 authuser 登录顺序映射，
 *    支持同浏览器多账号精准路由，并定期向 Pawland 上报已登录账号列表供添加账号时点选。
 * 5. Cookie、SAPISID、localStorage.userToken 与按 accountId 隔离的 Stitch 令牌仅用于请求对应站点接口，
 *    不写入发往 127.0.0.1 的业务快照请求体，也不输出至控制台或本地日志。
 * 6. 菜单仅保留「打开脚本设置」，所有配置、账号主动同步与日志集中在 http://127.0.0.1:<port>/settings。
 */
(() => {
  'use strict';

  // 优先读取脚本管理器元数据中的版本号。
  const SCRIPT_VERSION = (() => {
    try {
      const info = typeof GM_info !== 'undefined' ? GM_info : null;
      const version = info && info.script ? info.script.version : '';
      return String(version || '0.4.0');
    } catch (error) {
      return '0.4.0';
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
  const BROWSER_ACCOUNTS_REPORT_INTERVAL_MS = 5 * 60 * 1000;

  const LOG_LIMIT = 30;
  const LOG_VIEW_LIMIT = 20;
  const LOG_MESSAGE_LIMIT = 160;
  const MAX_AVATAR_URL_LENGTH = 512;
  const UNPAIRED_HINT = '配对已失效，请返回 Pawland 设置页「模型用量」点击「一键配对」。';

  // 篡改猴扩展私有存储键名（不写入页面存储与日志）。
  const KEY = {
    token: 'pawland.token',
    port: 'pawland.port',
    pollSeconds: 'pawland.pollSeconds',
    settingsPoll: 'pawland.settingsPoll',
    sapisid: 'pawland.sapisid',
    accountHint: 'pawland.accountHint',
    deepseekToken: 'pawland.deepseekToken',
    workbuddyHost: 'pawland.workbuddyHost',
    stitchTokens: 'pawland.stitchTokens',
    lastPlanAt: 'pawland.lastPlanAt',
    lastAccountsReportAt: 'pawland.lastAccountsReportAt',
    leases: 'pawland.leases',
    logs: 'pawland.logs',
  };

  // 单值 Stitch 令牌存储键，仅用于清理历史残留。
  const LEGACY_STITCH_AT_KEY = 'pawland.stitchAt';

  /**
   * 脚本在浏览器侧缓存的单值站点凭据，provider 是这份缓存服务的来源。
   *
   * 账号从 Pawland 移除后对应缓存即失效，「清空无效凭据与缓存」据此判定需要清理的项目；
   * Stitch 令牌按 accountId 隔离存储在 KEY.stitchTokens 中，由清理逻辑单独按账号集合核对。
   */
  const CREDENTIAL_CACHE = [
    { key: KEY.sapisid, name: 'Google 凭据', provider: 'AntigravityWeb' },
    { key: KEY.accountHint, name: '登录账号', provider: 'GeminiWeb' },
    { key: KEY.deepseekToken, name: '登录令牌', provider: 'DeepSeekWeb' },
    { key: KEY.workbuddyHost, name: '站点域名', provider: 'WorkBuddy' },
  ];

  /** 取某来源对应的单值本地缓存项；没有对应缓存时返回 undefined。 */
  function credentialCacheOf(provider) {
    return CREDENTIAL_CACHE.find((entry) => entry.provider === provider);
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

  const GOOGLE_PROVIDERS = new Set(['GeminiWeb', 'AntigravityWeb', 'StitchWeb']);

  const PROVIDER_LABELS = {
    GeminiWeb: 'Gemini',
    AntigravityWeb: 'Antigravity',
    StitchWeb: 'Stitch',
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

  function isBrowserAccountsReportDue() {
    const last = Number(readValue(KEY.lastAccountsReportAt, 0)) || 0;
    return Date.now() - last >= BROWSER_ACCOUNTS_REPORT_INTERVAL_MS;
  }

  /**
   * 定期或按需将浏览器已登录 Google 账号上报至 Pawland（仅驻留内存态，供添加账号点选）。
   */
  async function maybeReportBrowserAccounts(token, port, force, preDiscovered) {
    if (!token) {
      return preDiscovered || null;
    }

    if (!force && !isBrowserAccountsReportDue()) {
      return preDiscovered || null;
    }

    const discovered = Array.isArray(preDiscovered) ? preDiscovered : await discoverGoogleAccounts();
    if (!Array.isArray(discovered)) {
      return null;
    }

    const payloadAccounts = discovered.map((item) => {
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
    });

    try {
      const response = await request({
        method: 'POST',
        url: bridgeUrl(port, '/v1/bridge/browser-accounts'),
        headers: bridgeHeaders(token, { 'Content-Type': 'application/json' }),
        data: JSON.stringify({ accounts: payloadAccounts }),
        timeout: 8000,
      });

      if (response.status === 401) {
        markUnpaired();
        return discovered;
      }

      if (response.status === 200) {
        writeValue(KEY.lastAccountsReportAt, Date.now());
      }
    } catch (error) {
      // 上报失败不影响主同步流程。
    }

    return discovered;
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
      if (!isSettingsPage() || isSettingsPollEnabled()) {
        scheduleNext();
      }
    }
  }

  /** 拉取刷新计划并按计划执行同步（后台标签页同样持续执行）。 */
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

    const tasks = plan && Array.isArray(plan.tasks) ? plan.tasks : [];
    const due = tasks.filter((task) => task && task.provider && task.due === true);
    const hasGoogleTask = due.some((task) => isGoogleProvider(task.provider));
    const reportDue = isBrowserAccountsReportDue();

    let discovered = null;
    if (hasGoogleTask || reportDue) {
      discovered = await discoverGoogleAccounts();
      if (isSettingsPage() && Array.isArray(discovered)) {
        consoleState.discoveredGoogleAccounts = discovered;
        consoleState.googleAccountsChecked = true;
        renderStatus();
      }

      if (reportDue && Array.isArray(discovered)) {
        await maybeReportBrowserAccounts(token, port, true, discovered);
        if (!currentToken()) {
          if (isSettingsPage()) {
            applyUnpairedState(UNPAIRED_HINT);
          }
          return;
        }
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
      void refreshAccounts(false);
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
    const taskHint = task && typeof task.accountHint === 'string' ? task.accountHint.trim() : '';
    const discoveredHint = findDiscoveredEmailByIndex(discovered, authUser);
    const fallbackHint = authUser === 0 ? String(readValue(KEY.accountHint, '') || '') : '';
    const accountHint = taskHint || discoveredHint || fallbackHint;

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
    const live = isGoogleHost(location.hostname) ? readSapisid() : '';
    const cached = String(readValue(KEY.sapisid, '') || '');
    const sapisid = live || cached;
    const sapisidSource = live ? 'live' : (cached ? 'cache' : 'none');

    // 页面上的 SAPISID 与缓存不一致说明期间重新登录过：立刻回写，避免非 Google 常驻页继续使用失效值。
    if (live && live !== cached) {
      writeValue(KEY.sapisid, live);
    }

    if (!sapisid) {
      return {
        ok: false,
        message: '未缓存 Google 凭据：请先打开一次 antigravity.google.com、gemini.google.com 或 stitch.google.com。',
      };
    }

    const timestamp = Math.floor(Date.now() / 1000);
    let digest;

    try {
      digest = await sha1Hex(timestamp + ' ' + sapisid + ' ' + ANTIGRAVITY_ORIGIN);
    } catch (error) {
      return { ok: false, message: '当前环境无法计算请求签名：' + describeError(error) + '。' };
    }

    const authorization =
      'SAPISIDHASH ' + timestamp + '_' + digest +
      ' SAPISID1PHASH ' + timestamp + '_' + digest +
      ' SAPISID3PHASH ' + timestamp + '_' + digest;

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
      body: describeStitchSetupFailure(response),
    };
  }

  /**
   * 将无法获取令牌的响应裁剪为可判定短文本：
   * 登录页仅保留一个 HTML 标记（Pawland 据此判定登录失效），其余情况保留响应头部片段。
   */
  function describeStitchSetupFailure(response) {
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

    if (usedCachedToken && needsStitchRetry(response)) {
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
    void maybeReportBrowserAccounts(payload.token, pairedPort, true, null);

    const version = payload.appVersion ? '，Pawland ' + payload.appVersion : '';
    setPairState(
      '配对成功（脚本 ' + SCRIPT_VERSION + version + '）。现在可以关闭本页，脚本将在后台按计划同步额度。',
      'ok'
    );
  }

  /* ------------------------------------------------------ 设置页：页面骨架 */

  function isSettingsPage() {
    return location.hostname === '127.0.0.1'
      && location.pathname.indexOf('/settings') === 0
      && Boolean(document.getElementById('pawland-settings-root'));
  }

  let accountsRequestSeq = 0;

  const consoleState = {
    port: DEFAULT_PORT,
    paired: false,
    bridgeOk: false,
    bridgeTone: '',
    bridgeText: '尚未连接',
    accounts: [],
    discoveredGoogleAccounts: null,
    googleAccountsChecked: false,
    updateIntervalMinutes: null,
    lastAccountsError: '',
    busy: false,
    els: {},
  };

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

  function providerLabel(name) {
    return PROVIDER_LABELS[name] || String(name || '未知来源');
  }

  function formatAccountTitle(account) {
    const base = providerLabel(account && account.provider);
    const label = account && typeof account.label === 'string'
      ? account.label.trim()
      : '';
    return label ? base + ' · ' + label : base;
  }

  function buildManualTask(account) {
    return {
      provider: String((account && account.provider) || ''),
      accountId: normalizeAccountId(account && account.accountId),
      accountHint: account && typeof account.accountHint === 'string' ? account.accountHint : null,
      authUser: account && Number.isInteger(account.authUser) ? account.authUser : null,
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
.pw-actions{display:flex;gap:8px;flex-wrap:wrap;}
.pw-row{display:flex;justify-content:space-between;align-items:center;gap:16px;padding:9px 0;border-bottom:1px solid var(--pw-line);}
.pw-row:last-child{border-bottom:none;}
.pw-row-label{font-size:13px;color:var(--pw-muted);}
.pw-row-value{display:flex;align-items:center;gap:8px;font-size:13px;text-align:right;}
.pw-field{padding:14px 0;border-bottom:1px solid var(--pw-line);}
.pw-field:last-child{border-bottom:none;}
.pw-field-label{margin:0 0 4px;font-size:13px;font-weight:600;}
.pw-subhead{margin:16px 0 4px;font-size:13px;font-weight:600;}
.pw-field-desc{margin:0 0 10px;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-controls{display:flex;flex-wrap:wrap;gap:8px;align-items:center;}
.pw-input{width:130px;padding:7px 10px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-input);color:var(--pw-text);font-size:13px;font-family:inherit;}
.pw-input:focus{outline:2px solid var(--pw-accent);outline-offset:1px;}
.pw-toggle{display:inline-flex;align-items:center;gap:8px;font-size:13px;color:var(--pw-text);cursor:pointer;user-select:none;}
.pw-toggle input{width:16px;height:16px;margin:0;accent-color:var(--pw-accent);cursor:pointer;}
.pw-btn{padding:7px 14px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-input);color:var(--pw-text);font-size:13px;font-family:inherit;cursor:pointer;}
.pw-btn:hover:not(:disabled){border-color:var(--pw-accent);}
.pw-btn:disabled{opacity:.45;cursor:default;}
.pw-btn-primary{border-color:var(--pw-accent);background:var(--pw-accent);color:var(--pw-accent-text);font-weight:600;}
.pw-hint{margin:8px 0 0;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-hint-bad{color:var(--pw-bad);}
.pw-hint-ok{color:var(--pw-ok);}
.pw-hint-warn{color:var(--pw-warn);}
.pw-badge{display:inline-block;padding:2px 9px;border-radius:999px;border:1px solid var(--pw-line);font-size:11px;color:var(--pw-muted);}
.pw-badge-ok{border-color:var(--pw-ok);color:var(--pw-ok);}
.pw-badge-bad{border-color:var(--pw-bad);color:var(--pw-bad);}
.pw-badge-warn{border-color:var(--pw-warn);color:var(--pw-warn);}
.pw-accounts{display:flex;flex-direction:column;gap:10px;margin-top:12px;}
.pw-account{padding:14px 16px;border:1px solid var(--pw-line);border-radius:10px;background:var(--pw-input);}
.pw-account-top{display:flex;justify-content:space-between;align-items:flex-start;gap:12px;}
.pw-account-name{margin:0;font-size:14px;font-weight:600;}
.pw-account-meta{margin:6px 0 0;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-tags{display:flex;gap:6px;flex-wrap:wrap;margin-top:8px;}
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

  function buildConnectionSection() {
    const section = create('section', 'pw-card');
    section.appendChild(create('h2', 'pw-h2', '连接与基础设置'));

    const body = create('div');
    consoleState.els.pairStatus = create('span', 'pw-badge', '未配对');
    consoleState.els.bridgeStatus = create('span', 'pw-badge', '尚未连接');
    consoleState.els.googleAccountsStatus = create('span', 'pw-badge', '检测中…');
    consoleState.els.intervalValue = create('span', '', '—');

    body.appendChild(statusRow('配对状态', consoleState.els.pairStatus));
    body.appendChild(statusRow('脚本版本', create('span', '', SCRIPT_VERSION)));
    body.appendChild(statusRow('桥接连接', consoleState.els.bridgeStatus));
    body.appendChild(statusRow('浏览器 Google 账号', consoleState.els.googleAccountsStatus));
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
        ? '已开启：本设置页将按轮询间隔在后台参与同步。'
        : '已关闭：本设置页仅用于状态展示与手动同步。'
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
        setHint(settingsPollHint, '已开启：本设置页将按轮询间隔在后台参与同步。', 'ok');
      } else {
        stopPolling();
        setHint(settingsPollHint, '已关闭：本设置页仅用于状态展示与手动同步。');
      }
    });

    const settingsPollField = fieldBlock(
      '本设置页后台常驻',
      '开启后，直接固定本设置页即可作为极低内存的后台常驻同步页持续更新，无需在用户匹配中添加其他网址。',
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
    const pollHint = hintNode('可调范围 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 秒，默认 ' + POLL_FALLBACK_SECONDS + ' 秒。');
    pollField.appendChild(pollHint);
    section.appendChild(pollField);
    consoleState.els.pollHint = pollHint;

    const portInput = numberInput(consoleState.port, PORT_MIN, PORT_MAX, 1);
    const portSave = button('保存', 'pw-btn pw-btn-primary');
    portSave.addEventListener('click', () => {
      savePort(portInput);
    });

    const portField = fieldBlock(
      '本地桥接端口',
      '需与 Pawland 设置页「模型用量 → 浏览器同步脚本」中的本地桥接端口保持一致，默认 ' + DEFAULT_PORT + '。',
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
      '清除已从 Pawland 移除的账号残留的本地凭据缓存。',
      [clear]);
    consoleState.els.clearHint = hintNode(
      '如需解除与 Pawland 的配对，请在 Pawland 设置页「模型用量 → 浏览器同步脚本」中点击「取消配对」。');
    clearField.appendChild(consoleState.els.clearHint);
    section.appendChild(clearField);

    return section;
  }

  function buildAccountsSection() {
    const section = create('section', 'pw-card');

    const head = create('div', 'pw-section-head');
    head.appendChild(create('h2', 'pw-h2', '已接入账号与主动同步'));

    const actions = create('div', 'pw-actions');
    const syncAll = button('全部立即同步', 'pw-btn');
    syncAll.addEventListener('click', () => {
      void syncAllAccounts(syncAll);
    });
    const reload = button('刷新状态', 'pw-btn');
    reload.addEventListener('click', () => {
      void refreshAccounts(true);
    });
    actions.appendChild(syncAll);
    actions.appendChild(reload);
    head.appendChild(actions);
    section.appendChild(head);

    consoleState.els.accountList = create('div', 'pw-accounts');
    section.appendChild(consoleState.els.accountList);

    consoleState.els.accountNote = hintNode('');
    section.appendChild(consoleState.els.accountNote);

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
      '后台标签页已支持持续定时同步；开启上方「允许本设置页参与后台定时轮询」后，直接固定本设置页即可持续更新。' +
      '如需 0 标签页后台常驻，也可改用 Pawland 浏览器同步扩展。'));

    section.appendChild(create('p', 'pw-subhead', '已配置的常驻网页'));

    const matches = readUserMatches();
    if (!matches || matches.length === 0) {
      section.appendChild(hintNode('尚未添加常驻网页。'));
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

    if (els.googleAccountsStatus) {
      if (!consoleState.paired) {
        els.googleAccountsStatus.textContent = '待配对后检测';
        els.googleAccountsStatus.className = 'pw-badge';
      } else if (!consoleState.googleAccountsChecked) {
        els.googleAccountsStatus.textContent = '检测中…';
        els.googleAccountsStatus.className = 'pw-badge';
      } else if (consoleState.discoveredGoogleAccounts === null) {
        els.googleAccountsStatus.textContent = '未检测到';
        els.googleAccountsStatus.className = 'pw-badge';
      } else if (consoleState.discoveredGoogleAccounts.length === 0) {
        els.googleAccountsStatus.textContent = '未检测到已登录账号';
        els.googleAccountsStatus.className = 'pw-badge';
      } else {
        els.googleAccountsStatus.textContent = '已发现 ' + consoleState.discoveredGoogleAccounts.length + ' 个';
        els.googleAccountsStatus.className = 'pw-badge pw-badge-ok';
      }
    }

    if (els.intervalValue) {
      els.intervalValue.textContent = consoleState.updateIntervalMinutes
        ? '每 ' + consoleState.updateIntervalMinutes + ' 分钟（轮流更新）'
        : '—';
    }
  }

  function renderAccounts() {
    const list = consoleState.els.accountList;
    if (!list) {
      return;
    }

    while (list.firstChild) {
      list.removeChild(list.firstChild);
    }

    if (!consoleState.paired) {
      list.appendChild(emptyNode('尚未配对，请返回 Pawland 设置页「模型用量」点击「一键配对」。'));
      updateAccountButtons();
      return;
    }

    if (consoleState.lastAccountsError) {
      list.appendChild(emptyNode(consoleState.lastAccountsError));
      updateAccountButtons();
      return;
    }

    if (consoleState.accounts.length === 0) {
      list.appendChild(emptyNode('Pawland 尚未接入任何网页来源，请先在设置页添加账号。'));
      updateAccountButtons();
      return;
    }

    consoleState.accounts.forEach((account) => {
      list.appendChild(buildAccountCard(account));
    });

    updateAccountButtons();
  }

  function emptyNode(text) {
    return create('p', 'pw-empty', text);
  }

  function appendAccountCacheBadge(tags, account) {
    const provider = String(account.provider || '');

    if (provider === 'StitchWeb') {
      const cached = hasStitchToken(account.accountId);
      tags.appendChild(create(
        'span',
        'pw-badge' + (cached ? ' pw-badge-ok' : ''),
        '设置页令牌' + (cached ? '：已缓存' : '：未缓存')));
      return;
    }

    if (provider === 'GeminiWeb') {
      const discovered = Array.isArray(consoleState.discoveredGoogleAccounts)
        && consoleState.discoveredGoogleAccounts.length > 0;
      if (discovered) {
        tags.appendChild(create('span', 'pw-badge pw-badge-ok', 'Google 账号：已发现'));
        return;
      }

      const cached = Boolean(readValue(KEY.accountHint, ''));
      tags.appendChild(create(
        'span',
        'pw-badge' + (cached ? ' pw-badge-ok' : ''),
        '登录账号' + (cached ? '：已缓存' : '：未缓存')));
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

  function buildAccountCard(account) {
    const enabled = account.enabled !== false;
    const card = create('article', 'pw-account');

    const top = create('div', 'pw-account-top');
    const info = create('div');

    info.appendChild(create('p', 'pw-account-name', formatAccountTitle(account)));

    const tags = create('div', 'pw-tags');

    // 直接展示已绑定邮箱（Google 来源未记录邮箱时从实时发现结果补齐）。
    const hint = typeof account.accountHint === 'string' ? account.accountHint.trim() : '';
    let emailText = hint;
    if (!emailText && isGoogleProvider(account.provider)) {
      const resolvedIndex = resolveGoogleAuthUser(account, consoleState.discoveredGoogleAccounts);
      emailText = findDiscoveredEmailByIndex(consoleState.discoveredGoogleAccounts, resolvedIndex);
    }

    if (emailText) {
      tags.appendChild(create('span', 'pw-badge', emailText));
    }

    appendAccountCacheBadge(tags, account);

    tags.appendChild(create('span', 'pw-badge' + (enabled ? ' pw-badge-ok' : ''), enabled ? '已启用' : '已暂停'));
    if (account.succeeded === false) {
      tags.appendChild(create('span', 'pw-badge pw-badge-bad', '同步失败'));
    }

    info.appendChild(tags);
    top.appendChild(info);

    const action = button(enabled ? '立即同步' : '已暂停', 'pw-btn' + (enabled ? ' pw-btn-primary' : ''));
    action.dataset.enabled = enabled ? '1' : '0';
    action.disabled = !enabled || consoleState.busy;
    action.addEventListener('click', () => {
      void syncAccount(account, action);
    });
    top.appendChild(action);
    card.appendChild(top);

    const summary = String(account.summary || '').trim();
    if (summary) {
      card.appendChild(create('p', 'pw-account-meta', '当前额度：' + summary));
    }

    const synced = account.lastSyncAt
      ? '最近同步：' + formatMoment(account.lastSyncAt)
      : '最近同步：尚未同步';
    card.appendChild(create('p', 'pw-account-meta', synced));

    const error = String(account.errorMessage || '').trim();
    if (error) {
      const node = create('p', 'pw-hint pw-hint-bad', error);
      card.appendChild(node);
    }

    return card;
  }

  function updateAccountButtons() {
    if (consoleState.els.syncAll) {
      consoleState.els.syncAll.disabled = consoleState.busy
        || !consoleState.paired
        || consoleState.accounts.filter((account) => account.enabled !== false).length === 0;
    }

    if (consoleState.els.reload) {
      consoleState.els.reload.disabled = consoleState.busy;
    }

    if (consoleState.els.clearButton) {
      consoleState.els.clearButton.disabled = consoleState.busy;
    }

    if (consoleState.els.accountList) {
      const buttons = consoleState.els.accountList.querySelectorAll('button');
      buttons.forEach((btn) => {
        btn.disabled = btn.dataset.enabled !== '1' || consoleState.busy;
      });
    }
  }

  function setAccountNote(text, tone) {
    setHint(consoleState.els.accountNote, text || '', tone);
  }

  function renderLogs() {
    const list = consoleState.els.logList;
    if (!list) {
      return;
    }

    while (list.firstChild) {
      list.removeChild(list.firstChild);
    }

    const entries = readLogs().slice(-LOG_VIEW_LIMIT).reverse();

    if (entries.length === 0) {
      list.appendChild(emptyNode('暂无同步记录。'));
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

      list.appendChild(row);
    });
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
    consoleState.discoveredGoogleAccounts = null;
    consoleState.googleAccountsChecked = false;
    consoleState.updateIntervalMinutes = null;
    consoleState.lastAccountsError = '';
    consoleState.bridgeText = '配对已失效';
    consoleState.bridgeOk = false;
    consoleState.bridgeTone = 'bad';

    if (note) {
      setAccountNote(note, 'bad');
    }

    renderStatus();
    renderAccounts();
  }

  function applyAccountsResponse(responseText) {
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
      renderAccounts();
      return false;
    }

    consoleState.paired = true;
    consoleState.accounts = payload && Array.isArray(payload.accounts) ? payload.accounts : [];
    const interval = Number(payload && payload.updateIntervalMinutes);
    consoleState.updateIntervalMinutes = Number.isFinite(interval) && interval > 0 ? Math.round(interval) : null;
    consoleState.lastAccountsError = '';
    consoleState.bridgeText = '已连接 127.0.0.1:' + consoleState.port;
    consoleState.bridgeOk = true;
    consoleState.bridgeTone = 'ok';

    renderStatus();
    renderAccounts();
    return true;
  }

  async function refreshAccounts(reportBrowserAccounts) {
    const seq = ++accountsRequestSeq;

    if (!currentToken()) {
      consoleState.paired = false;
      consoleState.accounts = [];
      consoleState.discoveredGoogleAccounts = null;
      consoleState.googleAccountsChecked = false;
      consoleState.updateIntervalMinutes = null;
      consoleState.bridgeText = '尚未配对';
      consoleState.bridgeOk = false;
      consoleState.bridgeTone = 'warn';
      consoleState.lastAccountsError = '';
      renderStatus();
      renderAccounts();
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
      renderAccounts();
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
      renderAccounts();
      return;
    }

    if (!applyAccountsResponse(response.responseText)) {
      return;
    }

    if (reportBrowserAccounts && currentToken()) {
      const discovered = await maybeReportBrowserAccounts(currentToken(), consoleState.port, true, null);
      if (seq !== accountsRequestSeq) {
        return;
      }

      if (!currentToken()) {
        applyUnpairedState(UNPAIRED_HINT);
        return;
      }

      consoleState.googleAccountsChecked = true;
      if (Array.isArray(discovered)) {
        consoleState.discoveredGoogleAccounts = discovered;
      }
      renderStatus();
      renderAccounts();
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
      setHint(
        consoleState.els.pollHint,
        '请输入 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 之间的整数。',
        'bad');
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
      setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒；当前尚未配对，将在配对后自动上报。', 'warn');
      return;
    }

    setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，正在同步至 Pawland…');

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
          setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，已同步至 Pawland。', 'ok');
        }
        return;
      }

      if (response.status === 401) {
        applyUnpairedState(UNPAIRED_HINT);
        setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒；' + UNPAIRED_HINT, 'bad');
        return;
      }

      if (response.status !== 200) {
        setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒；Pawland 返回 HTTP ' + response.status + '，将在下次轮询时自动上报。', 'warn');
        return;
      }

      if (applyAccountsResponse(response.responseText)) {
        setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，已同步至 Pawland。', 'ok');
      } else {
        setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，但账号清单响应无法解析。', 'warn');
      }
    } catch (error) {
      if (seq !== accountsRequestSeq) {
        return;
      }

      setHint(
        consoleState.els.pollHint,
        '已保存为 ' + value + ' 秒；Pawland 暂未响应（' + describeError(error) + '），将在下次轮询时自动上报。',
        'warn');
    }
  }

  function savePort(input) {
    const value = Number(String(input.value || '').trim());

    if (!Number.isInteger(value) || value < PORT_MIN || value > PORT_MAX) {
      setHint(consoleState.els.portHint, '端口须为 ' + PORT_MIN + '–' + PORT_MAX + ' 之间的整数。', 'bad');
      input.value = String(consoleState.port);
      return;
    }

    writeValue(KEY.port, value);
    consoleState.port = value;
    input.value = String(value);
    void refreshAccounts(true);

    if (value === DEFAULT_PORT) {
      setHint(consoleState.els.portHint, '已保存默认端口 ' + DEFAULT_PORT + '，无需额外配置匹配规则。', 'ok');
      return;
    }

    setHint(
      consoleState.els.portHint,
      '已保存端口 ' + value + '。请确保 Pawland 设置页中的本地桥接端口一致，' +
      '并在篡改猴「包括/排除 → 用户匹配」中添加 http://127.0.0.1:' + value + '/settings* 与 http://127.0.0.1:' + value + '/pair*。',
      'warn');
  }

  /**
   * 清空已从 Pawland 移除的账号所对应的本地凭据缓存。
   *
   * 判定依据为 Pawland 返回的账号清单：单值缓存按来源集合核对，Stitch 令牌按 accountId 集合精准清理，
   * 并清理单值 Stitch 令牌键的残留。仍在使用的账号缓存、配对令牌、端口与轮询间隔保持不变。
   */
  async function clearStaleCredentials() {
    if (consoleState.busy) {
      return;
    }

    consoleState.busy = true;
    updateAccountButtons();

    // 先拉取一次最新清单，避免按上一次渲染时的账号列表误删。
    try {
      await refreshAccounts(false);

      if (!consoleState.paired) {
        setHint(consoleState.els.clearHint, '尚未与 Pawland 配对，无法判断失效凭据。', 'warn');
        return;
      }

      // 清单拉取失败时 accounts 为空，直接判定失效会误删全部缓存，必须先确认已获取最新清单。
      if (!consoleState.bridgeOk) {
        setHint(consoleState.els.clearHint, '未能读取 Pawland 的账号清单，请确认本机服务正在运行后重试。', 'bad');
        return;
      }

      const activeProviders = new Set(consoleState.accounts.map((account) => String(account.provider || '')));
      const activeStitchIds = new Set(
        consoleState.accounts
          .filter((account) => account.provider === 'StitchWeb')
          .map((account) => normalizeAccountId(account.accountId))
      );

      let removedCount = 0;

      CREDENTIAL_CACHE.forEach((entry) => {
        if (Boolean(readValue(entry.key, '')) && !activeProviders.has(entry.provider)) {
          deleteValue(entry.key);
          removedCount += 1;
        }
      });

      if (readValue(LEGACY_STITCH_AT_KEY, '')) {
        deleteValue(LEGACY_STITCH_AT_KEY);
        removedCount += 1;
      }

      const stitchMap = readStitchTokensMap();
      let stitchChanged = false;
      Object.keys(stitchMap).forEach((id) => {
        if (!activeStitchIds.has(id)) {
          delete stitchMap[id];
          stitchChanged = true;
          removedCount += 1;
        }
      });

      if (stitchChanged) {
        if (Object.keys(stitchMap).length === 0) {
          deleteValue(KEY.stitchTokens);
        } else {
          writeMap(KEY.stitchTokens, stitchMap);
        }
      }

      if (removedCount === 0) {
        setHint(consoleState.els.clearHint, '没有失效凭据：本地缓存均对应当前已接入的账号。', 'ok');
        return;
      }

      renderAccounts();
      setHint(consoleState.els.clearHint, '已清除 ' + removedCount + ' 项失效凭据缓存。', 'ok');
    } finally {
      consoleState.busy = false;
      updateAccountButtons();
    }
  }

  /** 对单个账号直接发起站点请求并推送至 Pawland。 */
  async function syncAccount(account, buttonNode) {
    if (consoleState.busy) {
      return;
    }

    const provider = String(account.provider || '');
    if (!provider) {
      return;
    }

    const title = formatAccountTitle(account);
    consoleState.busy = true;
    updateAccountButtons();
    if (buttonNode) {
      buttonNode.disabled = true;
      buttonNode.textContent = '同步中…';
    }

    setAccountNote('正在同步 ' + title + '…');

    try {
      let discovered = null;
      if (isGoogleProvider(provider)) {
        discovered = await discoverGoogleAccounts();
        if (Array.isArray(discovered)) {
          consoleState.discoveredGoogleAccounts = discovered;
          consoleState.googleAccountsChecked = true;
          renderStatus();
        }
      }

      const result = await syncTask(
        buildManualTask(account),
        currentToken(),
        consoleState.port,
        'manual',
        discovered || []);
      setAccountNote(title + '：' + result.message, result.ok ? 'ok' : 'bad');
    } finally {
      consoleState.busy = false;
      renderLogs();
      if (currentToken()) {
        await refreshAccounts(false);
      } else {
        applyUnpairedState(UNPAIRED_HINT);
      }
      updateAccountButtons();
    }
  }

  /** 依次同步所有已启用账号。 */
  async function syncAllAccounts(buttonNode) {
    if (consoleState.busy) {
      return;
    }

    const targets = consoleState.accounts.filter((account) => account.enabled !== false && account.provider);
    if (targets.length === 0) {
      setAccountNote('暂无可同步的账号。', 'warn');
      return;
    }

    consoleState.busy = true;
    updateAccountButtons();
    if (buttonNode) {
      buttonNode.disabled = true;
      buttonNode.textContent = '同步中…';
    }

    let succeeded = 0;
    let failed = 0;

    try {
      let discovered = null;
      if (targets.some((account) => isGoogleProvider(account.provider))) {
        discovered = await discoverGoogleAccounts();
        if (Array.isArray(discovered)) {
          consoleState.discoveredGoogleAccounts = discovered;
          consoleState.googleAccountsChecked = true;
          renderStatus();
          if (currentToken()) {
            await maybeReportBrowserAccounts(currentToken(), consoleState.port, false, discovered);
          }
        }
      }

      for (let index = 0; index < targets.length; index += 1) {
        const account = targets[index];
        const title = formatAccountTitle(account);
        setAccountNote('正在同步 ' + title + '（' + (index + 1) + '/' + targets.length + '）…');

        const result = await syncTask(
          buildManualTask(account),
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
        setAccountNote(UNPAIRED_HINT, 'bad');
      } else {
        setAccountNote(
          failed === 0
            ? '已完成 ' + succeeded + ' 个账号的主动同步。'
            : '同步成功 ' + succeeded + ' 个，失败 ' + failed + ' 个。',
          failed === 0 ? 'ok' : 'bad');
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
      updateAccountButtons();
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

    injectConsoleStyle();

    while (root.firstChild) {
      root.removeChild(root.firstChild);
    }

    root.className = 'pw-root';

    const header = create('header', 'pw-header');
    header.appendChild(create('h1', 'pw-title', 'Pawland 额度同步桥接'));
    root.appendChild(header);

    root.appendChild(buildConnectionSection());
    root.appendChild(buildAccountsSection());
    root.appendChild(buildResidentSection());
    root.appendChild(buildLogSection());

    document.title = 'Pawland 额度同步桥接 · 脚本设置';

    renderStatus();
    renderAccounts();
    renderLogs();
    void refreshAccounts(true);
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
    GM_registerMenuCommand('打开脚本设置', openSettingsConsole);
  }

  /* ---------------------------------------------------------------- 启动 */

  /**
   * 安排一次延迟后的首次轮询；已有计划检查排队时不重复安排。
   * 配对前已打开的标签页在完成配对后可由此恢复轮询，无需手动刷新页面。
   */
  function startPolling() {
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

    if (isSettingsPage()) {
      renderSettingsConsole(document.getElementById('pawland-settings-root'));
      registerVisibilityListener();
      if (currentToken() && isSettingsPollEnabled()) {
        startPolling();
      }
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
