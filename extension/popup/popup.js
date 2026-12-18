// Pawland 浏览器同步扩展控制面板脚本：全部界面元素均经原生 DOM API 构建。

const PORT_MIN = 1024;
const PORT_MAX = 65535;
const DEFAULT_PORT = 19820;
const POLL_MIN_SECONDS = 30;
const POLL_MAX_SECONDS = 600;
const POLL_DEFAULT_SECONDS = 30;
const LOG_LIMIT = 30;
const LOG_VIEW_LIMIT = 20;
const MAX_AVATAR_URL_LENGTH = 512;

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

const MANIFEST_VERSION = (() => {
  try {
    return typeof chrome !== 'undefined'
      && chrome.runtime
      && typeof chrome.runtime.getManifest === 'function'
      ? String(chrome.runtime.getManifest().version || '')
      : '';
  } catch (error) {
    return '';
  }
})();

let accountsRequestSeq = 0;

const state = {
  paired: false,
  port: DEFAULT_PORT,
  pollSeconds: POLL_DEFAULT_SECONDS,
  version: MANIFEST_VERSION,
  bridgeOk: false,
  bridgeTone: '',
  bridgeText: '尚未连接',
  updateIntervalMinutes: null,
  accounts: [],
  lastAccountsError: '',
  discoveredGoogleAccounts: [],
  logs: [],
  busy: false,
  els: {},
};

/* ---------------------------------------------------------------- DOM 辅助 */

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

function createButton(label, className) {
  const node = document.createElement('button');
  node.type = 'button';
  node.className = className || 'pw-btn';
  node.textContent = label;
  return node;
}

function createNumberInput(value, min, max, step) {
  const input = document.createElement('input');
  input.type = 'number';
  input.className = 'pw-input';
  input.min = String(min);
  input.max = String(max);
  input.step = String(step || 1);
  input.value = String(value);
  return input;
}

function clearChildren(node) {
  while (node && node.firstChild) {
    node.removeChild(node.firstChild);
  }
}

function setHint(node, text, tone) {
  if (!node) {
    return;
  }

  node.textContent = text || '';
  node.className = 'pw-hint' + (
    tone === 'ok'
      ? ' pw-hint-ok'
      : tone === 'bad'
        ? ' pw-hint-bad'
        : tone === 'warn'
          ? ' pw-hint-warn'
          : ''
  );
}

