// ==UserScript==
// @name         Pawland 额度同步桥接
// @namespace    https://github.com/Sunhelter/Pawland
// @version      0.2.0
// @description  在浏览器内按需采集已登录站点的 AI 额度并推送到 Pawland 灵动岛。Cookie 与会话令牌不离开浏览器。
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
// ==/UserScript==

/*
 * 工作方式（ADR-0008）
 *
 * 1. 每分钟向本机 Pawland 询问「这一轮该刷谁」：GET http://127.0.0.1:<port>/v1/bridge/plan。
 *    计划由 Pawland 生成，脚本不自己决定刷新节奏，也不硬编码任何定时刷新。
 * 2. 只对 due === true 的来源发起只读接口请求，把原始响应正文与状态码推回 POST /v1/bridge/ingest，
 *    解析全部在 Pawland 侧完成，脚本不解释额度数据。
 * 3. Cookie、SAPISID、localStorage.userToken 与 Stitch 设置页令牌只用于向各自站点发起请求，
 *    绝不写入发往 127.0.0.1 的请求体，也不经由本脚本输出到控制台。
 * 4. 运行逻辑不绑定域名：用户可在篡改猴扩展的「用户匹配」里加上自己常开的网页，
 *    这样即使一天没打开 AI 站点，也能在该网页标签页里按需同步。
 * 5. Stitch 与 Gemini / Antigravity 共享同一个 Google 登录态：缺令牌时脚本自己拉一次设置页、
 *    取 Wiz XSRF 令牌（SNlM0e）后请求额度接口；遇到 400 / 401 / 403 会刷新令牌并最多重试一次。
 */
