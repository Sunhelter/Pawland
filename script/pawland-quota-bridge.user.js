// ==UserScript==
// @name         Pawland 额度同步桥接
// @namespace    https://github.com/Sunhelter/Pawland
// @version      0.3.0
// @description  在浏览器内按需采集已登录站点的 AI 额度并推送到 Pawland 灵动岛，并提供可视化脚本设置页。Cookie 与会话令牌不离开浏览器。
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
 * 工作方式（ADR-0008）
 *
 * 1. 按本地配置的轮询间隔（默认 60 秒）向本机 Pawland 请求刷新计划：
 *    GET http://127.0.0.1:<port>/v1/bridge/plan。刷新计划由 Pawland 统一调度。
 * 2. 仅对计划下发的来源发起只读接口请求，将原始响应正文与状态码推送至 POST /v1/bridge/ingest，
 *    业务解析完全由 Pawland 端完成。
 * 3. Cookie、SAPISID、localStorage.userToken 与 Stitch 令牌仅用于请求对应站点接口，
 *    不写入发往 127.0.0.1 的请求体，也不输出至控制台。
 * 4. 逻辑不绑定特定域名，用户可在篡改猴「用户匹配」中添加常用网页以保持后台定时同步。
 * 5. Stitch 共享 Google 登录态，缺失令牌时自动请求设置页提取 SNlM0e；遇到 400 / 401 / 403 刷新后最多重试一次。
 * 6. 菜单仅保留「打开脚本设置」，所有配置、账号主动同步与日志集中在 http://127.0.0.1:<port>/settings。
 */