function providerLabel(name) {
  return PROVIDER_LABELS[name] || String(name || '未知来源');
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

function createAvatarImage(url, className) {
  const safeUrl = sanitizeAvatarUrl(url);
  if (!safeUrl) {
    return null;
  }

  const img = document.createElement('img');
  img.className = className;
  img.src = safeUrl;
  img.alt = '';
  img.loading = 'lazy';
  img.referrerPolicy = 'no-referrer';
  img.addEventListener('error', () => {
    img.remove();
  });
  return img;
}

function resolveAccountAvatarUrl(account) {
  const direct = sanitizeAvatarUrl(account && account.avatarUrl);
  if (direct) {
    return direct;
  }

  if (!account || !GOOGLE_PROVIDERS.has(account.provider)) {
    return '';
  }

  const hint = typeof account.accountHint === 'string'
    ? account.accountHint.trim().toLowerCase()
    : '';
  if (!hint) {
    return '';
  }

  const matched = state.discoveredGoogleAccounts.find(
    (item) => item && typeof item.email === 'string' && item.email.trim().toLowerCase() === hint
  );
  return matched ? sanitizeAvatarUrl(matched.avatarUrl) : '';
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

function formatTime(value) {
  const date = new Date(Number(value));
  if (Number.isNaN(date.getTime())) {
    return '--:--:--';
  }

  return date.toLocaleTimeString();
}

async function sendMessage(payload) {
  return chrome.runtime.sendMessage(payload);
}

/* -------------------------------------------------------------- 分区构建 */

function buildHeader() {
  const header = create('header', 'pw-header');
  const brand = create('div', 'pw-brand');

  const logo = document.createElement('img');
  logo.className = 'pw-logo';
  logo.src = '../icons/icon-32.png';
  logo.alt = 'Pawland';
  brand.appendChild(logo);
  brand.appendChild(create('h1', 'pw-title', 'Pawland 额度同步'));

  const versionBadge = create('span', 'pw-badge', state.version ? 'v' + state.version : '');
  state.els.versionBadge = versionBadge;

  header.appendChild(brand);
  header.appendChild(versionBadge);
  return header;
}

function statusRow(label, valueNode) {
  const row = create('div', 'pw-row');
  row.appendChild(create('span', 'pw-row-label', label));

  const value = create('div', 'pw-row-value');
  value.appendChild(valueNode);
  row.appendChild(value);
  return row;
}

function buildConnectionSection() {
  const section = create('section', 'pw-card');
  const head = create('div', 'pw-section-head');
  head.appendChild(create('h2', 'pw-h2', '连接与基础设置'));
  section.appendChild(head);

  const rows = create('div', 'pw-rows');
  state.els.pairStatus = create('span', 'pw-badge', '未配对');
  state.els.bridgeStatus = create('span', 'pw-badge', '尚未连接');
  state.els.intervalValue = create('span', '', '—');

  rows.appendChild(statusRow('配对状态', state.els.pairStatus));
  rows.appendChild(statusRow('桥接连接', state.els.bridgeStatus));
  rows.appendChild(statusRow('Pawland 更新间隔', state.els.intervalValue));
  section.appendChild(rows);

  const settings = create('div', 'pw-settings-grid');

  // 轮询间隔（30–600 秒）
  const pollField = create('div', 'pw-field');
  const pollRow = create('div', 'pw-field-row');
  pollRow.appendChild(create('label', 'pw-field-label', '轮询间隔（30–600 秒）'));
  const pollControls = create('div', 'pw-controls');
  const pollInput = createNumberInput(state.pollSeconds, POLL_MIN_SECONDS, POLL_MAX_SECONDS, 5);
  const pollSave = createButton('保存', 'pw-btn pw-btn-primary');
  pollSave.addEventListener('click', () => {
    void savePollSeconds(pollInput);
  });
  pollControls.appendChild(pollInput);
  pollControls.appendChild(pollSave);
  pollRow.appendChild(pollControls);
  pollField.appendChild(pollRow);
  const pollHint = create('p', 'pw-hint', '');
  pollField.appendChild(pollHint);
  settings.appendChild(pollField);

  state.els.pollInput = pollInput;
  state.els.pollSave = pollSave;
  state.els.pollHint = pollHint;

  // 本地桥接端口
  const portField = create('div', 'pw-field');
  const portRow = create('div', 'pw-field-row');
  portRow.appendChild(create('label', 'pw-field-label', '本地桥接端口'));
  const portControls = create('div', 'pw-controls');
  const portInput = createNumberInput(state.port, PORT_MIN, PORT_MAX, 1);
  const portSave = createButton('保存', 'pw-btn pw-btn-primary');
  portSave.addEventListener('click', () => {
    void savePort(portInput);
  });
  portControls.appendChild(portInput);
  portControls.appendChild(portSave);
  portRow.appendChild(portControls);
  portField.appendChild(portRow);
  const portHint = create('p', 'pw-hint', '');
  portField.appendChild(portHint);
  settings.appendChild(portField);

  state.els.portInput = portInput;
  state.els.portSave = portSave;
  state.els.portHint = portHint;

  // 清理无效缓存
  const cacheField = create('div', 'pw-field');
  const cacheRow = create('div', 'pw-field-row');
  cacheRow.appendChild(create('span', 'pw-field-label', '本地站点缓存'));
  const clearCacheButton = createButton('清理无效缓存', 'pw-btn');
  clearCacheButton.addEventListener('click', () => {
    void clearStaleCache();
  });
  cacheRow.appendChild(clearCacheButton);
  cacheField.appendChild(cacheRow);
  const cacheHint = create('p', 'pw-hint', '');
  cacheField.appendChild(cacheHint);
  settings.appendChild(cacheField);

  state.els.clearCacheButton = clearCacheButton;
  state.els.cacheHint = cacheHint;

  section.appendChild(settings);
  return section;
}

function buildGoogleSection() {
  const section = create('section', 'pw-card');

  const head = create('div', 'pw-section-head');
  head.appendChild(create('h2', 'pw-h2', '已发现的浏览器 Google 账号'));

  const refreshGoogleButton = createButton('刷新检测', 'pw-btn');
  refreshGoogleButton.addEventListener('click', () => {
    void refreshGoogleAccounts();
  });
  head.appendChild(refreshGoogleButton);
  section.appendChild(head);

  const list = create('div', 'pw-list');
  const note = create('p', 'pw-hint', '');
  section.appendChild(list);
  section.appendChild(note);

  state.els.googleList = list;
  state.els.googleNote = note;
  state.els.refreshGoogleButton = refreshGoogleButton;
  return section;
}

function buildAccountsSection() {
  const section = create('section', 'pw-card');

  const head = create('div', 'pw-section-head');
  head.appendChild(create('h2', 'pw-h2', '已接入账号与主动同步'));

  const actions = create('div', 'pw-actions');
  const syncAllButton = createButton('全部立即同步', 'pw-btn');
  syncAllButton.addEventListener('click', () => {
    void syncAllAccounts();
  });
  const reloadButton = createButton('刷新状态', 'pw-btn');
  reloadButton.addEventListener('click', () => {
    void refreshAccounts(false);
  });
  actions.appendChild(syncAllButton);
  actions.appendChild(reloadButton);
  head.appendChild(actions);
  section.appendChild(head);

  const list = create('div', 'pw-list');
  const note = create('p', 'pw-hint', '');
  section.appendChild(list);
  section.appendChild(note);

  state.els.accountList = list;
  state.els.accountNote = note;
  state.els.syncAllButton = syncAllButton;
  state.els.reloadButton = reloadButton;
  return section;
}

function buildLogSection() {
  const section = create('section', 'pw-card');

  const head = create('div', 'pw-section-head');
  head.appendChild(create('h2', 'pw-h2', '最近同步日志'));

  const clearLogsButton = createButton('清空日志', 'pw-btn');
  clearLogsButton.addEventListener('click', () => {
    void clearLogs();
  });
  head.appendChild(clearLogsButton);
  section.appendChild(head);

  section.appendChild(create(
    'p',
    'pw-desc',
    '保留最近 ' + LOG_LIMIT + ' 条，倒序显示最近 ' + LOG_VIEW_LIMIT + ' 条'
  ));

  const list = create('div', 'pw-logs');
  section.appendChild(list);

  state.els.logList = list;
  state.els.clearLogsButton = clearLogsButton;
  return section;
}

/* -------------------------------------------------------------- 界面渲染 */

function renderStatus() {
  const els = state.els;

  if (els.versionBadge) {
    els.versionBadge.textContent = state.version ? 'v' + state.version : '';
  }

  if (els.pairStatus) {
    els.pairStatus.textContent = state.paired ? '已配对' : '未配对';
    els.pairStatus.className = 'pw-badge' + (state.paired ? ' pw-badge-ok' : '');
  }

  if (els.bridgeStatus) {
    els.bridgeStatus.textContent = state.bridgeText;
    els.bridgeStatus.className = 'pw-badge' + (
      state.bridgeTone === 'ok'
        ? ' pw-badge-ok'
        : state.bridgeTone === 'bad'
          ? ' pw-badge-bad'
          : state.bridgeTone === 'warn'
            ? ' pw-badge-warn'
            : ''
    );
  }

  if (els.intervalValue) {
    els.intervalValue.textContent = state.updateIntervalMinutes
      ? '每 ' + state.updateIntervalMinutes + ' 分钟（轮流更新）'
      : '—';
  }
}

function renderGoogleAccounts() {
  const list = state.els.googleList;
  if (!list) {
    return;
  }

  clearChildren(list);

  if (state.discoveredGoogleAccounts.length === 0) {
    list.appendChild(create('p', 'pw-empty', '未检测到已登录的 Google 账号。'));
    return;
  }

  state.discoveredGoogleAccounts.forEach((account) => {
    const row = create('div', 'pw-google-item');
    const avatar = createAvatarImage(account.avatarUrl, 'pw-google-avatar');
    if (avatar) {
      row.appendChild(avatar);
    }

    const email = String(account.email || '').trim();
    const displayName = String(account.displayName || '').trim();
    const info = create('div', 'pw-google-info');
    info.appendChild(create(
      'span',
      'pw-google-email',
      email || displayName || '未提供邮箱'
    ));
    if (displayName && email) {
      info.appendChild(create('span', 'pw-google-name', displayName));
    }

    row.appendChild(info);

    if (account.authUserIndex === 0) {
      row.appendChild(create('span', 'pw-badge pw-badge-ok', '默认'));
    }

    list.appendChild(row);
  });
}

function buildAccountCard(account) {
  const enabled = account.enabled !== false;
  const card = create('article', 'pw-account');

  const top = create('div', 'pw-account-top');
  const info = create('div', 'pw-account-info');

  const titleRow = create('div', 'pw-account-title-row');
  const avatar = createAvatarImage(resolveAccountAvatarUrl(account), 'pw-account-avatar');
  if (avatar) {
    titleRow.appendChild(avatar);
  }

  const name = providerLabel(account.provider)
    + (account.label ? ' · ' + String(account.label) : '');
  titleRow.appendChild(create('p', 'pw-account-name', name));
  info.appendChild(titleRow);

  const tags = create('div', 'pw-tags');
  tags.appendChild(create(
    'span',
    'pw-badge' + (enabled ? ' pw-badge-ok' : ''),
    enabled ? '已启用' : '已暂停'
  ));

  const accountHint = String(account.accountHint || '').trim();
  if (accountHint) {
    const hintBadge = create('span', 'pw-badge pw-badge-email', accountHint);
    hintBadge.title = accountHint;
    tags.appendChild(hintBadge);
  }

  if (account.succeeded === false) {
    tags.appendChild(create('span', 'pw-badge pw-badge-bad', '同步失败'));
  }

  info.appendChild(tags);
  top.appendChild(info);

  const actions = create('div', 'pw-account-actions');

  if (account.succeeded === false) {
    const reauthButton = createButton('重新登录', 'pw-btn');
    reauthButton.dataset.action = 'reauth';
    reauthButton.disabled = state.busy;
    reauthButton.addEventListener('click', () => {
      void reauthAccount(account, reauthButton);
    });
    actions.appendChild(reauthButton);
  }

  const action = createButton(
    enabled ? '立即同步' : '已暂停',
    'pw-btn' + (enabled ? ' pw-btn-primary' : '')
  );
  action.dataset.action = 'sync';
  action.dataset.enabled = enabled ? '1' : '0';
  action.disabled = !enabled || state.busy;
  action.addEventListener('click', () => {
    void syncSingleAccount(account, action);
  });
  actions.appendChild(action);
  top.appendChild(actions);
  card.appendChild(top);

  const summary = String(account.summary || '').trim();
  if (summary) {
    card.appendChild(create('p', 'pw-account-meta', '当前额度：' + summary));
  }

  card.appendChild(create(
    'p',
    'pw-account-meta',
    '最近同步：' + formatMoment(account.lastSyncAt)
  ));

  const error = String(account.errorMessage || '').trim();
  if (error) {
    card.appendChild(create('p', 'pw-hint pw-hint-bad', error));
  }

  return card;
}

function renderAccounts() {
  const list = state.els.accountList;
  if (!list) {
    return;
  }

  clearChildren(list);

  if (!state.paired) {
    list.appendChild(create('p', 'pw-empty', '尚未配对，请返回 Pawland 设置页「模型用量」点击「一键配对」。'));
    updateButtons();
    return;
  }

  if (state.lastAccountsError) {
    list.appendChild(create('p', 'pw-empty', state.lastAccountsError));
    updateButtons();
    return;
  }

  if (state.accounts.length === 0) {
    list.appendChild(create('p', 'pw-empty', 'Pawland 尚未接入任何网页来源，请先在设置页添加账号。'));
    updateButtons();
    return;
  }

  state.accounts.forEach((account) => {
    list.appendChild(buildAccountCard(account));
  });

  updateButtons();
}

function renderLogs() {
  const list = state.els.logList;
  if (!list) {
    return;
  }

  clearChildren(list);

  const entries = (Array.isArray(state.logs) ? state.logs : [])
    .slice(-LOG_VIEW_LIMIT)
    .reverse();

  if (entries.length === 0) {
    list.appendChild(create('p', 'pw-empty', '暂无同步记录。'));
    return;
  }

  entries.forEach((entry) => {
    const row = create('div', 'pw-log');
    row.appendChild(create('span', 'pw-log-time', formatTime(entry.at)));
    row.appendChild(create('span', entry.ok ? 'pw-log-ok' : 'pw-log-bad', entry.ok ? '成功' : '失败'));

    const labelPart = entry.label ? '（' + entry.label + '）' : '';
    const source = providerLabel(entry.provider) + labelPart
      + ' · ' + (TRIGGER_LABELS[entry.trigger] || TRIGGER_LABELS.schedule);
    row.appendChild(create('span', 'pw-log-text', source + '：' + (entry.message || '无附加说明')));
    list.appendChild(row);
  });
}

function updateButtons() {
  const hasEnabled = state.accounts.some((account) => account && account.enabled !== false);

  if (state.els.syncAllButton) {
    state.els.syncAllButton.disabled = state.busy || !state.paired || !hasEnabled;
  }

  if (state.els.reloadButton) {
    state.els.reloadButton.disabled = state.busy;
  }

  if (state.els.refreshGoogleButton) {
    state.els.refreshGoogleButton.disabled = state.busy;
  }

  if (state.els.clearCacheButton) {
    state.els.clearCacheButton.disabled = state.busy;
  }

  if (state.els.pollSave) {
    state.els.pollSave.disabled = state.busy;
  }

  if (state.els.portSave) {
    state.els.portSave.disabled = state.busy;
  }

  if (state.els.accountList) {
    const buttons = state.els.accountList.querySelectorAll('button');
    buttons.forEach((btn) => {
      if (btn.dataset.action === 'reauth') {
        btn.disabled = state.busy;
      } else {
        btn.disabled = btn.dataset.enabled !== '1' || state.busy;
      }
    });
  }
}

/* -------------------------------------------------------------- 数据交互 */

function applyAccountsResult(result) {
  if (!result) {
    return;
  }

  state.paired = Boolean(result.paired);
  state.bridgeOk = Boolean(result.bridgeOk);
  state.bridgeTone = result.bridgeTone || '';
  state.bridgeText = result.bridgeText || '尚未连接';
  state.accounts = Array.isArray(result.accounts) ? result.accounts : [];
  state.updateIntervalMinutes = result.updateIntervalMinutes || null;
  state.lastAccountsError = result.errorMessage || '';

  if (typeof result.port === 'number') {
    state.port = result.port;
    if (state.els.portInput) {
      state.els.portInput.value = String(result.port);
    }
  }

  if (typeof result.pollSeconds === 'number') {
    state.pollSeconds = result.pollSeconds;
    if (state.els.pollInput) {
      state.els.pollInput.value = String(result.pollSeconds);
    }
  }

  if (typeof result.version === 'string' && result.version) {
    state.version = result.version;
  }

  if (Array.isArray(result.discoveredGoogleAccounts)) {
    state.discoveredGoogleAccounts = result.discoveredGoogleAccounts;
  }

  if (Array.isArray(result.logs)) {
    state.logs = result.logs;
  }

  renderStatus();
  renderGoogleAccounts();
  renderAccounts();
  renderLogs();
}

async function loadInitialState() {
  try {
    const initial = await sendMessage({ type: 'getState' });
    if (initial && initial.ok) {
      state.paired = Boolean(initial.paired);
      state.port = initial.port || DEFAULT_PORT;
      state.pollSeconds = initial.pollSeconds || POLL_DEFAULT_SECONDS;
      state.version = initial.version || MANIFEST_VERSION;
      state.discoveredGoogleAccounts = Array.isArray(initial.discoveredGoogleAccounts)
        ? initial.discoveredGoogleAccounts
        : [];
      state.logs = Array.isArray(initial.logs) ? initial.logs : [];

      if (state.els.pollInput) {
        state.els.pollInput.value = String(state.pollSeconds);
      }
      if (state.els.portInput) {
        state.els.portInput.value = String(state.port);
      }

      renderStatus();
      renderGoogleAccounts();
      renderLogs();
    }
  } catch (error) {
    // 读取初始状态失败时交由后续刷新反馈错误。
  }

  await refreshAccounts(false);
}

async function refreshAccounts(refreshGoogle) {
  const seq = ++accountsRequestSeq;

  let result;
  try {
    result = await sendMessage({
      type: 'refreshAccounts',
      refreshGoogle: Boolean(refreshGoogle),
    });
  } catch (error) {
    if (seq !== accountsRequestSeq) {
      return;
    }

    state.bridgeOk = false;
    state.bridgeTone = 'bad';
    state.bridgeText = '扩展异常';
    state.lastAccountsError = '无法连接扩展后台，请重新加载扩展后重试。';
    renderStatus();
    renderAccounts();
    return;
  }

  if (seq !== accountsRequestSeq) {
    return;
  }

  applyAccountsResult(result);
}

async function refreshGoogleAccounts() {
  if (state.busy) {
    return;
  }

  state.busy = true;
  updateButtons();
  setHint(state.els.googleNote, '正在检测浏览器已登录的 Google 账号…');

  try {
    const result = await sendMessage({ type: 'discoverGoogleAccounts' });
    if (result && Array.isArray(result.discoveredGoogleAccounts)) {
      state.discoveredGoogleAccounts = result.discoveredGoogleAccounts;
      renderGoogleAccounts();
      if (state.accounts.length > 0) {
        renderAccounts();
      }
    }

    if (result && result.ok) {
      const suffix = result.reported ? '已同步至 Pawland。' : '';
      const base = result.message || '检测完成。';
      setHint(state.els.googleNote, suffix ? base + suffix : base, 'ok');
    } else {
      setHint(
        state.els.googleNote,
        (result && result.message) || '检测 Google 账号失败，请稍后重试。',
        'bad'
      );
    }
  } catch (error) {
    setHint(state.els.googleNote, '检测请求失败，请重新加载扩展后重试。', 'bad');
  } finally {
    state.busy = false;
    updateButtons();
  }
}

async function savePollSeconds(input) {
  const value = Number(String(input.value || '').trim());
  if (!Number.isInteger(value) || value < POLL_MIN_SECONDS || value > POLL_MAX_SECONDS) {
    setHint(
      state.els.pollHint,
      '请输入 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 之间的整数。',
      'bad'
    );
    input.value = String(state.pollSeconds);
    return;
  }

  const seq = ++accountsRequestSeq;
  setHint(state.els.pollHint, '正在保存轮询间隔…');

  try {
    const result = await sendMessage({ type: 'saveSettings', pollSeconds: value });
    if (!result || !result.ok) {
      setHint(state.els.pollHint, (result && result.message) || '保存失败，请重试。', 'bad');
      input.value = String(state.pollSeconds);
      return;
    }

    state.pollSeconds = result.pollSeconds;
    input.value = String(result.pollSeconds);

    if (result.accountsResult && seq === accountsRequestSeq) {
      applyAccountsResult(result.accountsResult);
    }

    if (!result.paired) {
      setHint(state.els.pollHint, '已保存为 ' + value + ' 秒；当前尚未配对，配对后将自动上报。', 'warn');
    } else if (result.synced) {
      setHint(state.els.pollHint, '已保存为 ' + value + ' 秒，并已同步至 Pawland。', 'ok');
    } else {
      setHint(state.els.pollHint, '已保存为 ' + value + ' 秒；Pawland 暂未响应，将在下次轮询时上报。', 'warn');
    }
  } catch (error) {
    setHint(state.els.pollHint, '保存失败，请稍后重试。', 'bad');
  }
}

async function savePort(input) {
  const value = Number(String(input.value || '').trim());
  if (!Number.isInteger(value) || value < PORT_MIN || value > PORT_MAX) {
    setHint(
      state.els.portHint,
      '端口须为 ' + PORT_MIN + '–' + PORT_MAX + ' 之间的整数。',
      'bad'
    );
    input.value = String(state.port);
    return;
  }

  const seq = ++accountsRequestSeq;
  setHint(state.els.portHint, '正在保存端口…');

  try {
    const result = await sendMessage({ type: 'saveSettings', port: value });
    if (!result || !result.ok) {
      setHint(state.els.portHint, (result && result.message) || '保存失败，请重试。', 'bad');
      input.value = String(state.port);
      return;
    }

    state.port = result.port;
    input.value = String(result.port);

    if (result.accountsResult && seq === accountsRequestSeq) {
      applyAccountsResult(result.accountsResult);
    }

    if (!result.paired) {
      setHint(state.els.portHint, '已保存端口 ' + value + '。请确认与 Pawland 设置页端口一致。', 'ok');
    } else if (result.synced) {
      setHint(state.els.portHint, '已保存端口 ' + value + '，并已连接本机 Pawland。', 'ok');
    } else {
      setHint(state.els.portHint, '已保存端口 ' + value + '；暂未连接到该端口，请确认 Pawland 已在对应端口运行。', 'warn');
    }
  } catch (error) {
    setHint(state.els.portHint, '保存失败，请稍后重试。', 'bad');
  }
}

async function clearStaleCache() {
  if (state.busy) {
    return;
  }

  state.busy = true;
  updateButtons();
  setHint(state.els.cacheHint, '正在检查并清理失效缓存…');

  try {
    const result = await sendMessage({ type: 'clearStaleCache' });
    setHint(
      state.els.cacheHint,
      (result && result.message) || '清理完成。',
      (result && result.tone) || (result && result.ok ? 'ok' : 'bad')
    );
  } catch (error) {
    setHint(state.els.cacheHint, '清理请求失败，请稍后重试。', 'bad');
  } finally {
    state.busy = false;
    updateButtons();
  }
}

async function syncSingleAccount(account, buttonNode) {
  if (state.busy || !account || !account.provider) {
    return;
  }

  state.busy = true;
  updateButtons();
  if (buttonNode) {
    buttonNode.disabled = true;
    buttonNode.textContent = '同步中…';
  }

  const label = providerLabel(account.provider)
    + (account.label ? '（' + account.label + '）' : '');
  setHint(state.els.accountNote, '正在同步 ' + label + '…');

  try {
    const result = await sendMessage({
      type: 'syncOne',
      accountId: account.accountId,
      provider: account.provider,
      accountHint: account.accountHint,
      authUser: account.authUser,
      label: account.label,
    });

    if (result && Array.isArray(result.logs)) {
      state.logs = result.logs;
      renderLogs();
    }

    setHint(
      state.els.accountNote,
      label + '：' + ((result && result.message) || '同步完成。'),
      result && result.ok ? 'ok' : 'bad'
    );
  } catch (error) {
    setHint(state.els.accountNote, '同步请求失败，请稍后重试。', 'bad');
  } finally {
    state.busy = false;
    await refreshAccounts(false);
    updateButtons();
  }
}

async function reauthAccount(account, buttonNode) {
  if (state.busy || !account || !account.provider) {
    return;
  }

  state.busy = true;
  updateButtons();
  if (buttonNode) {
    buttonNode.disabled = true;
    buttonNode.textContent = '打开中…';
  }

  try {
    const result = await sendMessage({
      type: 'pawland.reauthAccount',
      accountId: account.accountId,
      provider: account.provider,
      authUser: account.authUser,
    });

    if (result && result.ok) {
      setHint(state.els.accountNote, '已打开登录页，完成登录后请点击「立即同步」', 'ok');
    } else {
      setHint(
        state.els.accountNote,
        (result && result.message) || '未能打开登录页，请稍后重试。',
        'bad'
      );
    }
  } catch (error) {
    setHint(state.els.accountNote, '打开登录页失败，请稍后重试。', 'bad');
  } finally {
    state.busy = false;
    if (buttonNode) {
      buttonNode.textContent = '重新登录';
    }
    updateButtons();
  }
}

async function syncAllAccounts() {
  if (state.busy) {
    return;
  }

  state.busy = true;
  updateButtons();
  if (state.els.syncAllButton) {
    state.els.syncAllButton.textContent = '同步中…';
  }

  setHint(state.els.accountNote, '正在依次同步全部已启用账号…');

  try {
    const result = await sendMessage({ type: 'syncAll' });
    if (result && Array.isArray(result.logs)) {
      state.logs = result.logs;
      renderLogs();
    }

    setHint(
      state.els.accountNote,
      (result && result.message) || '已完成主动同步。',
      result && result.ok ? 'ok' : 'bad'
    );
  } catch (error) {
    setHint(state.els.accountNote, '批量同步失败，请稍后重试。', 'bad');
  } finally {
    state.busy = false;
    if (state.els.syncAllButton) {
      state.els.syncAllButton.textContent = '全部立即同步';
    }
    await refreshAccounts(false);
    updateButtons();
  }
}

async function clearLogs() {
  try {
    const result = await sendMessage({ type: 'clearLogs' });
    if (result && result.ok) {
      state.logs = [];
      renderLogs();
    }
  } catch (error) {
    // 忽略瞬时通信错误。
  }
}

/* ---------------------------------------------------------------- 启动 */

function mount() {
  const root = document.getElementById('app');
  if (!root) {
    return;
  }

  clearChildren(root);
  root.appendChild(buildHeader());
  root.appendChild(buildConnectionSection());
  root.appendChild(buildGoogleSection());
  root.appendChild(buildAccountsSection());
  root.appendChild(buildLogSection());

  renderStatus();
  renderGoogleAccounts();
  renderAccounts();
  renderLogs();
  void loadInitialState();
}

mount();