(() => {
  'use strict';

  // 优先读扩展里登记的真实版本，避免 @version 升了这里忘了改，把旧版本上报给 Pawland。
  const SCRIPT_VERSION = (() => {
    try {
      const info = typeof GM_info !== 'undefined' ? GM_info : null;
      const version = info && info.script ? info.script.version : '';
      return String(version || '0.2.0');
    } catch (error) {
      return '0.2.0';
    }
  })();
  const DEFAULT_PORT = 19820;
  const TOKEN_HEADER = 'X-Pawland-Token';
  const POLL_FALLBACK_SECONDS = 60;
  const START_DELAY_MS = 1500;
  const LEASE_MS = 45000;

  // 篡改猴扩展私有存储的键名；任何一项都不写入页面存储，也不进日志。
  const KEY = {
    token: 'pawland.token',
    port: 'pawland.port',
    sapisid: 'pawland.sapisid',
    accountHint: 'pawland.accountHint',
    deepseekToken: 'pawland.deepseekToken',
    workbuddyHost: 'pawland.workbuddyHost',
    stitchAt: 'pawland.stitchAt',
    lastPlanAt: 'pawland.lastPlanAt',
    lastPlanNote: 'pawland.lastPlanNote',
    leases: 'pawland.leases',
    statuses: 'pawland.statuses',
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

  const PROVIDER_NAMES = ['GeminiWeb', 'AntigravityWeb', 'StitchWeb', 'WorkBuddy', 'DeepSeekWeb'];

  let pollSeconds = POLL_FALLBACK_SECONDS;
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
    return Number.isInteger(value) && value > 0 && value < 65536 ? value : DEFAULT_PORT;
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

  function bridgeHeaders(token, extra) {
    const headers = Object.assign({ Accept: 'application/json' }, extra || {});
    headers[TOKEN_HEADER] = token;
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

  /* ------------------------------------------------------------ 计划轮询 */

  function scheduleNext() {
    if (pollTimer !== null) {
      window.clearTimeout(pollTimer);
    }

    pollTimer = window.setTimeout(() => {
      pollTimer = null;
      void runPoll();
    }, Math.max(15, pollSeconds) * 1000);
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

  function recordStatus(provider, message) {
    const map = readMap(KEY.statuses);
    map[provider] = { message: String(message || ''), at: Date.now() };
    writeMap(KEY.statuses, map);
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
   * 拉取计划并按需同步。额度刷新只有这一个入口：脚本自己从不直接刷任何来源，
   * 一律按服务端计划下发的内容执行（常规任务至多一条 + 设置页手动排队的若干条）。
   * @param {boolean} immediate 为 true 时跳过跨标签页节流，立刻请求一次（菜单「立即同步」）。
   */
  async function checkPlan(immediate) {
    const token = currentToken();
    if (!token) {
      return;
    }

    const now = Date.now();
    const last = Number(readValue(KEY.lastPlanAt, 0)) || 0;

    // 多开标签页时全浏览器每分钟只查询一次计划；菜单「立即同步」不受这个窗口限制。
    if (!immediate && now - last < Math.max(15, pollSeconds) * 900) {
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

    if (plan && Number(plan.pollIntervalSeconds) >= 15) {
      pollSeconds = Number(plan.pollIntervalSeconds);
    }

    const tasks = plan && Array.isArray(plan.tasks) ? plan.tasks : [];
    const due = tasks.filter((task) => task && task.provider && task.due === true);

    // 常规任务至多一条，其后可能跟若干条设置页手动排队的任务；拿不到任务时只说「本轮无待同步来源」，
    // 不能报「0 个已启用来源」，否则看起来像 Pawland 里把来源全关了。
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
        await syncTask(task, token, port);
      } finally {
        // 同步一结束就交还租约：下一次手动刷新或下一轮计划不必再等 45 秒。
        releaseLease(task);
      }
    }
  }

  async function syncTask(task, token, port) {
    const provider = String(task.provider || '');
    const accountId = String(task.accountId || 'default');

    try {
      if (provider === 'GeminiWeb') {
        await syncGemini(token, port, accountId);
      } else if (provider === 'AntigravityWeb') {
        await syncAntigravity(token, port, accountId);
      } else if (provider === 'StitchWeb') {
        await syncStitch(token, port, accountId);
      } else if (provider === 'WorkBuddy') {
        await syncWorkBuddy(token, port, accountId);
      } else if (provider === 'DeepSeekWeb') {
        await syncDeepSeek(token, port, accountId);
      } else {
        recordStatus(provider, '未知来源，已跳过（请升级脚本）。');
      }
    } catch (error) {
      recordStatus(provider, '同步失败：' + describeError(error));
    }
  }

  /**
   * 把一次采集结果推回 Pawland。请求体只含原始响应正文与状态码，不含任何凭据。
   */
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
      return '配对已失效，请重新配对。';
    }

    try {
      const parsed = JSON.parse(response.responseText);
      if (parsed && typeof parsed.message === 'string' && parsed.message) {
        return parsed.message;
      }
    } catch (error) {
      // 响应不是 JSON 时退回状态码。
    }

    return 'HTTP ' + response.status;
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

    const message = await pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'GeminiWeb',
      statusCode: response.status,
      body: response.responseText,
      accountHint: accountHint || null,
    });

    recordStatus('GeminiWeb', message);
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
      recordStatus('AntigravityWeb', '未缓存 SAPISID：请先打开一次 antigravity.google.com 或 gemini.google.com。');
      return;
    }

    const timestamp = Math.floor(Date.now() / 1000);
    let digest;

    try {
      digest = await sha1Hex(timestamp + ' ' + sapisid + ' ' + ANTIGRAVITY_ORIGIN);
    } catch (error) {
      recordStatus('AntigravityWeb', '当前环境无法计算 SAPISIDHASH：' + describeError(error));
      return;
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

    const message = await pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'AntigravityWeb',
      statusCode: response.status,
      body: response.responseText,
    });

    recordStatus('AntigravityWeb', message);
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
      const message = await pushSnapshot(port, token, {
        accountId: accountId,
        provider: 'StitchWeb',
        statusCode: auth.status,
        body: auth.body,
      });

      recordStatus('StitchWeb', message);
      return;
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

    const message = await pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'StitchWeb',
      statusCode: response.status,
      body: response.responseText,
    });

    recordStatus('StitchWeb', message);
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

    const message = await pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'WorkBuddy',
      statusCode: response.status,
      body: response.responseText,
    });

    recordStatus('WorkBuddy', message);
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
      recordStatus('DeepSeekWeb', '未缓存 userToken：请先打开一次 platform.deepseek.com。');
      return;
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
      recordStatus('DeepSeekWeb', 'DeepSeek 只读接口请求失败，请检查网络后重试。');
      return;
    }

    const statusCode = firstFailureStatus([summary.status, amount.status, cost.status]);

    const message = await pushSnapshot(port, token, {
      accountId: accountId,
      provider: 'DeepSeekWeb',
      statusCode: statusCode,
      summaryBody: summary.responseText,
      amountBody: amount.responseText,
      costBody: cost.responseText,
    });

    recordStatus('DeepSeekWeb', message);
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
      setPairState('没有收到配对码。请回到 Pawland 设置页，点击「一键配对脚本」重新打开本页。', 'bad');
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
        '配对失败（HTTP ' + response.status + '）：配对码可能已过期或已被使用，请回 Pawland 设置页重新生成。',
        'bad'
      );
      return;
    }

    let payload;
    try {
      payload = JSON.parse(response.responseText);
    } catch (error) {
      setPairState('配对响应无法解析，请回 Pawland 设置页重试。', 'bad');
      return;
    }

    if (!payload || typeof payload.token !== 'string' || !payload.token) {
      setPairState('配对响应缺少令牌，请回 Pawland 设置页重试。', 'bad');
      return;
    }

    writeValue(KEY.token, payload.token);
    writeValue(KEY.port, Number(payload.port) || Number(port));
    setPlanNote('已配对（脚本 ' + SCRIPT_VERSION + '）。');

    const version = payload.appVersion ? '，Pawland ' + payload.appVersion : '';
    setPairState(
      '配对成功（脚本 ' + SCRIPT_VERSION + version + '）。可以关闭本页：之后脚本会在后台按需同步额度。',
      'ok'
    );
  }

  /* ---------------------------------------------------------------- 菜单 */

  function formatTime(timestamp) {
    const value = Number(timestamp);
    return value > 0 ? new Date(value).toLocaleString() : '从未';
  }

  function buildStatusReport() {
    const token = currentToken();
    const port = currentPort();
    const statuses = readMap(KEY.statuses);
    const sapisidReady = Boolean(readValue(KEY.sapisid, ''));
    const deepSeekReady = Boolean(readValue(KEY.deepseekToken, ''));
    const stitchReady = Boolean(readValue(KEY.stitchAt, ''));

    const lines = [
      'Pawland 额度同步脚本 ' + SCRIPT_VERSION,
      '配对状态：' + (token ? '已配对' : '未配对（请在 Pawland 设置页点击「一键配对脚本」）'),
      '本地端口：' + port,
      '上次计划检查：' + formatTime(readValue(KEY.lastPlanAt, 0)),
      '最近结果：' + String(readValue(KEY.lastPlanNote, '暂无') || '暂无'),
      '',
      '各来源最近一次同步：',
    ];

    PROVIDER_NAMES.forEach((name) => {
      const entry = statuses[name];
      const suffix = entry && entry.at ? '（' + formatTime(entry.at) + '）' : '';
      lines.push('  ' + name + '：' + (entry && entry.message ? entry.message + suffix : '尚无记录'));
    });

    lines.push('');
    lines.push('Antigravity 需要先打开一次 antigravity.google.com 或 gemini.google.com：' + (sapisidReady ? '已缓存 SAPISID' : '尚未缓存'));
    lines.push('DeepSeek 需要先打开一次 platform.deepseek.com：' + (deepSeekReady ? '已缓存登录令牌' : '尚未缓存'));
    lines.push('Stitch 与 Gemini / Antigravity 共享 Google 登录态：' + (stitchReady ? '已缓存设置页令牌' : '首次同步时自动获取（需该 Google 账号已开通 Stitch）'));
    lines.push('');
    lines.push('常驻站点（可选）：在篡改猴扩展里打开「设置 → 包括/排除 → 用户匹配」，');
    lines.push('添加自己每天都会开着的网页（例如 https://www.bilibili.com/*），');
    lines.push('脚本就会在那个页面里按需同步，不必一直挂着 AI 站点。脚本升级不会覆盖这个列表。');

    return lines.join('\n');
  }

  function promptPort() {
    const input = window.prompt(
      '本地桥接端口（需与 Pawland 设置页的「桥接端口」一致，默认 19820）',
      String(currentPort())
    );

    if (input === null) {
      return;
    }

    const value = Number(String(input).trim());
    if (!Number.isInteger(value) || value < 1024 || value > 65535) {
      window.alert('端口必须是 1024 到 65535 之间的整数。');
      return;
    }

    writeValue(KEY.port, value);
    window.alert('已保存端口 ' + value + '。若配对页端口也变了，请在篡改猴里补一条 http://127.0.0.1:' + value + '/pair* 的用户匹配。');
  }

  function clearPairing() {
    const confirmed = window.confirm(
      '将清除本地配对令牌、SAPISID、DeepSeek 登录令牌、Stitch 设置页令牌缓存与同步状态。清除后需要重新配对，确定继续？'
    );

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
      KEY.lastPlanNote,
      KEY.leases,
      KEY.statuses,
    ].forEach((key) => deleteValue(key));

    window.alert('已清除本地配对与缓存。请在 Pawland 设置页重新点击「一键配对脚本」。');
  }

  function registerMenus() {
    GM_registerMenuCommand('立即同步', () => {
      if (!currentToken()) {
        window.alert('尚未配对，请先在 Pawland 设置页点击「一键配对脚本」。');
        return;
      }

      // 只立刻问一次计划：刷哪些来源由 Pawland 决定，脚本不自行挑选。
      void checkPlan(true);
    });

    GM_registerMenuCommand('查看同步状态与常驻站点指引', () => {
      window.alert(buildStatusReport());
    });

    GM_registerMenuCommand('设置本地端口', promptPort);
    GM_registerMenuCommand('清除本地配对与缓存', clearPairing);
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
      if (Date.now() - last >= Math.max(15, pollSeconds) * 900) {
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