(() => {
  'use strict';

  // 优先读取脚本管理器元数据中的版本号。
  const SCRIPT_VERSION = (() => {
    try {
      const info = typeof GM_info !== 'undefined' ? GM_info : null;
      const version = info && info.script ? info.script.version : '';
      return String(version || '0.3.0');
    } catch (error) {
      return '0.3.0';
    }
  })();
  const DEFAULT_PORT = 19820;
  const PORT_MIN = 1024;
  const PORT_MAX = 65535;
  const TOKEN_HEADER = 'X-Pawland-Token';
  const POLL_HEADER = 'X-Pawland-Poll-Seconds';
  const POLL_FALLBACK_SECONDS = 60;
  const POLL_MIN_SECONDS = 15;
  const POLL_MAX_SECONDS = 600;
  const START_DELAY_MS = 1500;
  const LEASE_MS = 45000;

  const LOG_LIMIT = 30;
  const LOG_VIEW_LIMIT = 20;
  const LOG_MESSAGE_LIMIT = 160;

  // 篡改猴扩展私有存储键名（不写入页面存储与日志）。
  const KEY = {
    token: 'pawland.token',
    port: 'pawland.port',
    pollSeconds: 'pawland.pollSeconds',
    sapisid: 'pawland.sapisid',
    accountHint: 'pawland.accountHint',
    deepseekToken: 'pawland.deepseekToken',
    workbuddyHost: 'pawland.workbuddyHost',
    stitchAt: 'pawland.stitchAt',
    lastPlanAt: 'pawland.lastPlanAt',
    lastPlanNote: 'pawland.lastPlanNote',
    leases: 'pawland.leases',
    logs: 'pawland.logs',
  };

  // 与 Pawland.Core 里各 Provider 的常量逐项对齐，改动接口时要同步这两处。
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
  const WORKBUDDY_REFERER_PATH = '/profile/plans-usage';

  const DEEPSEEK_HOST = 'platform.deepseek.com';
  const DEEPSEEK_SUMMARY_PATH = '/api/v0/users/get_user_summary';
  const DEEPSEEK_AMOUNT_PATH = '/api/v0/usage/by_api_key/amount';
  const DEEPSEEK_COST_PATH = '/api/v0/usage/by_api_key/cost';

  // 与 StitchWebQuotaProvider 的常量逐项对齐：同一份地址、同一个 RPC 标识。
  const STITCH_HOST = 'stitch.google.com';
  const STITCH_ORIGIN = 'https://stitch.google.com';
  const STITCH_SETTINGS_PATH = '/settings';
  const STITCH_BATCH_URL =
    STITCH_ORIGIN + '/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fsettings&rt=c';
  const STITCH_RPC_ID = 'N5xENe';
  const STITCH_FREQ = '[[["N5xENe","[]",null,"generic"]]]';

  // 拿不到令牌时上报给 Pawland 的登录页标记：只求被判成「登录已失效」，不带页面内容。
  const STITCH_LOGIN_MARKER = '<!DOCTYPE html>';
  const STITCH_FAILURE_BODY_LIMIT = 2048;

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

  const RESIDENT_SAMPLE = 'https://www.bilibili.com/*';

  let pollTimer = null;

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
      // 存储不可用时放弃本次写入：同步照旧进行，只是少了跨标签页去重。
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

  /** 构造发往本机 Pawland 的公共请求头（含配对令牌与轮询间隔）。 */
  function bridgeHeaders(token, extra, pollSecondsOverride) {
    const headers = Object.assign({ Accept: 'application/json' }, extra || {});
    headers[TOKEN_HEADER] = token;
    headers[POLL_HEADER] = String(pollSecondsOverride || currentPollSeconds());
    return headers;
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
    return host === domain || host === 'www.' + domain || host.endsWith('.' + domain);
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
   * 从 Gemini 用量页读取登录邮箱，仅用作 Gemini 接口的 authuser 与账号提示。
   *
   * 只在这一页读：`/app/*` 聊天页的正文里可能出现其他人的邮箱，扫全文既会读到聊天内容，
   * 也会把 `authuser` 指向错误账号。非用量页返回空串，调用方保留原缓存不变。
   */
  function readAccountEmail() {
    if (!isGeminiUsagePage()) {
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
   * 按 DeepSeekWebQuotaProvider.ParseTokenValue 的口径解包 localStorage.userToken：
   * 页面存的是 {"value":"…","__version":"0"} 这样的包装，整段当 Bearer 会被判 40003。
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
   * 从设置页 HTML 里取 Wiz XSRF 令牌（SNlM0e）与可选的构建标识（cfb2h）。
   *
   * 只做正则取值，不渲染、不缓存整页正文；拿到的令牌仅用于发起本页面的额度请求。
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
   * 在 Stitch 页面里直接读 `window.WIZ_global_data.SNlM0e`；取不到时退回扫内联脚本。
   *
   * 只扫 `<script>` 的文本，不读页面可见正文，也不改动页面。
   * 篡改猴沙箱里 `window` 往往是隔离副本、拿不到页面全局变量，这条分支命中率不高，
   * 真正兜底的是下面的脚本扫描。
   */
  function readPageStitchToken() {
    try {
      const data = window.WIZ_global_data;
      if (data && typeof data.SNlM0e === 'string' && data.SNlM0e) {
        return data.SNlM0e;
      }
    } catch (error) {
      // 页面没暴露 WIZ_global_data：继续走脚本扫描。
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
      // 页面结构异常时按「没读到」处理，缺令牌的那次同步会自己拉一次设置页。
    }

    return '';
  }

  /**
   * 打开对应站点页面时顺手刷新篡改猴私有缓存；缓存只留在扩展存储里，不进入任何请求体。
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
        writeValue(KEY.stitchAt, stitchToken);
      }
    }

    if (isWorkBuddyHost(host)) {
      writeValue(KEY.workbuddyHost, host);
    }
  }

  /* ------------------------------------------------------------ 同步日志 */

  function clampText(value, limit) {
    const text = String(value === undefined || value === null ? '' : value)
      .replace(/\s+/g, ' ')
      .trim();

    return text.length > limit ? text.substring(0, limit) + '…' : text;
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

  /** 追加一条脱敏同步日志（不含凭据与原始响应正文）。 */
  function appendLog(entry) {
    const list = readLogs();
    list.push({
      at: Date.now(),
      provider: clampText(entry.provider, 32),
      trigger: entry.trigger === 'manual' ? 'manual' : 'schedule',
      ok: Boolean(entry.ok),
      message: clampText(entry.message, LOG_MESSAGE_LIMIT),
    });

    writeValue(KEY.logs, JSON.stringify(list.slice(-LOG_LIMIT)));
  }

  function clearLogs() {
    deleteValue(KEY.logs);
  }

  /* ------------------------------------------------------------ 计划轮询 */

  function scheduleNext() {
    if (pollTimer !== null) {
      window.clearTimeout(pollTimer);
    }

    pollTimer = window.setTimeout(() => {
      pollTimer = null;
      void runPoll();
    }, currentPollSeconds() * 1000);
  }

  function setPlanNote(note) {
    writeValue(KEY.lastPlanNote, note);
  }

  function markUnpaired() {
    deleteValue(KEY.token);
    setPlanNote('配对已失效，请在 Pawland 设置页重新配对。');
  }

  function describeError(error) {
    return error && error.message ? String(error.message) : '未知错误';
  }

  /**
   * 单任务的跨标签页租约：同一任务正在被某个标签页抓取时，其他标签页不重复发起。
   *
   * 租约在同步结束（成功或失败）后立刻释放，45 秒只是标签页崩溃、请求悬挂时的兜底过期时间；
   * 否则它就会退化成冷却期，让手动刷新在几十秒内毫无反应。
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
    return String(task.accountId || 'default') + '|' + String(task.provider || '');
  }

  function releaseLease(task) {
    const key = leaseKey(task);
    const map = readMap(KEY.leases);

    if (Object.prototype.hasOwnProperty.call(map, key)) {
      delete map[key];
      writeMap(KEY.leases, map);
    }
  }

  async function runPoll() {
    try {
      if (!document.hidden) {
        await checkPlan(false);
      }
    } catch (error) {
      // 未运行、超时或接口异常一律安静忽略，不在页面上留下任何痕迹。
      setPlanNote('本轮计划检查未完成：' + describeError(error));
    } finally {
      scheduleNext();
    }
  }

  /**
   * 拉取刷新计划并按计划执行同步。
   * @param {boolean} immediate 为 true 时跳过跨标签页节流。
   */
  async function checkPlan(immediate) {
    const token = currentToken();
    if (!token) {
      return;
    }

    const now = Date.now();
    const last = Number(readValue(KEY.lastPlanAt, 0)) || 0;

    // 跨标签页节流：全浏览器每个周期仅查询一次计划。
    if (!immediate && now - last < currentPollSeconds() * 900) {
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
      setPlanNote('Pawland 未运行或端口 ' + port + ' 无响应。');
      return;
    }

    if (response.status === 401) {
      markUnpaired();
      return;
    }

    if (response.status !== 200) {
      setPlanNote('计划接口返回 HTTP ' + response.status + '。');
      return;
    }

    let plan;
    try {
      plan = JSON.parse(response.responseText);
    } catch (error) {
      setPlanNote('计划响应无法解析。');
      return;
    }

    const tasks = plan && Array.isArray(plan.tasks) ? plan.tasks : [];
    const due = tasks.filter((task) => task && task.provider && task.due === true);

    const manual = due.filter((task) => task.manual === true).length;
    const summary = due.length > 0
      ? '本轮派发 ' + due.length + ' 个来源' + (manual > 0 ? '（含 ' + manual + ' 个手动）' : '') + '。'
      : '本轮无待同步来源。';

    setPlanNote('上次计划检查 ' + new Date(now).toLocaleTimeString() + '：' + summary);

    for (let index = 0; index < due.length; index += 1) {
      const task = due[index];
      if (!acquireLease(task)) {
        continue;
      }

      try {
        await syncTask(task, token, port, 'schedule');
      } finally {
        releaseLease(task);
      }
    }
  }

  /** 执行单源同步并记录日志。 */
  async function syncTask(task, token, port, trigger) {
    const provider = String(task.provider || '');
    const accountId = String(task.accountId || 'default');
    let result;

    try {
      if (provider === 'GeminiWeb') {
        result = await syncGemini(token, port, accountId);
      } else if (provider === 'AntigravityWeb') {
        result = await syncAntigravity(token, port, accountId);
      } else if (provider === 'StitchWeb') {
        result = await syncStitch(token, port, accountId);
      } else if (provider === 'WorkBuddy') {
        result = await syncWorkBuddy(token, port, accountId);
      } else if (provider === 'DeepSeekWeb') {
        result = await syncDeepSeek(token, port, accountId);
      } else {
        result = { ok: false, message: '未知来源，已跳过（请升级脚本）。' };
      }
    } catch (error) {
      result = { ok: false, message: '同步失败：' + describeError(error) };
    }

    appendLog({ provider: provider, trigger: trigger, ok: result.ok, message: result.message });
    return result;
  }

  /** 将采集结果推送至本机 Pawland（请求体不含任何凭据）。 */
  async function pushSnapshot(port, token, payload) {
    const body = Object.assign(
      { scriptVersion: SCRIPT_VERSION, fetchedAt: new Date().toISOString() },
      payload
    );

    const response = await request({
      method: 'POST',
      url: bridgeUrl(port, '/v1/bridge/ingest'),
      headers: bridgeHeaders(token, { 'Content-Type': 'application/json' }),
      data: JSON.stringify(body),
      timeout: 15000,
    });

    if (response.status === 401) {
      markUnpaired();
      return { ok: false, message: '配对已失效，请在 Pawland 设置页重新配对。' };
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

  async function syncGemini(token, port, accountId) {
    const accountHint = String(readValue(KEY.accountHint, '') || '');
    let url =
      GEMINI_ORIGIN + GEMINI_PATH +
      '?query_signature=' + encodeURIComponent(GEMINI_SIGNATURE) +
      '&variables=' + encodeURIComponent(GEMINI_VARIABLES);

    if (accountHint) {
      url += '&authuser=' + encodeURIComponent(accountHint);
    }

    const response = await request({
      url: url,
      // Referer 对齐 GeminiWebQuotaProvider.UsagePageUrl：从哔哩哔哩等非 Google 页面跨站调用时，
      // 少了它会被当成来源不明的请求拒掉。
      headers: { Accept: 'application/json', Referer: GEMINI_ORIGIN + '/usage' },
      timeout: 25000,
    });

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'GeminiWeb',
      statusCode: response.status,
      body: response.responseText,
      accountHint: accountHint || null,
    });
  }

  async function syncAntigravity(token, port, accountId) {
    const live = isGoogleHost(location.hostname) ? readSapisid() : '';
    const cached = String(readValue(KEY.sapisid, '') || '');
    const sapisid = live || cached;

    // 页面上的 SAPISID 与缓存不一致说明期间重新登录过：立刻回写，避免常驻在
    // 哔哩哔哩这类非 Google 页面上的标签页一直用已失效的旧值。
    if (live && live !== cached) {
      writeValue(KEY.sapisid, live);
    }

    if (!sapisid) {
      return {
        ok: false,
        message: '未缓存 SAPISID：请先打开一次 antigravity.google.com 或 gemini.google.com。',
      };
    }

    const timestamp = Math.floor(Date.now() / 1000);
    let digest;

    try {
      digest = await sha1Hex(timestamp + ' ' + sapisid + ' ' + ANTIGRAVITY_ORIGIN);
    } catch (error) {
      return { ok: false, message: '当前环境无法计算 SAPISIDHASH：' + describeError(error) };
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
        'x-goog-authuser': '0',
        Origin: ANTIGRAVITY_ORIGIN,
        Authorization: authorization,
      },
      timeout: 25000,
    });

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'AntigravityWeb',
      statusCode: response.status,
      body: response.responseText,
    });
  }

  /**
   * 拉一次 Stitch 设置页，取出 Wiz XSRF 令牌。
   *
   * 拿不到令牌时只回一小段能判定登录失效的标识，不回传整页 HTML：
   * 设置页正文体积大且含有页面内嵌数据，没有必要进入发往 127.0.0.1 的请求体。
   */
  async function fetchStitchAuth() {
    const response = await request({
      url: STITCH_ORIGIN + STITCH_SETTINGS_PATH,
      headers: { Accept: 'text/html,application/xhtml+xml' },
      timeout: 20000,
    });

    const parsed = extractStitchAuth(response.responseText);

    if (response.status === 200 && parsed.token) {
      writeValue(KEY.stitchAt, parsed.token);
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
   * 把「拿不到令牌」的响应压成一小段可判定文本：
   * 登录页只留一个 HTML 标记（Pawland 据此判成登录失效），其余情况留头部片段。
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

  /** 用 Wiz 令牌请求 Stitch 的额度接口；表单是 f.req + at，不需要 SAPISIDHASH。 */
  function postStitchBatch(auth) {
    // bl（构建标识）是 query 参数而不是表单字段；缓存路径上没有它时直接省略。
    const url = auth.bl
      ? STITCH_BATCH_URL + '&bl=' + encodeURIComponent(auth.bl)
      : STITCH_BATCH_URL;

    return request({
      method: 'POST',
      url: url,
      data: 'f.req=' + encodeURIComponent(STITCH_FREQ) + '&at=' + encodeURIComponent(auth.token),
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
        Referer: STITCH_ORIGIN + STITCH_SETTINGS_PATH,
        Accept: '*/*',
      },
      timeout: 25000,
    });
  }

  /**
   * 只有「令牌可能过期」时才值得刷新重试：
   * 400 / 401 / 403，或 2xx 但响应里没有目标 RPC。429 与 5xx 属于站点侧问题，直接透传给 Pawland。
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

  async function syncStitch(token, port, accountId) {
    // Stitch 与 Gemini / Antigravity 共用 Google 登录态，只多一个短命的 Wiz XSRF 令牌。
    const cached = String(readValue(KEY.stitchAt, '') || '');
    const usedCachedToken = Boolean(cached);
    let auth = { token: cached, bl: '', status: 0, body: '' };

    if (!auth.token) {
      auth = await fetchStitchAuth();
    }

    if (!auth.token) {
      // 连设置页都拿不到令牌：把压短后的结果上报，由 Pawland 给出「登录已失效」之类的明确原因。
      return pushSnapshot(port, token, {
        accountId: accountId,
        provider: 'StitchWeb',
        statusCode: auth.status,
        body: auth.body,
      });
    }

    // 刚拉到的令牌不必再「刷新」：只有用缓存令牌失败时才值得重拉一次。
    let response = await postStitchBatch(auth);

    if (usedCachedToken && needsStitchRetry(response)) {
      deleteValue(KEY.stitchAt);
      const refreshed = await fetchStitchAuth();

      response = refreshed.token
        ? await postStitchBatch(refreshed)
        : { status: refreshed.status, responseText: refreshed.body };
    }

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'StitchWeb',
      statusCode: response.status,
      body: response.responseText,
    });
  }

  async function syncWorkBuddy(token, port, accountId) {
    const host = isWorkBuddyHost(location.hostname)
      ? location.hostname
      : String(readValue(KEY.workbuddyHost, '') || WORKBUDDY_DEFAULT_HOST);

    const origin = 'https://' + host;

    const response = await request({
      method: 'POST',
      url: origin + WORKBUDDY_SUMMARY_PATH,
      data: '{}',
      headers: {
        'Content-Type': 'application/json',
        'X-Client-Platform': 'web',
        Origin: origin,
        Referer: origin + WORKBUDDY_REFERER_PATH,
      },
      timeout: 25000,
    });

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'WorkBuddy',
      statusCode: response.status,
      body: response.responseText,
    });
  }

  async function syncDeepSeek(token, port, accountId) {
    const live = location.hostname === DEEPSEEK_HOST ? readDeepSeekToken() : '';
    const cached = String(readValue(KEY.deepseekToken, '') || '');
    const bearer = live || cached;

    // 同 Antigravity：页面令牌变了就回写，重新登录后非本站常驻页不会继续拿旧令牌吃 401。
    if (live && live !== cached) {
      writeValue(KEY.deepseekToken, live);
    }

    if (!bearer) {
      return { ok: false, message: '未缓存 userToken：请先打开一次 platform.deepseek.com。' };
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
      return { ok: false, message: 'DeepSeek 只读接口请求失败，请检查网络后重试。' };
    }

    const statusCode = firstFailureStatus([summary.status, amount.status, cost.status]);

    return pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'DeepSeekWeb',
      statusCode: statusCode,
      summaryBody: summary.responseText,
      amountBody: amount.responseText,
      costBody: cost.responseText,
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
      throw new Error('当前页面不是安全上下文，无法使用 Web Crypto');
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
      setPairState('没有收到配对码。请返回 Pawland 设置页「模型用量」，点击「一键配对」重新打开本页。', 'bad');
      return;
    }

    setPairState('正在与本机 Pawland 配对…', '');

    let response;
    try {
      response = await request({
        method: 'POST',
        url: 'http://127.0.0.1:' + port + '/v1/bridge/pair',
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

    writeValue(KEY.token, payload.token);
    writeValue(KEY.port, Number(payload.port) || Number(port));
    setPlanNote('已配对（脚本 ' + SCRIPT_VERSION + '）。');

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

  const consoleState = {
    port: DEFAULT_PORT,
    paired: false,
    bridgeOk: false,
    bridgeText: '尚未连接',
    accounts: [],
    updateIntervalMinutes: null,
    lastAccountsError: '',
    accountNote: '',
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

  function formatMoment(value, fallback) {
    if (!value) {
      return fallback || '尚未同步';
    }

    const date = new Date(value);
    if (Number.isNaN(date.getTime())) {
      return fallback || '尚未同步';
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
.pw-sub{margin:6px 0 0;font-size:13px;color:var(--pw-muted);}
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
.pw-gap-sm{margin-top:10px;}
.pw-field-desc{margin:0 0 10px;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-controls{display:flex;flex-wrap:wrap;gap:8px;align-items:center;}
.pw-input{width:130px;padding:7px 10px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-input);color:var(--pw-text);font-size:13px;font-family:inherit;}
.pw-input:focus{outline:2px solid var(--pw-accent);outline-offset:1px;}
.pw-btn{padding:7px 14px;border:1px solid var(--pw-line);border-radius:8px;background:var(--pw-input);color:var(--pw-text);font-size:13px;font-family:inherit;cursor:pointer;}
.pw-btn:hover:not(:disabled){border-color:var(--pw-accent);}
.pw-btn:disabled{opacity:.45;cursor:default;}
.pw-btn-primary{border-color:var(--pw-accent);background:var(--pw-accent);color:var(--pw-accent-text);font-weight:600;}
.pw-btn-danger{color:var(--pw-bad);border-color:var(--pw-bad);}
.pw-hint{margin:8px 0 0;font-size:12px;line-height:1.8;color:var(--pw-faint);}
.pw-hint-bad{color:var(--pw-bad);}
.pw-hint-ok{color:var(--pw-ok);}
.pw-badge{display:inline-block;padding:2px 9px;border-radius:999px;border:1px solid var(--pw-line);font-size:11px;color:var(--pw-muted);}
.pw-badge-ok{border-color:var(--pw-ok);color:var(--pw-ok);}
.pw-badge-bad{border-color:var(--pw-bad);color:var(--pw-bad);}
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
.pw-foot{margin:0 0 8px;padding:0 4px;font-size:11px;line-height:1.8;color:var(--pw-faint);}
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
    node.className = 'pw-hint' + (tone === 'bad' ? ' pw-hint-bad' : tone === 'ok' ? ' pw-hint-ok' : '');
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
    consoleState.els.intervalValue = create('span', '', '—');

    body.appendChild(statusRow('配对状态', consoleState.els.pairStatus));
    body.appendChild(statusRow('脚本版本', create('span', '', SCRIPT_VERSION)));
    body.appendChild(statusRow('桥接连接', consoleState.els.bridgeStatus));
    body.appendChild(statusRow('Pawland 更新间隔', consoleState.els.intervalValue));
    section.appendChild(body);

    const pollInput = numberInput(currentPollSeconds(), POLL_MIN_SECONDS, POLL_MAX_SECONDS, 5);
    const pollSave = button('保存', 'pw-btn pw-btn-primary');
    pollSave.addEventListener('click', () => {
      void savePollSeconds(pollInput);
    });

    const pollField = fieldBlock(
      '脚本轮询间隔（秒）',
      '脚本向本机 Pawland 查询同步计划的间隔时间，也决定设置页点击「立即刷新」后的最长等待时间（仅访问本机服务，不会频繁请求 AI 站点）。',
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
    const portHint = hintNode('仅访问本机 127.0.0.1，Cookie 与会话令牌不会离开浏览器。');
    portField.appendChild(portHint);
    section.appendChild(portField);
    consoleState.els.portHint = portHint;

    const clear = button('清除本地配对与缓存', 'pw-btn pw-btn-danger');
    clear.addEventListener('click', clearLocalState);
    const clearField = fieldBlock(
      '清除本地配对与缓存',
      '清除浏览器脚本中保存的配对令牌、站点令牌缓存与同步日志；清除后需返回 Pawland 设置页重新配对。',
      [clear]);
    consoleState.els.clearHint = hintNode('如需同时吊销 Pawland 侧令牌，请在 Pawland 设置页点击「取消配对」。');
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
      void refreshAccounts();
    });
    actions.appendChild(syncAll);
    actions.appendChild(reload);
    head.appendChild(actions);
    section.appendChild(head);

    section.appendChild(create(
      'p',
      'pw-desc',
      '点击同步按钮将直接向对应站点发起只读额度请求并推送至 Pawland，无需等待后台轮询队列。'));

    consoleState.els.accountList = create('div', 'pw-accounts');
    section.appendChild(consoleState.els.accountList);

    consoleState.els.accountNote = hintNode('');
    section.appendChild(consoleState.els.accountNote);

    consoleState.els.syncAll = syncAll;
    return section;
  }

  function buildResidentSection() {
    const section = create('section', 'pw-card');
    section.appendChild(create('h2', 'pw-h2', '常驻网页后台同步与缓存状态'));

    const cacheTitle = create('p', 'pw-field-label', '本地缓存令牌');
    section.appendChild(cacheTitle);

    const cacheTags = create('div', 'pw-tags');
    [
      ['Antigravity · SAPISID', Boolean(readValue(KEY.sapisid, ''))],
      ['DeepSeek · 登录令牌', Boolean(readValue(KEY.deepseekToken, ''))],
      ['Stitch · 设置页令牌', Boolean(readValue(KEY.stitchAt, ''))],
    ].forEach(([label, ready]) => {
      cacheTags.appendChild(create('span', 'pw-badge' + (ready ? ' pw-badge-ok' : ''), label + '：' + (ready ? '已就绪' : '未缓存')));
    });
    section.appendChild(cacheTags);
    section.appendChild(hintNode(
      '缓存仅保存在篡改猴扩展私有存储中，不会发送至 Pawland，也不写入日志；重新登录对应站点后将自动更新。'));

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

    const copyRow = create('div', 'pw-controls pw-gap-sm');
    copyRow.appendChild(copyButton(RESIDENT_SAMPLE, '复制示例 ' + RESIDENT_SAMPLE));

    const copySettings = button('复制设置页地址', 'pw-btn');
    copySettings.addEventListener('click', () => {
      void copyText(settingsMatchPattern(), copySettings);
    });
    copyRow.appendChild(copySettings);
    section.appendChild(copyRow);

    section.appendChild(hintNode(
      '常驻网页仅用于维持脚本后台运行：脚本不读取或修改页面内容，仅在该标签页环境中执行定时同步。'));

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
      '本地最多保留 ' + LOG_LIMIT + ' 条记录，按时间倒序展示最近 ' + LOG_VIEW_LIMIT + ' 条，仅记录时间、来源、触发方式与状态说明。'));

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
        + (consoleState.bridgeOk ? ' pw-badge-ok' : consoleState.lastAccountsError ? ' pw-badge-bad' : '');
    }

    if (els.intervalValue) {
      els.intervalValue.textContent = consoleState.updateIntervalMinutes
        ? '每 ' + consoleState.updateIntervalMinutes + ' 分钟（轮流更新）'
        : '—';
    }

    if (els.subtitle) {
      els.subtitle.textContent = '脚本 ' + SCRIPT_VERSION + ' · ' + (consoleState.paired ? '已配对' : '未配对');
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
      list.appendChild(emptyNode('尚未配对。请返回 Pawland 设置页「模型用量 → 浏览器同步脚本」，点击「一键配对」。'));
      updateAccountButtons();
      return;
    }

    if (consoleState.lastAccountsError) {
      list.appendChild(emptyNode(consoleState.lastAccountsError));
      updateAccountButtons();
      return;
    }

    if (consoleState.accounts.length === 0) {
      list.appendChild(emptyNode('Pawland 尚未接入任何网页来源，请先在设置页点击「添加账号」进行配置。'));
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

  function buildAccountCard(account) {
    const enabled = account.enabled !== false;
    const card = create('article', 'pw-account');

    const top = create('div', 'pw-account-top');
    const info = create('div');

    const name = providerLabel(account.provider)
      + (account.label ? ' · ' + String(account.label) : '');
    info.appendChild(create('p', 'pw-account-name', name));

    const tags = create('div', 'pw-tags');
    tags.appendChild(create('span', 'pw-badge' + (enabled ? ' pw-badge-ok' : ''), enabled ? '已启用' : '已暂停'));
    if (account.succeeded === false) {
      tags.appendChild(create('span', 'pw-badge pw-badge-bad', '同步失败'));
    }

    info.appendChild(tags);
    top.appendChild(info);

    const action = button(enabled ? '立即同步' : '已暂停', 'pw-btn' + (enabled ? ' pw-btn-primary' : ''));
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
  }

  function setAccountNote(text, tone) {
    consoleState.accountNote = text || '';
    setHint(consoleState.els.accountNote, consoleState.accountNote, tone);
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

      const label = providerLabel(entry.provider)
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

  function settingsMatchPattern() {
    return 'http://127.0.0.1:' + consoleState.port + '/settings*';
  }

  async function refreshAccounts() {
    if (!currentToken()) {
      consoleState.paired = false;
      consoleState.accounts = [];
      consoleState.updateIntervalMinutes = null;
      consoleState.bridgeText = '尚未配对';
      consoleState.bridgeOk = false;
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
      consoleState.accounts = [];
      consoleState.lastAccountsError = 'Pawland 未运行或端口 ' + consoleState.port + ' 无响应（' + describeError(error) + '）。';
      consoleState.bridgeText = '连接失败';
      consoleState.bridgeOk = false;
      renderStatus();
      renderAccounts();
      return;
    }

    if (response.status === 401) {
      markUnpaired();
      consoleState.paired = false;
      consoleState.accounts = [];
      consoleState.updateIntervalMinutes = null;
      consoleState.lastAccountsError = '';
      consoleState.bridgeText = '配对已失效';
      consoleState.bridgeOk = false;
      setAccountNote('配对已失效，请返回 Pawland 设置页点击「一键配对」。', 'bad');
      renderStatus();
      renderAccounts();
      return;
    }

    if (response.status !== 200) {
      consoleState.accounts = [];
      consoleState.lastAccountsError = '账号清单返回 HTTP ' + response.status + '。';
      consoleState.bridgeText = '连接异常';
      consoleState.bridgeOk = false;
      renderStatus();
      renderAccounts();
      return;
    }

    let payload;
    try {
      payload = JSON.parse(response.responseText);
    } catch (error) {
      consoleState.accounts = [];
      consoleState.lastAccountsError = '账号清单响应无法解析。';
      renderStatus();
      renderAccounts();
      return;
    }

    consoleState.accounts = payload && Array.isArray(payload.accounts) ? payload.accounts : [];
    const interval = Number(payload && payload.updateIntervalMinutes);
    consoleState.updateIntervalMinutes = Number.isFinite(interval) && interval > 0 ? Math.round(interval) : null;
    consoleState.lastAccountsError = '';
    consoleState.bridgeText = '已连接 127.0.0.1:' + consoleState.port;
    consoleState.bridgeOk = true;

    renderStatus();
    renderAccounts();
  }

  /* ------------------------------------------------------ 设置页：主动操作 */

  /** 保存轮询间隔并立即发起一次计划请求以同步至 Pawland。 */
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
    setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，正在同步至 Pawland…');

    const token = currentToken();
    if (!token) {
      setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒；当前尚未配对，未能同步至 Pawland。', 'bad');
      return;
    }

    try {
      const response = await request({
        url: bridgeUrl(consoleState.port, '/v1/bridge/plan'),
        headers: bridgeHeaders(token, null, value),
        timeout: 8000,
      });

      writeValue(KEY.lastPlanAt, Date.now());

      if (response.status === 401) {
        markUnpaired();
        consoleState.paired = false;
        renderStatus();
        renderAccounts();
        setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，但配对已失效，请重新配对。', 'bad');
        return;
      }

      if (response.status !== 200) {
        setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒；Pawland 返回 HTTP ' + response.status + '，将在下次轮询时自动上报。', 'bad');
        return;
      }

      setHint(consoleState.els.pollHint, '已保存为 ' + value + ' 秒，已同步至 Pawland。', 'ok');
    } catch (error) {
      setHint(
        consoleState.els.pollHint,
        '已保存为 ' + value + ' 秒；Pawland 暂未响应（' + describeError(error) + '），将在下次轮询时自动上报。',
        'bad');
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

    if (value === DEFAULT_PORT) {
      setHint(consoleState.els.portHint, '已保存默认端口 ' + DEFAULT_PORT + '，无需额外配置匹配规则。', 'ok');
      return;
    }

    setHint(
      consoleState.els.portHint,
      '已保存端口 ' + value + '。请确保 Pawland 设置页中的本地桥接端口一致，' +
      '并在篡改猴「包括/排除 → 用户匹配」中添加 http://127.0.0.1:' + value + '/settings* 与 http://127.0.0.1:' + value + '/pair*。',
      'bad');
  }

  function clearLocalState() {
    const confirmed = window.confirm(
      '将清除本地配对令牌、SAPISID、DeepSeek 登录令牌、Stitch 设置页令牌缓存与同步日志。' +
      '清除后需返回 Pawland 设置页重新配对，是否继续？');

    if (!confirmed) {
      return;
    }

    [
      KEY.token,
      KEY.sapisid,
      KEY.accountHint,
      KEY.deepseekToken,
      KEY.workbuddyHost,
      KEY.stitchAt,
      KEY.lastPlanAt,
      KEY.leases,
      KEY.logs,
    ].forEach((key) => deleteValue(key));

    setPlanNote('已清除本地配对与缓存，请在 Pawland 设置页重新配对。');

    consoleState.paired = false;
    consoleState.accounts = [];
    consoleState.updateIntervalMinutes = null;
    consoleState.lastAccountsError = '';
    consoleState.bridgeOk = false;
    consoleState.bridgeText = '尚未配对';

    renderStatus();
    renderAccounts();
    renderLogs();
    setHint(consoleState.els.clearHint, '已清除本地配对与缓存，请返回 Pawland 设置页点击「一键配对」。', 'ok');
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

    consoleState.busy = true;
    if (buttonNode) {
      buttonNode.disabled = true;
      buttonNode.textContent = '同步中…';
    }

    setAccountNote('正在同步 ' + providerLabel(provider) + '…');

    try {
      const result = await syncTask(
        { provider: provider, accountId: account.accountId },
        currentToken(),
        consoleState.port,
        'manual');
      setAccountNote(providerLabel(provider) + '：' + result.message, result.ok ? 'ok' : 'bad');
    } finally {
      consoleState.busy = false;
      renderLogs();
      await refreshAccounts();
    }
  }

  /** 依次同步所有已启用账号。 */
  async function syncAllAccounts(buttonNode) {
    if (consoleState.busy) {
      return;
    }

    const targets = consoleState.accounts.filter((account) => account.enabled !== false && account.provider);
    if (targets.length === 0) {
      setAccountNote('没有可同步的账号。', 'bad');
      return;
    }

    consoleState.busy = true;
    if (buttonNode) {
      buttonNode.disabled = true;
    }

    try {
      for (let index = 0; index < targets.length; index += 1) {
        const account = targets[index];
        setAccountNote('正在同步 ' + providerLabel(account.provider) + '（' + (index + 1) + '/' + targets.length + '）…');
        await syncTask(
          { provider: account.provider, accountId: account.accountId },
          currentToken(),
          consoleState.port,
          'manual');
      }

      setAccountNote('已完成 ' + targets.length + ' 个账号的主动同步。', 'ok');
    } finally {
      consoleState.busy = false;
      if (buttonNode) {
        buttonNode.textContent = '全部立即同步';
      }

      renderLogs();
      await refreshAccounts();
    }
  }

  async function copyText(text, buttonNode) {
    let ok = false;

    try {
      if (navigator.clipboard && navigator.clipboard.writeText) {
        await navigator.clipboard.writeText(text);
        ok = true;
      }
    } catch (error) {
      ok = false;
    }

    if (!ok) {
      try {
        const holder = document.createElement('textarea');
        holder.value = text;
        holder.setAttribute('readonly', 'readonly');
        holder.style.position = 'fixed';
        holder.style.opacity = '0';
        document.body.appendChild(holder);
        holder.select();
        ok = document.execCommand('copy');
        document.body.removeChild(holder);
      } catch (error) {
        ok = false;
      }
    }

    const original = buttonNode.textContent;
    buttonNode.textContent = ok ? '已复制' : '复制失败';
    window.setTimeout(() => {
      buttonNode.textContent = original;
    }, 1500);
  }

  function copyButton(text, label) {
    const node = button(label, 'pw-btn');
    node.addEventListener('click', () => {
      void copyText(text, node);
    });
    return node;
  }

  /* ------------------------------------------------------ 设置页：装载 */

  /** 接管 /settings 壳页并渲染脚本设置界面（不启动后台定时轮询）。 */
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
    header.appendChild(create('h1', 'pw-title', 'Pawland 额度同步'));
    consoleState.els.subtitle = create('p', 'pw-sub', '脚本 ' + SCRIPT_VERSION);
    header.appendChild(consoleState.els.subtitle);
    root.appendChild(header);

    root.appendChild(buildConnectionSection());
    root.appendChild(buildAccountsSection());
    root.appendChild(buildResidentSection());
    root.appendChild(buildLogSection());

    root.appendChild(create(
      'p',
      'pw-foot',
      '本页由本机 Pawland 服务提供并由篡改猴脚本渲染，仅监听 127.0.0.1；页面与日志均不包含 Cookie、配对令牌或站点令牌原文。'));

    document.title = 'Pawland 额度同步 · 脚本设置';

    renderStatus();
    renderAccounts();
    renderLogs();
    void refreshAccounts();
  }

  /* ---------------------------------------------------------------- 菜单 */

  function openSettingsConsole() {
    const url = 'http://127.0.0.1:' + currentPort() + '/settings';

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
   * 排一轮延迟后的首次轮询；已经有一轮排队时不重复安排。
   * 配对前就打开的标签页配对后靠它接上轮询，不必按 F5。
   */
  function startPolling() {
    if (pollTimer !== null) {
      return;
    }

    pollTimer = window.setTimeout(() => {
      pollTimer = null;
      void runPoll();
    }, START_DELAY_MS);
  }

  function start() {
    if (isPairPage()) {
      void runPairing();
      return;
    }

    if (isSettingsPage()) {
      renderSettingsConsole(document.getElementById('pawland-settings-root'));
      return;
    }

    try {
      cacheSiteCredentials();
    } catch (error) {
      // 页面结构异常时不影响轮询：缓存只是可选的加速项。
    }

    // 监听放在「未配对直接返回」之前：配对前就开着的 AI 页或常驻页，配对后切回前台
    // 时也能自己接上轮询，不需要用户手动刷新。
    document.addEventListener('visibilitychange', () => {
      if (document.hidden || !currentToken()) {
        return;
      }

      if (pollTimer === null) {
        startPolling();
        return;
      }

      const last = Number(readValue(KEY.lastPlanAt, 0)) || 0;
      if (Date.now() - last >= currentPollSeconds() * 900) {
        void runPoll();
      }
    });

    if (!currentToken()) {
      // 未配对时静默：不轮询、不发任何请求，只保留菜单入口供用户查看与配对。
      return;
    }

    startPolling();
  }

  registerMenus();
  start();
})();
