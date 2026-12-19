// Pawland 浏览器同步扩展轻量弹窗脚本：展示连接状态、账号简要同步状态并提供配置页与快捷同步入口。

const FAMILY_BADGES = {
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

let stateRequestSeq = 0;

const state = {
  paired: false,
  bridgeOk: false,
  bridgeTone: '',
  bridgeText: '尚未连接',
  bridgeErrorMessage: '',
  version: MANIFEST_VERSION,
  updateIntervalMinutes: null,
  managedAccounts: [],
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

function buildStatusCard() {
  const card = create('section', 'pw-card');

  const rows = create('div', 'pw-rows');
  state.els.pairStatus = create('span', 'pw-badge', '未配对');
  state.els.bridgeStatus = create('span', 'pw-badge', '尚未连接');
  state.els.intervalValue = create('span', '', '—');

  rows.appendChild(statusRow('配对状态', state.els.pairStatus));
  rows.appendChild(statusRow('桥接连接', state.els.bridgeStatus));
  rows.appendChild(statusRow('更新间隔', state.els.intervalValue));
  card.appendChild(rows);

  const openSettingsBtn = createButton('管理账号与设置', 'pw-btn pw-btn-primary pw-btn-block');
  openSettingsBtn.addEventListener('click', () => {
    void openSettingsPage();
  });
  card.appendChild(openSettingsBtn);

  state.els.openSettingsBtn = openSettingsBtn;
  return card;
}

function buildAccountsCard() {
  const card = create('section', 'pw-card');

  const head = create('div', 'pw-section-head');
  head.appendChild(create('h2', 'pw-h2', '账号同步状态'));
  const countBadge = create('span', 'pw-badge', '0 个账号');
  head.appendChild(countBadge);
  card.appendChild(head);

  const list = create('div', 'pw-list');
  card.appendChild(list);

  state.els.accountCountBadge = countBadge;
  state.els.accountList = list;
  return card;
}

function buildFooterCard() {
  const card = create('section', 'pw-card');

  const actions = create('div', 'pw-footer-actions');
  const syncAllBtn = createButton('全部立即同步', 'pw-btn pw-btn-primary');
  syncAllBtn.addEventListener('click', () => {
    void syncAll();
  });
  const refreshBtn = createButton('刷新状态', 'pw-btn');
  refreshBtn.addEventListener('click', () => {
    void refreshState();
  });
  actions.appendChild(syncAllBtn);
  actions.appendChild(refreshBtn);
  card.appendChild(actions);

  const actionHint = create('p', 'pw-hint', '');
  card.appendChild(actionHint);

  state.els.syncAllBtn = syncAllBtn;
  state.els.refreshBtn = refreshBtn;
  state.els.actionHint = actionHint;
  return card;
}

/* -------------------------------------------------------------- 界面渲染 */

function renderStatus() {
  if (state.els.versionBadge) {
    state.els.versionBadge.textContent = state.version ? 'v' + state.version : '';
  }

  if (state.els.pairStatus) {
    state.els.pairStatus.textContent = state.paired ? '已配对' : '未配对';
    state.els.pairStatus.className = 'pw-badge' + (state.paired ? ' pw-badge-ok' : ' pw-badge-warn');
  }

  if (state.els.bridgeStatus) {
    state.els.bridgeStatus.textContent = state.bridgeText;
    state.els.bridgeStatus.className = 'pw-badge' + (
      state.bridgeTone === 'ok'
        ? ' pw-badge-ok'
        : state.bridgeTone === 'bad'
          ? ' pw-badge-bad'
          : state.bridgeTone === 'warn'
            ? ' pw-badge-warn'
            : ''
    );
  }

  if (state.els.intervalValue) {
    state.els.intervalValue.textContent = state.updateIntervalMinutes
      ? '每 ' + state.updateIntervalMinutes + ' 分钟'
      : '—';
  }
}

function resolveAccountTitle(account) {
  const familyLabel = FAMILY_BADGES[account && account.family] || (account && account.family) || '未知';
  return String(
    (account && (account.label || account.displayName || account.accountHint)) || (familyLabel + ' 账号')
  ).trim();
}

function resolveAccountSubtitle(account, primaryTitle) {
  const hint = String((account && account.accountHint) || '').trim();
  if (!hint || hint.toLowerCase() === String(primaryTitle || '').trim().toLowerCase()) {
    return '';
  }

  return hint;
}

function resolveAccountPlanName(account) {
  if (!account) {
    return '';
  }

  const direct = typeof account.planName === 'string' ? account.planName.trim() : '';
  if (direct) {
    return direct;
  }

  const providers = Array.isArray(account.providers) ? account.providers : [];
  const flow = providers.find(
    (item) => item && item.provider === 'GoogleFlowWeb' && typeof item.planName === 'string' && item.planName.trim()
  );
  if (flow) {
    return flow.planName.trim();
  }

  const gemini = providers.find(
    (item) => item && item.provider === 'GeminiWeb' && typeof item.planName === 'string' && item.planName.trim()
  );
  if (gemini) {
    return gemini.planName.trim();
  }

  const anyPlan = providers.find((item) => item && typeof item.planName === 'string' && item.planName.trim());
  return anyPlan ? anyPlan.planName.trim() : '';
}

function getPlanBadgeClass(planName) {
  const lower = String(planName || '').toLowerCase();
  if (lower.includes('ultra')) {
    return 'pw-plan-badge pw-plan-badge-ultra';
  }
  if (lower.includes('pro')) {
    return 'pw-plan-badge pw-plan-badge-pro';
  }
  return 'pw-plan-badge';
}

function renderAccounts() {
  const list = state.els.accountList;
  if (!list) {
    return;
  }

  clearChildren(list);

  if (state.els.accountCountBadge) {
    state.els.accountCountBadge.textContent = state.managedAccounts.length + ' 个账号';
  }

  if (state.managedAccounts.length === 0) {
    const box = create('div', 'pw-empty-box');
    box.appendChild(create(
      'p',
      'pw-empty',
      '尚未配置任何浏览器账号，请前往配置页添加 Google、WorkBuddy 或 DeepSeek 账号。'
    ));
    const goBtn = createButton('前往添加账号', 'pw-btn pw-btn-primary');
    goBtn.addEventListener('click', () => {
      void openSettingsPage();
    });
    box.appendChild(goBtn);
    list.appendChild(box);
    return;
  }

  state.managedAccounts.forEach((account) => {
    if (!account) {
      return;
    }

    const card = create('div', 'pw-account-card');
    const head = create('div', 'pw-account-head');

    const titleRow = create('div', 'pw-account-title-row');
    const primaryTitle = resolveAccountTitle(account);
    titleRow.appendChild(create('span', 'pw-account-name', primaryTitle));

    const planName = resolveAccountPlanName(account);
    if (planName) {
      titleRow.appendChild(create('span', getPlanBadgeClass(planName), planName));
    }
    head.appendChild(titleRow);

    const subtitle = resolveAccountSubtitle(account, primaryTitle);
    if (subtitle) {
      head.appendChild(create('span', 'pw-account-subtitle', subtitle));
    }

    card.appendChild(head);

    const entryList = create('div', 'pw-entry-list');
    const providers = Array.isArray(account.providers) ? account.providers : [];
    providers.forEach((providerItem) => {
      if (!providerItem || !providerItem.provider) {
        return;
      }

      const enabled = account.enabled !== false && providerItem.enabled !== false;
      const row = create('div', 'pw-entry');

      let dotClass = 'pw-dot';
      if (!enabled) {
        dotClass += '';
      } else if (providerItem.succeeded === true) {
        dotClass += ' pw-dot-ok';
      } else if (providerItem.succeeded === false) {
        dotClass += ' pw-dot-bad';
      } else {
        dotClass += ' pw-dot-warn';
      }
      row.appendChild(create('span', dotClass));

      const body = create('div', 'pw-entry-body');
      body.appendChild(create('span', 'pw-entry-name', providerLabel(providerItem.provider)));

      if (!enabled) {
        body.appendChild(create('span', 'pw-entry-summary', '已暂停同步'));
      } else if (providerItem.errorMessage) {
        body.appendChild(create('span', 'pw-entry-error', providerItem.errorMessage));
      } else if (providerItem.summary) {
        body.appendChild(create('span', 'pw-entry-summary', providerItem.summary));
      } else {
        body.appendChild(create('span', 'pw-entry-summary', state.paired ? '等待首次同步' : '配对后开始同步'));
      }

      row.appendChild(body);
      entryList.appendChild(row);
    });

    card.appendChild(entryList);
    list.appendChild(card);
  });
}

function updateButtons() {
  const hasEnabled = state.managedAccounts.some(
    (account) => account
      && account.enabled !== false
      && Array.isArray(account.providers)
      && account.providers.some((item) => item && item.enabled !== false)
  );

  if (state.els.syncAllBtn) {
    state.els.syncAllBtn.disabled = state.busy || !state.paired || !hasEnabled;
  }

  if (state.els.refreshBtn) {
    state.els.refreshBtn.disabled = state.busy;
  }

  if (state.els.openSettingsBtn) {
    state.els.openSettingsBtn.disabled = state.busy;
  }
}

function applyState(payload) {
  if (!payload) {
    return;
  }

  state.paired = Boolean(payload.paired);
  state.bridgeOk = Boolean(payload.bridgeOk);
  state.bridgeTone = payload.bridgeTone || '';
  state.bridgeText = payload.bridgeText || '尚未连接';
  state.bridgeErrorMessage = payload.bridgeErrorMessage || '';
  state.version = payload.version || state.version;
  state.updateIntervalMinutes = payload.updateIntervalMinutes || null;
  state.managedAccounts = Array.isArray(payload.managedAccounts) ? payload.managedAccounts : [];

  renderStatus();
  renderAccounts();
  updateButtons();

  if (state.bridgeErrorMessage) {
    setHint(state.els.actionHint, state.bridgeErrorMessage, 'bad');
  }
}

/* -------------------------------------------------------------- 数据操作 */

async function refreshState() {
  const seq = ++stateRequestSeq;

  try {
    const result = await sendMessage({ type: 'get-popup-state' });
    if (seq !== stateRequestSeq) {
      return;
    }

    if (result && result.ok) {
      applyState(result);
    }
  } catch (error) {
    if (seq !== stateRequestSeq) {
      return;
    }

    state.bridgeOk = false;
    state.bridgeTone = 'bad';
    state.bridgeText = '扩展异常';
    renderStatus();
    setHint(state.els.actionHint, '无法连接扩展后台，请重新加载扩展后重试。', 'bad');
  }
}

async function openSettingsPage() {
  try {
    await sendMessage({ type: 'open-settings-page' });
    window.close();
  } catch (error) {
    setHint(state.els.actionHint, '无法打开配置页，请检查扩展权限后重试。', 'bad');
  }
}

async function syncAll() {
  if (state.busy) {
    return;
  }

  state.busy = true;
  updateButtons();
  if (state.els.syncAllBtn) {
    state.els.syncAllBtn.textContent = '同步中…';
  }
  setHint(state.els.actionHint, '正在同步全部已启用服务…');

  try {
    const result = await sendMessage({ type: 'sync-all' });
    if (result && result.state) {
      applyState(result.state);
    } else {
      await refreshState();
    }

    setHint(
      state.els.actionHint,
      (result && result.message) || '已完成主动同步。',
      result && result.ok ? 'ok' : 'bad'
    );
  } catch (error) {
    setHint(state.els.actionHint, '批量同步失败，请稍后重试。', 'bad');
  } finally {
    state.busy = false;
    if (state.els.syncAllBtn) {
      state.els.syncAllBtn.textContent = '全部立即同步';
    }
    updateButtons();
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
  root.appendChild(buildStatusCard());
  root.appendChild(buildAccountsCard());
  root.appendChild(buildFooterCard());

  renderStatus();
  renderAccounts();
  updateButtons();
  void refreshState();
}

mount();
