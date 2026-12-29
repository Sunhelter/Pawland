// Pawland 浏览器账号配置页内容脚本：在 document_start 阶段优先接管 #pawland-settings-root 并经原生 DOM 构建配置界面。
(() => {
  'use strict';

  if (location.hostname !== '127.0.0.1' || !location.pathname.startsWith('/settings')) {
    return;
  }

  const DEFAULT_PORT = 19820;
  const PORT_MIN = 1024;
  const PORT_MAX = 65535;
  const POLL_MIN_SECONDS = 30;
  const POLL_MAX_SECONDS = 600;
  const POLL_DEFAULT_SECONDS = 30;
  const MAX_MANAGED_ACCOUNTS = 20;
  const MAX_LABEL_LENGTH = 24;
  const MAX_EMAIL_LENGTH = 128;
  const MIN_LOGIN_ORDER = 1;
  const MAX_LOGIN_ORDER = 100;
  const LOG_LIMIT = 30;
  const LOG_VIEW_LIMIT = 20;
  const MAX_AVATAR_URL_LENGTH = 512;
  const TOAST_DURATION_MS = 3200;
  const TOAST_FADE_MS = 220;
  const TOAST_MAX_VISIBLE = 5;
  const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

  const FAMILY_OPTIONS = [
    { family: 'Google', label: 'Google 账号' },
    { family: 'WorkBuddy', label: 'WorkBuddy' },
    { family: 'DeepSeekWeb', label: 'DeepSeek' },
  ];

  const FAMILY_BADGES = {
    Google: 'Google',
    WorkBuddy: 'WorkBuddy',
    DeepSeekWeb: 'DeepSeek',
  };

  const GOOGLE_SERVICES = [
    { provider: 'GeminiWeb', label: 'Gemini', url: 'https://gemini.google.com/' },
    { provider: 'AntigravityWeb', label: 'Antigravity', url: 'https://antigravity.google.com/' },
    { provider: 'StitchWeb', label: 'Stitch', url: 'https://stitch.google.com/' },
    { provider: 'GoogleFlowWeb', label: 'Google Flow', url: 'https://flow.google.com/' },
    { provider: 'AiStudioBillingWeb', label: 'Gemini API', url: 'https://aistudio.google.com/billing' },
  ];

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
    manual: '手动同步',
  };

  const SETTINGS_CSS = `
    :root {
      --pw-bg: #101014;
      --pw-card: #1b1b21;
      --pw-surface: #131318;
      --pw-surface-alt: #22222b;
      --pw-line: #2c2c35;
      --pw-text: #f3f3f7;
      --pw-muted: #b9b9c6;
      --pw-faint: #8f8f9e;
      --pw-accent: #7cb8ff;
      --pw-accent-text: #0b1420;
      --pw-ok: #7ddc9a;
      --pw-bad: #ffb4a8;
      --pw-warn: #ffd479;
    }

    * {
      box-sizing: border-box;
    }

    body {
      margin: 0;
      padding: 32px 20px 56px;
      min-height: 100vh;
      background: var(--pw-bg);
      color: var(--pw-text);
      font-family: "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", sans-serif;
      font-size: 13px;
      line-height: 1.5;
      display: flex;
      justify-content: center;
      align-items: flex-start;
    }

    main#pawland-settings-root {
      width: 100%;
      max-width: 760px;
      padding: 0;
      background: transparent;
      border: none;
      border-radius: 0;
      display: flex;
      flex-direction: column;
      gap: 14px;
    }

    .pw-card {
      padding: 18px 20px;
      background: var(--pw-card);
      border: 1px solid var(--pw-line);
      border-radius: 12px;
    }

    .pw-header-top {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      gap: 14px;
      flex-wrap: wrap;
    }

    .pw-brand {
      display: flex;
      align-items: center;
      gap: 12px;
      min-width: 0;
    }

    .pw-logo-mark {
      width: 34px;
      height: 34px;
      border-radius: 9px;
      background: var(--pw-accent);
      color: var(--pw-accent-text);
      font-weight: 700;
      font-size: 16px;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      flex: 0 0 auto;
    }

    .pw-title {
      margin: 0;
      font-size: 18px;
      font-weight: 600;
      color: var(--pw-text);
    }

    .pw-meta-bar {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
      margin-top: 8px;
    }

    .pw-actions {
      display: flex;
      align-items: center;
      gap: 8px;
      flex-wrap: wrap;
    }

    .pw-banner {
      margin-top: 12px;
      padding: 10px 12px;
      border-radius: 8px;
      border: 1px solid var(--pw-line);
      background: var(--pw-surface);
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 12px;
      flex-wrap: wrap;
      font-size: 12px;
      color: var(--pw-muted);
    }

    .pw-banner-warn {
      border-color: var(--pw-warn);
      color: var(--pw-warn);
    }

    .pw-banner-bad {
      border-color: var(--pw-bad);
      color: var(--pw-bad);
    }

    .pw-section-head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
      margin-bottom: 12px;
    }

    .pw-h2 {
      margin: 0;
      font-size: 15px;
      font-weight: 600;
      color: var(--pw-text);
    }

    .pw-desc {
      margin: 0 0 10px;
      font-size: 12px;
      color: var(--pw-faint);
    }

    .pw-badge {
      display: inline-flex;
      align-items: center;
      padding: 2px 8px;
      border-radius: 999px;
      border: 1px solid var(--pw-line);
      background: var(--pw-surface);
      font-size: 11px;
      line-height: 1.5;
      color: var(--pw-muted);
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }

    .pw-badge-ok {
      border-color: var(--pw-ok);
      color: var(--pw-ok);
    }

    .pw-badge-bad {
      border-color: var(--pw-bad);
      color: var(--pw-bad);
    }

    .pw-badge-warn {
      border-color: var(--pw-warn);
      color: var(--pw-warn);
    }

    .pw-badge-accent {
      border-color: var(--pw-accent);
      color: var(--pw-accent);
    }

    .pw-btn {
      height: 32px;
      padding: 0 12px;
      border: 1px solid var(--pw-line);
      border-radius: 7px;
      background: var(--pw-surface);
      color: var(--pw-text);
      font-size: 12px;
      font-family: inherit;
      cursor: pointer;
      white-space: nowrap;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      text-decoration: none;
    }

    .pw-btn:hover:not(:disabled) {
      border-color: var(--pw-accent);
      background: var(--pw-surface-alt);
    }

    .pw-btn:disabled {
      opacity: 0.45;
      cursor: default;
    }

    .pw-btn-sm {
      height: 28px;
      padding: 0 10px;
      font-size: 12px;
    }

    .pw-btn-primary {
      border-color: var(--pw-accent);
      background: var(--pw-accent);
      color: var(--pw-accent-text);
      font-weight: 600;
    }

    .pw-btn-primary:hover:not(:disabled) {
      border-color: var(--pw-accent);
      background: var(--pw-accent);
      opacity: 0.92;
    }

    .pw-btn-danger {
      border-color: var(--pw-bad);
      color: var(--pw-bad);
    }

    .pw-btn-danger:hover:not(:disabled) {
      border-color: var(--pw-bad);
      background: var(--pw-surface-alt);
    }

    .pw-tabs {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
      margin-bottom: 14px;
    }

    .pw-tab {
      height: 32px;
      padding: 0 14px;
      border: 1px solid var(--pw-line);
      border-radius: 999px;
      background: var(--pw-surface);
      color: var(--pw-muted);
      font-size: 12px;
      font-family: inherit;
      cursor: pointer;
    }

    .pw-tab:hover {
      border-color: var(--pw-accent);
      color: var(--pw-text);
    }

    .pw-tab-active {
      border-color: var(--pw-accent);
      background: var(--pw-accent);
      color: var(--pw-accent-text);
      font-weight: 600;
    }

    .pw-form-stack {
      display: flex;
      flex-direction: column;
      gap: 12px;
    }

    .pw-form-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
      gap: 12px;
    }

    .pw-field {
      display: flex;
      flex-direction: column;
      gap: 6px;
    }

    .pw-field-label {
      font-size: 12px;
      color: var(--pw-muted);
      margin: 0;
    }

    .pw-input {
      width: 100%;
      height: 34px;
      padding: 0 10px;
      border: 1px solid var(--pw-line);
      border-radius: 7px;
      background: var(--pw-surface);
      color: var(--pw-text);
      font-size: 13px;
      font-family: inherit;
      font-variant-numeric: tabular-nums;
    }

    .pw-input-compact {
      width: 110px;
    }

    .pw-input:focus {
      outline: 2px solid var(--pw-accent);
      outline-offset: 1px;
    }

    .pw-input option {
      background: var(--pw-card);
      color: var(--pw-text);
    }

    .pw-scan-box {
      padding: 12px;
      border: 1px solid var(--pw-line);
      border-radius: 9px;
      background: var(--pw-surface);
      display: flex;
      flex-direction: column;
      gap: 10px;
    }

    .pw-scan-head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
    }

    .pw-candidate-list {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
      gap: 8px;
    }

    .pw-candidate {
      padding: 8px 10px;
      border: 1px solid var(--pw-line);
      border-radius: 8px;
      background: var(--pw-card);
      color: var(--pw-text);
      display: flex;
      align-items: center;
      gap: 10px;
      cursor: pointer;
      text-align: left;
      font-family: inherit;
    }

    .pw-candidate:hover {
      border-color: var(--pw-accent);
    }

    .pw-candidate-selected {
      border-color: var(--pw-accent);
      background: var(--pw-surface-alt);
    }

    .pw-avatar {
      width: 30px;
      height: 30px;
      border-radius: 50%;
      object-fit: cover;
      flex: 0 0 auto;
      border: 1px solid var(--pw-line);
      background: var(--pw-surface-alt);
    }

    .pw-avatar-fallback {
      width: 30px;
      height: 30px;
      border-radius: 50%;
      flex: 0 0 auto;
      border: 1px solid var(--pw-line);
      background: var(--pw-surface-alt);
      color: var(--pw-accent);
      font-size: 12px;
      font-weight: 600;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .pw-avatar-lg {
      width: 40px;
      height: 40px;
      margin-top: 1px;
      font-size: 15px;
    }

    .pw-avatar-fallback.pw-avatar-lg {
      border-color: rgba(124, 184, 255, 0.35);
      background: linear-gradient(135deg, rgba(124, 184, 255, 0.2), rgba(79, 70, 229, 0.24));
    }

    .pw-candidate-meta {
      min-width: 0;
      flex: 1 1 auto;
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .pw-candidate-email {
      font-size: 12px;
      color: var(--pw-text);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .pw-candidate-sub {
      font-size: 11px;
      color: var(--pw-faint);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
      font-variant-numeric: tabular-nums;
    }

    .pw-services-grid {
      display: flex;
      flex-wrap: wrap;
      gap: 10px;
    }

    .pw-service-option {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding: 7px 10px;
      border: 1px solid var(--pw-line);
      border-radius: 8px;
      background: var(--pw-surface);
      font-size: 12px;
      color: var(--pw-text);
    }

    .pw-checkbox-label {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      cursor: pointer;
    }

    .pw-link {
      color: var(--pw-accent);
      text-decoration: none;
      font-size: 12px;
    }

    .pw-link:hover {
      text-decoration: underline;
    }

    .pw-form-footer {
      display: flex;
      align-items: center;
      gap: 12px;
      flex-wrap: wrap;
    }

    .pw-hint {
      margin: 0;
      font-size: 12px;
      line-height: 1.5;
      color: var(--pw-faint);
    }

    .pw-hint:empty {
      display: none;
    }

    .pw-hint-ok {
      color: var(--pw-ok);
    }

    .pw-hint-bad {
      color: var(--pw-bad);
    }

    .pw-hint-warn {
      color: var(--pw-warn);
    }

    .pw-account-list {
      display: flex;
      flex-direction: column;
      gap: 12px;
    }

    .pw-account-card {
      padding: 14px 16px;
      border: 1px solid var(--pw-line);
      border-radius: 10px;
      background: var(--pw-surface);
      display: flex;
      flex-direction: column;
      gap: 10px;
    }

    .pw-account-head {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      gap: 12px;
      flex-wrap: wrap;
    }

    .pw-account-identity {
      display: flex;
      align-items: flex-start;
      gap: 12px;
      min-width: 0;
      flex: 1 1 auto;
    }

    .pw-account-titles {
      min-width: 0;
      display: flex;
      flex-direction: column;
      gap: 3px;
    }

    .pw-account-title-row {
      display: flex;
      align-items: center;
      gap: 8px;
      flex-wrap: wrap;
    }

    .pw-account-name {
      margin: 0;
      font-size: 14px;
      font-weight: 600;
      line-height: 1.35;
      color: var(--pw-text);
      word-break: break-word;
    }

    .pw-plan-badge {
      display: inline-flex;
      align-items: center;
      padding: 1px 8px;
      border-radius: 999px;
      border: 1px solid var(--pw-line);
      background: var(--pw-surface-alt);
      font-size: 11px;
      font-weight: 600;
      line-height: 1.45;
      color: var(--pw-muted);
      white-space: nowrap;
      letter-spacing: 0.01em;
    }

    .pw-plan-badge-ultra {
      border-color: rgba(129, 140, 248, 0.58);
      background: linear-gradient(135deg, #1a56db, #4f46e5);
      color: #f8fafc;
      box-shadow: 0 0 10px rgba(79, 70, 229, 0.36);
    }

    .pw-plan-badge-pro {
      border-color: rgba(124, 184, 255, 0.42);
      background: linear-gradient(135deg, rgba(37, 99, 235, 0.24), rgba(79, 70, 229, 0.24));
      color: #c7ddff;
    }

    .pw-account-subtitle {
      margin: 0;
      font-size: 12px;
      line-height: 1.4;
      color: var(--pw-muted);
      word-break: break-word;
    }

    .pw-account-tags {
      display: flex;
      align-items: center;
      gap: 6px;
      flex-wrap: wrap;
      margin-top: 2px;
    }

    .pw-meta-tag {
      display: inline-flex;
      align-items: center;
      padding: 1px 7px;
      border-radius: 999px;
      border: 1px solid var(--pw-line);
      background: rgba(255, 255, 255, 0.03);
      font-size: 11px;
      line-height: 1.45;
      color: var(--pw-faint);
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }

    .pw-meta-tag-ok {
      border-color: rgba(125, 220, 154, 0.35);
      color: var(--pw-ok);
    }

    .pw-edit-box {
      padding: 12px;
      border: 1px solid var(--pw-line);
      border-radius: 8px;
      background: var(--pw-card);
      display: flex;
      flex-direction: column;
      gap: 10px;
    }

    .pw-provider-list {
      display: flex;
      flex-direction: column;
      gap: 8px;
      padding-top: 8px;
      border-top: 1px solid var(--pw-line);
    }

    .pw-provider-row {
      padding: 10px 12px;
      border: 1px solid var(--pw-line);
      border-radius: 8px;
      background: var(--pw-card);
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      gap: 12px;
      flex-wrap: wrap;
    }

    .pw-provider-info {
      min-width: 0;
      flex: 1 1 280px;
      display: flex;
      flex-direction: column;
      gap: 4px;
    }

    .pw-provider-title {
      display: flex;
      align-items: center;
      gap: 8px;
      flex-wrap: wrap;
    }

    .pw-provider-name {
      font-size: 13px;
      font-weight: 600;
      color: var(--pw-text);
    }

    .pw-provider-meta {
      margin: 0;
      font-size: 12px;
      color: var(--pw-muted);
      font-variant-numeric: tabular-nums;
      word-break: break-word;
    }

    .pw-settings-rows {
      display: flex;
      flex-direction: column;
      gap: 12px;
    }

    .pw-setting-item {
      display: flex;
      flex-direction: column;
      gap: 4px;
      padding-bottom: 12px;
      border-bottom: 1px solid var(--pw-line);
    }

    .pw-setting-item:last-child {
      padding-bottom: 0;
      border-bottom: none;
    }

    .pw-setting-row {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 12px;
      flex-wrap: wrap;
    }

    .pw-setting-controls {
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .pw-logs {
      display: flex;
      flex-direction: column;
    }

    .pw-log {
      display: flex;
      gap: 10px;
      align-items: baseline;
      padding: 6px 0;
      border-bottom: 1px solid var(--pw-line);
      font-size: 12px;
      color: var(--pw-muted);
    }

    .pw-log:last-child {
      border-bottom: none;
    }

    .pw-log-time {
      flex: 0 0 64px;
      color: var(--pw-faint);
      font-family: "Cascadia Mono", Consolas, monospace;
      font-variant-numeric: tabular-nums;
    }

    .pw-log-ok {
      flex: 0 0 32px;
      color: var(--pw-ok);
    }

    .pw-log-bad {
      flex: 0 0 32px;
      color: var(--pw-bad);
    }

    .pw-log-text {
      flex: 1 1 auto;
      word-break: break-word;
    }

    .pw-empty {
      margin: 0;
      font-size: 12px;
      color: var(--pw-faint);
    }

    .pw-toast-stack {
      position: fixed;
      top: 20px;
      right: 20px;
      z-index: 9999;
      display: flex;
      flex-direction: column;
      gap: 8px;
      max-width: min(360px, calc(100vw - 40px));
      pointer-events: none;
    }

    .pw-toast {
      pointer-events: auto;
      display: flex;
      align-items: flex-start;
      gap: 9px;
      padding: 10px 14px;
      border-radius: 10px;
      border: 1px solid var(--pw-line);
      background: rgba(27, 27, 33, 0.96);
      box-shadow: 0 8px 24px rgba(0, 0, 0, 0.42);
      color: var(--pw-text);
      font-size: 12px;
      line-height: 1.45;
      cursor: pointer;
      opacity: 0;
      transform: translateY(-6px);
      transition: opacity 0.2s ease, transform 0.2s ease;
    }

    .pw-toast-visible {
      opacity: 1;
      transform: translateY(0);
    }

    .pw-toast-closing {
      opacity: 0;
      transform: translateY(-4px);
    }

    .pw-toast-ok {
      border-color: rgba(125, 220, 154, 0.55);
    }

    .pw-toast-warn {
      border-color: rgba(255, 212, 121, 0.55);
    }

    .pw-toast-bad {
      border-color: rgba(255, 180, 168, 0.55);
    }

    .pw-toast-dot {
      width: 7px;
      height: 7px;
      margin-top: 5px;
      border-radius: 50%;
      flex: 0 0 auto;
      background: var(--pw-accent);
    }

    .pw-toast-ok .pw-toast-dot {
      background: var(--pw-ok);
    }

    .pw-toast-warn .pw-toast-dot {
      background: var(--pw-warn);
    }

    .pw-toast-bad .pw-toast-dot {
      background: var(--pw-bad);
    }

    .pw-toast-text {
      flex: 1 1 auto;
      word-break: break-word;
    }
  `;

  let stateRequestSeq = 0;
  let ownershipClaimed = false;
  let mounted = false;

  const state = {
    pagePort: DEFAULT_PORT,
    paired: false,
    bridgeOk: false,
    bridgeTone: '',
    bridgeText: '尚未连接',
    bridgeErrorMessage: '',
    port: DEFAULT_PORT,
    pollSeconds: POLL_DEFAULT_SECONDS,
    version: '',
    updateIntervalMinutes: null,
    managedAccounts: [],
    discoveredGoogleAccounts: [],
    logs: [],
    busy: false,
    scanningGoogle: false,
    editScanningBilling: false,
    editingAccountId: '',
    confirmDeleteId: '',
    addForm: {
      family: 'Google',
      label: '',
      displayName: '',
      accountHint: '',
      loginOrder: '1',
      avatarUrl: '',
      selectedGoogleKey: '',
      billingAccountId: '',
      billingAccountName: '',
      billingAccounts: [],
      scanningBilling: false,
      billingHint: '',
      billingHintTone: '',
      providers: new Set(),
    },
    els: {},
  };

  /* -------------------------------------------------------------- DOM 辅助 */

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
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = className || 'pw-btn';
    btn.textContent = label;
    return btn;
  }

  function createExternalLink(label, url) {
    const link = document.createElement('a');
    link.className = 'pw-link';
    link.href = url;
    link.target = '_blank';
    link.rel = 'noreferrer noopener';
    link.textContent = label + ' ↗';
    return link;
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

  function ensureToastContainer() {
    if (state.els.toastStack && state.els.toastStack.isConnected) {
      return state.els.toastStack;
    }

    const host = document.body || document.documentElement;
    if (!host) {
      return null;
    }

    const stack = create('div', 'pw-toast-stack');
    stack.setAttribute('aria-live', 'polite');
    stack.setAttribute('aria-atomic', 'false');
    host.appendChild(stack);
    state.els.toastStack = stack;
    return stack;
  }

  function showToast(message, tone) {
    const text = String(message === undefined || message === null ? '' : message).trim();
    if (!text) {
      return;
    }

    const stack = ensureToastContainer();
    if (!stack) {
      return;
    }

    const toneClass = tone === 'ok'
      ? ' pw-toast-ok'
      : tone === 'warn'
        ? ' pw-toast-warn'
        : tone === 'bad'
          ? ' pw-toast-bad'
          : '';
    const toast = create('div', 'pw-toast' + toneClass);
    toast.setAttribute('role', tone === 'bad' ? 'alert' : 'status');
    toast.appendChild(create('span', 'pw-toast-dot'));
    toast.appendChild(create('span', 'pw-toast-text', text));
    stack.appendChild(toast);

    while (stack.childElementCount > TOAST_MAX_VISIBLE && stack.firstChild) {
      stack.removeChild(stack.firstChild);
    }

    let closed = false;
    let hideTimer = null;

    const dismiss = () => {
      if (closed) {
        return;
      }

      closed = true;
      if (hideTimer !== null) {
        clearTimeout(hideTimer);
        hideTimer = null;
      }

      toast.classList.remove('pw-toast-visible');
      toast.classList.add('pw-toast-closing');
      setTimeout(() => {
        if (toast.parentNode) {
          toast.parentNode.removeChild(toast);
        }
      }, TOAST_FADE_MS);
    };

    toast.addEventListener('click', dismiss);

    if (typeof requestAnimationFrame === 'function') {
      requestAnimationFrame(() => {
        if (!closed) {
          toast.classList.add('pw-toast-visible');
        }
      });
    } else {
      toast.classList.add('pw-toast-visible');
    }

    hideTimer = setTimeout(dismiss, TOAST_DURATION_MS);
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

  function createAvatarNode(avatarUrl, fallbackText, extraClass) {
    const classSuffix = extraClass ? ' ' + extraClass : '';
    const safeUrl = sanitizeAvatarUrl(avatarUrl);
    if (safeUrl) {
      const img = document.createElement('img');
      img.className = 'pw-avatar' + classSuffix;
      img.src = safeUrl;
      img.alt = '';
      img.loading = 'lazy';
      img.referrerPolicy = 'no-referrer';
      img.addEventListener('error', () => {
        const replacement = create('span', 'pw-avatar-fallback' + classSuffix, fallbackText);
        if (img.parentNode) {
          img.parentNode.replaceChild(replacement, img);
        }
      });
      return img;
    }

    return create('span', 'pw-avatar-fallback' + classSuffix, fallbackText);
  }

  function accountInitial(account) {
    const source = String(
      (account && (account.label || account.displayName || account.accountHint || FAMILY_BADGES[account.family])) || 'P'
    ).trim();
    return source ? source.charAt(0).toUpperCase() : 'P';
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

  function buildAccountSubtitle(account, primaryTitle) {
    const label = String((account && account.label) || '').trim();
    const displayName = String((account && account.displayName) || '').trim();
    const hint = String((account && account.accountHint) || '').trim();

    if (label && displayName && displayName !== label && hint) {
      return displayName + ' · ' + hint;
    }

    if (hint && hint.toLowerCase() !== String(primaryTitle || '').trim().toLowerCase()) {
      return hint;
    }

    if (label && displayName && displayName !== label && displayName !== primaryTitle) {
      return displayName;
    }

    return '';
  }

  function candidateInitial(candidate) {
    const source = String((candidate && (candidate.email || candidate.displayName)) || 'G').trim();
    return source ? source.charAt(0).toUpperCase() : 'G';
  }

  function normalizePort(raw) {
    const value = Number(raw);
    return Number.isInteger(value) && value >= PORT_MIN && value <= PORT_MAX
      ? value
      : DEFAULT_PORT;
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

  function providerLabel(name) {
    return PROVIDER_LABELS[name] || String(name || '未知来源');
  }

  function suggestNextLoginOrder() {
    const used = new Set();
    state.managedAccounts.forEach((acc) => {
      if (acc && acc.family === 'Google' && Number.isInteger(acc.authUser)) {
        used.add(acc.authUser + 1);
      }
    });

    for (let order = MIN_LOGIN_ORDER; order <= MAX_MANAGED_ACCOUNTS; order += 1) {
      if (!used.has(order)) {
        return String(order);
      }
    }

    return '1';
  }

  async function sendMessage(payload) {
    return chrome.runtime.sendMessage(payload);
  }

  /* -------------------------------------------------------------- 分区构建 */

  function buildHeaderSection() {
    const card = create('section', 'pw-card');

    const top = create('div', 'pw-header-top');
    const brand = create('div', 'pw-brand');
    brand.appendChild(create('div', 'pw-logo-mark', 'P'));

    const titleWrap = create('div', '');
    titleWrap.appendChild(create('h1', 'pw-title', 'Pawland 额度同步 · 浏览器账号配置'));

    const metaBar = create('div', 'pw-meta-bar');
    state.els.pairBadge = create('span', 'pw-badge', '尚未配对');
    state.els.versionBadge = create('span', 'pw-badge', '');
    state.els.intervalBadge = create('span', 'pw-badge', '更新间隔：—');
    metaBar.appendChild(state.els.pairBadge);
    metaBar.appendChild(state.els.versionBadge);
    metaBar.appendChild(state.els.intervalBadge);
    titleWrap.appendChild(metaBar);
    brand.appendChild(titleWrap);
    top.appendChild(brand);

    const actions = create('div', 'pw-actions');
    const refreshBtn = createButton('刷新状态', 'pw-btn');
    refreshBtn.addEventListener('click', () => {
      void refreshState();
    });
    const syncAllBtn = createButton('全部立即同步', 'pw-btn pw-btn-primary');
    syncAllBtn.addEventListener('click', () => {
      void syncAllAccounts();
    });

    actions.appendChild(refreshBtn);
    actions.appendChild(syncAllBtn);
    top.appendChild(actions);
    card.appendChild(top);

    const banner = create('div', 'pw-banner');
    banner.hidden = true;
    card.appendChild(banner);

    state.els.refreshBtn = refreshBtn;
    state.els.syncAllBtn = syncAllBtn;
    state.els.headerBanner = banner;
    return card;
  }

  function buildAddAccountSection() {
    const card = create('section', 'pw-card');

    const head = create('div', 'pw-section-head');
    head.appendChild(create('h2', 'pw-h2', '添加账号'));
    state.els.accountCountBadge = create('span', 'pw-badge', '已配置 0 / ' + MAX_MANAGED_ACCOUNTS);
    head.appendChild(state.els.accountCountBadge);
    card.appendChild(head);

    const tabs = create('div', 'pw-tabs');
    state.els.familyTabs = new Map();
    FAMILY_OPTIONS.forEach((option) => {
      const tab = createButton(option.label, 'pw-tab');
      tab.addEventListener('click', () => {
        if (state.busy) {
          return;
        }
        state.addForm.family = option.family;
        if (option.family === 'Google') {
          state.addForm.loginOrder = suggestNextLoginOrder();
        }
        renderAddForm({ preserveScroll: false });
      });
      state.els.familyTabs.set(option.family, tab);
      tabs.appendChild(tab);
    });
    card.appendChild(tabs);

    const formBody = create('div', 'pw-form-stack');
    state.els.addFormBody = formBody;
    card.appendChild(formBody);

    const footer = create('div', 'pw-form-footer');
    footer.style.marginTop = '14px';
    const submitBtn = createButton('添加账号', 'pw-btn pw-btn-primary');
    submitBtn.addEventListener('click', () => {
      void submitAddAccount();
    });
    footer.appendChild(submitBtn);
    card.appendChild(footer);

    state.els.addSubmitBtn = submitBtn;
    return card;
  }

  function buildAccountListSection() {
    const card = create('section', 'pw-card');

    const head = create('div', 'pw-section-head');
    head.appendChild(create('h2', 'pw-h2', '已配置账号'));
    card.appendChild(head);

    const list = create('div', 'pw-account-list');
    card.appendChild(list);

    state.els.accountList = list;
    return card;
  }

  function buildSettingsSection() {
    const card = create('section', 'pw-card');

    const head = create('div', 'pw-section-head');
    head.appendChild(create('h2', 'pw-h2', '基础设置'));
    card.appendChild(head);

    const rows = create('div', 'pw-settings-rows');

    // 扩展轮询间隔
    const pollItem = create('div', 'pw-setting-item');
    const pollRow = create('div', 'pw-setting-row');
    pollRow.appendChild(create('label', 'pw-field-label', '扩展轮询间隔（30–600 秒）'));
    const pollControls = create('div', 'pw-setting-controls');
    const pollInput = document.createElement('input');
    pollInput.type = 'number';
    pollInput.className = 'pw-input pw-input-compact';
    pollInput.min = String(POLL_MIN_SECONDS);
    pollInput.max = String(POLL_MAX_SECONDS);
    pollInput.step = '5';
    pollInput.value = String(state.pollSeconds);
    const pollSave = createButton('保存', 'pw-btn pw-btn-primary');
    pollSave.addEventListener('click', () => {
      void savePollSeconds();
    });
    pollControls.appendChild(pollInput);
    pollControls.appendChild(pollSave);
    pollRow.appendChild(pollControls);
    pollItem.appendChild(pollRow);
    rows.appendChild(pollItem);

    // 本地桥接端口
    const portItem = create('div', 'pw-setting-item');
    const portRow = create('div', 'pw-setting-row');
    portRow.appendChild(create('label', 'pw-field-label', '本地桥接端口（1024–65535）'));
    const portControls = create('div', 'pw-setting-controls');
    const portInput = document.createElement('input');
    portInput.type = 'number';
    portInput.className = 'pw-input pw-input-compact';
    portInput.min = String(PORT_MIN);
    portInput.max = String(PORT_MAX);
    portInput.step = '1';
    portInput.value = String(state.port);
    const portSave = createButton('保存', 'pw-btn pw-btn-primary');
    portSave.addEventListener('click', () => {
      void savePort();
    });
    portControls.appendChild(portInput);
    portControls.appendChild(portSave);
    portRow.appendChild(portControls);
    portItem.appendChild(portRow);
    rows.appendChild(portItem);

    // 本地站点缓存
    const cacheItem = create('div', 'pw-setting-item');
    const cacheRow = create('div', 'pw-setting-row');
    cacheRow.appendChild(create('span', 'pw-field-label', '本地站点缓存'));
    const clearCacheBtn = createButton('清理无效缓存', 'pw-btn');
    clearCacheBtn.addEventListener('click', () => {
      void clearCache();
    });
    cacheRow.appendChild(clearCacheBtn);
    cacheItem.appendChild(cacheRow);
    rows.appendChild(cacheItem);

    card.appendChild(rows);

    state.els.pollInput = pollInput;
    state.els.pollSaveBtn = pollSave;
    state.els.portInput = portInput;
    state.els.portSaveBtn = portSave;
    state.els.clearCacheBtn = clearCacheBtn;
    return card;
  }

  function buildLogSection() {
    const card = create('section', 'pw-card');

    const head = create('div', 'pw-section-head');
    head.appendChild(create('h2', 'pw-h2', '最近同步日志'));
    const clearLogsBtn = createButton('清空日志', 'pw-btn');
    clearLogsBtn.addEventListener('click', () => {
      void clearLogs();
    });
    head.appendChild(clearLogsBtn);
    card.appendChild(head);

    card.appendChild(create(
      'p',
      'pw-desc',
      '保留最近 ' + LOG_LIMIT + ' 条脱敏记录，倒序显示最近 ' + LOG_VIEW_LIMIT + ' 条'
    ));

    const list = create('div', 'pw-logs');
    card.appendChild(list);

    state.els.logList = list;
    state.els.clearLogsBtn = clearLogsBtn;
    return card;
  }

  /* -------------------------------------------------------------- 界面渲染 */

  function renderHeader() {
    const pairBadge = state.els.pairBadge;
    if (pairBadge) {
      if (!state.paired) {
        pairBadge.textContent = state.bridgeText || '尚未配对';
        pairBadge.className = 'pw-badge pw-badge-warn';
      } else if (state.bridgeOk) {
        pairBadge.textContent = '已配对 · 运行在 127.0.0.1:' + state.port;
        pairBadge.className = 'pw-badge pw-badge-ok';
      } else {
        pairBadge.textContent = state.bridgeText || '连接失败';
        pairBadge.className = 'pw-badge pw-badge-bad';
      }
    }

    if (state.els.versionBadge) {
      state.els.versionBadge.textContent = state.version ? '扩展 v' + state.version : '扩展版本未知';
    }

    if (state.els.intervalBadge) {
      state.els.intervalBadge.textContent = state.updateIntervalMinutes
        ? '桌面端更新间隔：每 ' + state.updateIntervalMinutes + ' 分钟（轮流更新）'
        : '桌面端更新间隔：—';
    }

    const banner = state.els.headerBanner;
    if (banner) {
      const bannerFragment = document.createDocumentFragment();
      if (!state.paired) {
        banner.hidden = false;
        banner.className = 'pw-banner pw-banner-warn';
        bannerFragment.appendChild(create(
          'span',
          '',
          '尚未与本机 Pawland 配对（当前服务端口 ' + state.pagePort + '）。请返回 Pawland 设置页「模型用量」点击「一键配对」，配对完成后刷新本页。'
        ));
      } else if (state.pagePort !== state.port) {
        banner.hidden = false;
        banner.className = 'pw-banner pw-banner-warn';
        bannerFragment.appendChild(create(
          'span',
          '',
          '当前配置页监听端口为 ' + state.pagePort + '，而扩展保存的桥接端口为 ' + state.port + '。'
        ));
        const switchBtn = createButton('切换扩展端口为 ' + state.pagePort, 'pw-btn pw-btn-sm');
        switchBtn.addEventListener('click', () => {
          void applyPagePort();
        });
        bannerFragment.appendChild(switchBtn);
      } else if (state.bridgeErrorMessage) {
        banner.hidden = false;
        banner.className = 'pw-banner pw-banner-bad';
        bannerFragment.appendChild(create('span', '', state.bridgeErrorMessage));
      } else {
        banner.hidden = true;
      }
      banner.replaceChildren(bannerFragment);
    }

    if (state.els.accountCountBadge) {
      state.els.accountCountBadge.textContent =
        '已配置 ' + state.managedAccounts.length + ' / ' + MAX_MANAGED_ACCOUNTS;
    }
  }

  function resetBillingDraft(target) {
    target.billingAccountId = '';
    target.billingAccountName = '';
    target.billingAccounts = [];
    target.scanningBilling = false;
    target.billingHint = '';
    target.billingHintTone = '';
  }

  function renderBillingAccountSelector(container, billingState, getContext, onTrackScanBtn, onScanningChange) {
    clearChildren(container);

    if (!billingState.providers.has('AiStudioBillingWeb')) {
      container.hidden = true;
      if (onTrackScanBtn) {
        onTrackScanBtn(null);
      }
      return;
    }

    container.hidden = false;
    const box = create('div', 'pw-scan-box');

    const head = create('div', 'pw-scan-head');
    head.appendChild(create('span', 'pw-field-label', '结算账号'));
    const scanBtn = createButton(
      billingState.scanningBilling ? '正在扫描…' : '扫描结算账号',
      'pw-btn pw-btn-sm'
    );
    scanBtn.disabled = state.busy || billingState.scanningBilling;
    scanBtn.addEventListener('click', () => {
      void scanBillingAccounts(container, billingState, getContext, onTrackScanBtn, onScanningChange);
    });
    if (onTrackScanBtn) {
      onTrackScanBtn(scanBtn);
    }
    head.appendChild(scanBtn);
    box.appendChild(head);

    const select = document.createElement('select');
    select.className = 'pw-input';
    select.disabled = state.busy || billingState.scanningBilling;

    const defaultOpt = document.createElement('option');
    defaultOpt.value = '';
    defaultOpt.textContent = '默认使用首个结算账号';
    select.appendChild(defaultOpt);

    const seenIds = new Set();
    const list = Array.isArray(billingState.billingAccounts) ? billingState.billingAccounts : [];
    list.forEach((item) => {
      if (!item || !item.billingAccountId || seenIds.has(item.billingAccountId)) {
        return;
      }
      seenIds.add(item.billingAccountId);
      const opt = document.createElement('option');
      opt.value = item.billingAccountId;
      opt.textContent = (item.displayName || '结算账号') + (item.currency ? '（' + item.currency + '）' : '');
      select.appendChild(opt);
    });

    if (billingState.billingAccountId && !seenIds.has(billingState.billingAccountId)) {
      const savedOpt = document.createElement('option');
      savedOpt.value = billingState.billingAccountId;
      savedOpt.textContent = billingState.billingAccountName || '已绑定结算账号';
      select.appendChild(savedOpt);
    }

    select.value = billingState.billingAccountId || '';

    const hintNode = create('p', 'pw-hint', '');
    const refreshBillingHint = () => {
      if (billingState.billingHint) {
        setHint(hintNode, billingState.billingHint, billingState.billingHintTone);
      } else if (!billingState.billingAccountId) {
        setHint(hintNode, '默认使用首个结算账号', '');
      } else if (billingState.billingAccountName) {
        setHint(hintNode, '已选择：' + billingState.billingAccountName, 'ok');
      } else {
        setHint(hintNode, '已指定结算账号', 'ok');
      }
    };

    select.addEventListener('change', () => {
      const selectedId = select.value;
      billingState.billingAccountId = selectedId;
      if (!selectedId) {
        billingState.billingAccountName = '';
      } else {
        const matched = list.find((item) => item && item.billingAccountId === selectedId);
        if (matched && matched.displayName) {
          billingState.billingAccountName = matched.displayName;
        }
      }
      billingState.billingHint = '';
      billingState.billingHintTone = '';
      refreshBillingHint();
    });

    refreshBillingHint();
    box.appendChild(select);
    box.appendChild(hintNode);
    container.appendChild(box);
  }

  async function scanBillingAccounts(container, billingState, getContext, onTrackScanBtn, onScanningChange) {
    if (state.busy || billingState.scanningBilling) {
      return;
    }

    const ctx = getContext();
    const orderCheck = validateGoogleOrder(ctx.loginOrder);
    if (!orderCheck.ok) {
      billingState.billingHint = orderCheck.message;
      billingState.billingHintTone = 'bad';
      renderBillingAccountSelector(container, billingState, getContext, onTrackScanBtn, onScanningChange);
      return;
    }

    billingState.scanningBilling = true;
    if (onScanningChange) {
      onScanningChange(true);
    }
    billingState.billingHint = '正在扫描结算账号…';
    billingState.billingHintTone = '';
    renderBillingAccountSelector(container, billingState, getContext, onTrackScanBtn, onScanningChange);
    updateGlobalButtons();

    try {
      const result = await sendMessage({
        type: 'scan-aistudio-billing-accounts',
        accountHint: String(ctx.accountHint || '').trim(),
        authUser: orderCheck.authUser,
      });

      if (result && Array.isArray(result.accounts)) {
        billingState.billingAccounts = result.accounts;
        if (billingState.billingAccountId) {
          const matched = result.accounts.find((item) => item && item.billingAccountId === billingState.billingAccountId);
          if (matched && matched.displayName) {
            billingState.billingAccountName = matched.displayName;
          }
        }
      }

      billingState.billingHint = (result && result.message) || '扫描完成。';
      billingState.billingHintTone = result && result.ok ? 'ok' : 'bad';
    } catch (error) {
      billingState.billingHint = '扫描结算账号失败，请检查扩展状态后重试。';
      billingState.billingHintTone = 'bad';
    } finally {
      billingState.scanningBilling = false;
      if (onScanningChange) {
        onScanningChange(false);
      }
      if (container.isConnected) {
        renderBillingAccountSelector(container, billingState, getContext, onTrackScanBtn, onScanningChange);
      }
      updateGlobalButtons();
    }
  }

  function renderAddForm(options) {
    if (state.els.familyTabs) {
      state.els.familyTabs.forEach((tab, family) => {
        tab.className = 'pw-tab' + (state.addForm.family === family ? ' pw-tab-active' : '');
      });
    }

    const body = state.els.addFormBody;
    if (!body) {
      return;
    }

    const fragment = document.createDocumentFragment();
    const form = state.addForm;

    if (form.family === 'Google') {
      const scanBox = create('div', 'pw-scan-box');
      const scanHead = create('div', 'pw-scan-head');
      scanHead.appendChild(create(
        'span',
        'pw-field-label',
        '可按需扫描当前浏览器已登录的 Google 账号进行点选，或直接手动填写'
      ));
      const scanBtn = createButton(
        state.scanningGoogle ? '正在扫描…' : '扫描当前浏览器已登录账号',
        'pw-btn pw-btn-sm'
      );
      scanBtn.disabled = state.busy || state.scanningGoogle;
      scanBtn.addEventListener('click', () => {
        void scanGoogleAccounts(state.els.scanHint);
      });
      state.els.scanBtn = scanBtn;
      scanHead.appendChild(scanBtn);
      scanBox.appendChild(scanHead);

      const scanHint = create('p', 'pw-hint', '');
      state.els.scanHint = scanHint;
      scanBox.appendChild(scanHint);

      if (state.discoveredGoogleAccounts.length > 0) {
        const candidateList = create('div', 'pw-candidate-list');
        state.discoveredGoogleAccounts.forEach((candidate) => {
          const key = String(candidate.authUserIndex) + '|' + String(candidate.email || '');
          const isSelected = form.selectedGoogleKey === key;
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'pw-candidate' + (isSelected ? ' pw-candidate-selected' : '');

          btn.appendChild(createAvatarNode(candidate.avatarUrl, candidateInitial(candidate)));

          const meta = create('div', 'pw-candidate-meta');
          meta.appendChild(create(
            'span',
            'pw-candidate-email',
            candidate.email || candidate.displayName || '未提供邮箱'
          ));
          const subParts = ['登录顺序 ' + (Number(candidate.authUserIndex) + 1)];
          if (candidate.displayName && candidate.email) {
            subParts.push(candidate.displayName);
          }
          meta.appendChild(create('span', 'pw-candidate-sub', subParts.join(' · ')));
          btn.appendChild(meta);

          btn.addEventListener('click', () => {
            form.selectedGoogleKey = key;
            form.accountHint = candidate.email || '';
            form.displayName = candidate.displayName || '';
            form.loginOrder = String((Number(candidate.authUserIndex) || 0) + 1);
            form.avatarUrl = candidate.avatarUrl || '';
            resetBillingDraft(form);
            renderAddForm();
          });

          candidateList.appendChild(btn);
        });
        scanBox.appendChild(candidateList);
      }

      fragment.appendChild(scanBox);

      const grid = create('div', 'pw-form-grid');

      const emailField = create('div', 'pw-field');
      emailField.appendChild(create('label', 'pw-field-label', 'Google 邮箱（可选）'));
      const emailInput = document.createElement('input');
      emailInput.type = 'email';
      emailInput.className = 'pw-input';
      emailInput.maxLength = MAX_EMAIL_LENGTH;
      emailInput.placeholder = 'name@example.com';
      emailInput.value = form.accountHint;
      emailInput.addEventListener('input', () => {
        const matchedCandidate = state.discoveredGoogleAccounts.find(
          (item) => (String(item.authUserIndex) + '|' + String(item.email || '')) === form.selectedGoogleKey
        );
        const typedEmail = emailInput.value.trim().toLowerCase();
        const selectedEmail = matchedCandidate && matchedCandidate.email
          ? matchedCandidate.email.trim().toLowerCase()
          : '';
        if (!matchedCandidate || typedEmail !== selectedEmail) {
          form.displayName = '';
          form.avatarUrl = '';
        }
        form.accountHint = emailInput.value;
        form.selectedGoogleKey = '';
      });
      emailField.appendChild(emailInput);
      grid.appendChild(emailField);

      const orderField = create('div', 'pw-field');
      orderField.appendChild(create('label', 'pw-field-label', '登录顺序（1–20）'));
      const orderInput = document.createElement('input');
      orderInput.type = 'number';
      orderInput.className = 'pw-input';
      orderInput.min = String(MIN_LOGIN_ORDER);
      orderInput.max = String(MAX_LOGIN_ORDER);
      orderInput.step = '1';
      orderInput.value = form.loginOrder;
      orderInput.addEventListener('input', () => {
        form.loginOrder = orderInput.value;
        form.selectedGoogleKey = '';
      });
      orderField.appendChild(orderInput);
      grid.appendChild(orderField);

      fragment.appendChild(grid);

      const servicesField = create('div', 'pw-field');
      servicesField.appendChild(create('span', 'pw-field-label', '勾选已开通的 Google 服务（至少 1 项）'));
      const servicesGrid = create('div', 'pw-services-grid');
      const addBillingContainer = create('div', 'pw-field');
      const syncAddBillingUi = () => {
        renderBillingAccountSelector(
          addBillingContainer,
          form,
          () => ({ accountHint: form.accountHint, loginOrder: form.loginOrder }),
          (btn) => {
            state.els.addScanBillingBtn = btn;
          }
        );
      };
      GOOGLE_SERVICES.forEach((svc) => {
        const option = create('div', 'pw-service-option');
        const label = create('label', 'pw-checkbox-label');
        const checkbox = document.createElement('input');
        checkbox.type = 'checkbox';
        checkbox.checked = form.providers.has(svc.provider);
        checkbox.addEventListener('change', () => {
          if (checkbox.checked) {
            form.providers.add(svc.provider);
          } else {
            form.providers.delete(svc.provider);
          }
          if (svc.provider === 'AiStudioBillingWeb') {
            syncAddBillingUi();
          }
        });
        label.appendChild(checkbox);
        label.appendChild(create('span', '', svc.label));
        option.appendChild(label);
        option.appendChild(createExternalLink('去开通', svc.url));
        servicesGrid.appendChild(option);
      });
      servicesField.appendChild(servicesGrid);
      fragment.appendChild(servicesField);
      syncAddBillingUi();
      fragment.appendChild(addBillingContainer);
    } else if (form.family === 'WorkBuddy') {
      state.els.scanBtn = null;
      state.els.addScanBillingBtn = null;
      const infoRow = create('div', 'pw-scan-box');
      const head = create('div', 'pw-scan-head');
      head.appendChild(create(
        'span',
        'pw-field-label',
        '请确认当前浏览器已登录 WorkBuddy，添加后将通过浏览器会话同步积分与资源包用量。'
      ));
      head.appendChild(createExternalLink('打开 WorkBuddy 登录', 'https://www.workbuddy.cn/'));
      infoRow.appendChild(head);
      fragment.appendChild(infoRow);
    } else if (form.family === 'DeepSeekWeb') {
      state.els.scanBtn = null;
      state.els.addScanBillingBtn = null;
      const infoRow = create('div', 'pw-scan-box');
      const head = create('div', 'pw-scan-head');
      head.appendChild(create(
        'span',
        'pw-field-label',
        '请先打开并登录 DeepSeek 开放平台控制台，扩展将自动读取当前登录状态用于后台同步。'
      ));
      head.appendChild(createExternalLink('打开 DeepSeek 控制台', 'https://platform.deepseek.com/'));
      infoRow.appendChild(head);
      fragment.appendChild(infoRow);
    }

    const labelField = create('div', 'pw-field');
    labelField.appendChild(create('label', 'pw-field-label', '备注名称（可选，最多 ' + MAX_LABEL_LENGTH + ' 字）'));
    const labelInput = document.createElement('input');
    labelInput.type = 'text';
    labelInput.className = 'pw-input';
    labelInput.maxLength = MAX_LABEL_LENGTH;
    labelInput.placeholder = form.family === 'Google' ? '例如：主力账号' : '例如：常用账号';
    labelInput.value = form.label;
    labelInput.addEventListener('input', () => {
      form.label = labelInput.value;
    });
    labelField.appendChild(labelInput);
    fragment.appendChild(labelField);

    const preserveScroll = (!options || options.preserveScroll !== false)
      && mounted
      && body.childElementCount > 0;
    const prevY = window.scrollY;
    body.replaceChildren(fragment);
    if (preserveScroll && Math.abs(window.scrollY - prevY) > 2) {
      window.scrollTo(0, prevY);
    }

    if (state.els.addSubmitBtn) {
      state.els.addSubmitBtn.disabled = state.busy || state.managedAccounts.length >= MAX_MANAGED_ACCOUNTS;
    }
  }

  function buildEditPanel(account) {
    const box = create('div', 'pw-edit-box');
    const isGoogle = account.family === 'Google';
    const draft = {
      label: account.label || '',
      displayName: account.displayName || '',
      accountHint: account.accountHint || '',
      loginOrder: String((Number.isInteger(account.authUser) ? account.authUser : 0) + 1),
      avatarUrl: account.avatarUrl || '',
      selectedCandidateEmail: account.accountHint || '',
      billingAccountId: account.billingAccountId || '',
      billingAccountName: account.billingAccountName || '',
      billingAccounts: [],
      scanningBilling: false,
      billingHint: '',
      billingHintTone: '',
      providers: new Set(account.providers.map((p) => p.provider)),
    };

    const labelField = create('div', 'pw-field');
    labelField.appendChild(create('label', 'pw-field-label', '备注名称（可选，最多 ' + MAX_LABEL_LENGTH + ' 字）'));
    const labelInput = document.createElement('input');
    labelInput.type = 'text';
    labelInput.className = 'pw-input';
    labelInput.maxLength = MAX_LABEL_LENGTH;
    labelInput.value = draft.label;
    labelInput.addEventListener('input', () => {
      draft.label = labelInput.value;
    });
    labelField.appendChild(labelInput);
    box.appendChild(labelField);

    if (isGoogle) {
      const grid = create('div', 'pw-form-grid');

      const emailField = create('div', 'pw-field');
      emailField.appendChild(create('label', 'pw-field-label', 'Google 邮箱（可选）'));
      const emailInput = document.createElement('input');
      emailInput.type = 'email';
      emailInput.className = 'pw-input';
      emailInput.maxLength = MAX_EMAIL_LENGTH;
      emailInput.value = draft.accountHint;
      emailInput.addEventListener('input', () => {
        draft.accountHint = emailInput.value;
        if (emailInput.value.trim().toLowerCase() !== draft.selectedCandidateEmail.trim().toLowerCase()) {
          draft.displayName = '';
          draft.avatarUrl = '';
        }
      });
      emailField.appendChild(emailInput);
      grid.appendChild(emailField);

      const orderField = create('div', 'pw-field');
      orderField.appendChild(create('label', 'pw-field-label', '登录顺序（1–20）'));
      const orderInput = document.createElement('input');
      orderInput.type = 'number';
      orderInput.className = 'pw-input';
      orderInput.min = String(MIN_LOGIN_ORDER);
      orderInput.max = String(MAX_LOGIN_ORDER);
      orderInput.step = '1';
      orderInput.value = draft.loginOrder;
      orderInput.addEventListener('input', () => {
        draft.loginOrder = orderInput.value;
      });
      orderField.appendChild(orderInput);
      grid.appendChild(orderField);

      box.appendChild(grid);

      const editBillingContainer = create('div', 'pw-field');
      const syncEditBillingUi = () => {
        renderBillingAccountSelector(
          editBillingContainer,
          draft,
          () => ({ accountHint: draft.accountHint, loginOrder: draft.loginOrder }),
          (btn) => {
            state.els.editScanBillingBtn = btn;
          },
          (scanning) => {
            state.editScanningBilling = scanning;
          }
        );
      };

      if (state.discoveredGoogleAccounts.length > 0) {
        const quickRow = create('div', 'pw-actions');
        quickRow.appendChild(create('span', 'pw-field-label', '从已扫描账号填入：'));
        state.discoveredGoogleAccounts.forEach((candidate) => {
          const text = (candidate.email || candidate.displayName || '账号')
            + '（#' + (Number(candidate.authUserIndex) + 1) + '）';
          const pickBtn = createButton(text, 'pw-btn pw-btn-sm');
          pickBtn.addEventListener('click', () => {
            draft.accountHint = candidate.email || '';
            draft.displayName = candidate.displayName || '';
            draft.loginOrder = String((Number(candidate.authUserIndex) || 0) + 1);
            draft.avatarUrl = candidate.avatarUrl || '';
            draft.selectedCandidateEmail = candidate.email || '';
            emailInput.value = draft.accountHint;
            orderInput.value = draft.loginOrder;
            resetBillingDraft(draft);
            state.editScanningBilling = false;
            syncEditBillingUi();
          });
          quickRow.appendChild(pickBtn);
        });
        box.appendChild(quickRow);
      }

      const servicesField = create('div', 'pw-field');
      servicesField.appendChild(create('span', 'pw-field-label', '已开通的 Google 服务（至少保留 1 项）'));
      const servicesGrid = create('div', 'pw-services-grid');
      GOOGLE_SERVICES.forEach((svc) => {
        const option = create('div', 'pw-service-option');
        const label = create('label', 'pw-checkbox-label');
        const checkbox = document.createElement('input');
        checkbox.type = 'checkbox';
        checkbox.checked = draft.providers.has(svc.provider);
        checkbox.addEventListener('change', () => {
          if (checkbox.checked) {
            draft.providers.add(svc.provider);
          } else {
            draft.providers.delete(svc.provider);
          }
          if (svc.provider === 'AiStudioBillingWeb') {
            syncEditBillingUi();
          }
        });
        label.appendChild(checkbox);
        label.appendChild(create('span', '', svc.label));
        option.appendChild(label);
        servicesGrid.appendChild(option);
      });
      servicesField.appendChild(servicesGrid);
      box.appendChild(servicesField);
      syncEditBillingUi();
      box.appendChild(editBillingContainer);
    }

    const editHint = create('p', 'pw-hint', '');
    const footer = create('div', 'pw-actions');
    const saveBtn = createButton('保存修改', 'pw-btn pw-btn-primary pw-btn-sm');
    saveBtn.disabled = state.busy;
    saveBtn.addEventListener('click', () => {
      void submitEditAccount(account, draft, editHint);
    });

    const cancelBtn = createButton('取消', 'pw-btn pw-btn-sm');
    cancelBtn.disabled = state.busy;
    cancelBtn.addEventListener('click', () => {
      state.editingAccountId = '';
      renderAccountList();
    });

    footer.appendChild(saveBtn);
    footer.appendChild(cancelBtn);
    box.appendChild(footer);
    box.appendChild(editHint);
    return box;
  }

  function buildProviderRow(account, providerItem) {
    const accountEnabled = account.enabled !== false;
    const providerEnabled = providerItem.enabled !== false;
    const effectiveEnabled = accountEnabled && providerEnabled;

    const row = create('div', 'pw-provider-row');
    const info = create('div', 'pw-provider-info');

    const title = create('div', 'pw-provider-title');
    title.appendChild(create('span', 'pw-provider-name', providerLabel(providerItem.provider)));

    if (!accountEnabled || !providerEnabled) {
      title.appendChild(create('span', 'pw-badge', '已暂停同步'));
    } else {
      title.appendChild(create('span', 'pw-badge pw-badge-ok', '已启用'));
    }

    if (providerItem.succeeded === false) {
      title.appendChild(create('span', 'pw-badge pw-badge-bad', '同步失败'));
    }
    info.appendChild(title);

    if (providerItem.provider === 'AiStudioBillingWeb' && account.billingAccountName) {
      info.appendChild(create(
        'p',
        'pw-provider-meta',
        '结算账号：' + account.billingAccountName
      ));
    }

    const summary = String(providerItem.summary || '').trim();
    info.appendChild(create(
      'p',
      'pw-provider-meta',
      summary ? '当前额度：' + summary : '当前额度：暂无同步数据'
    ));

    info.appendChild(create(
      'p',
      'pw-provider-meta',
      '最近同步：' + formatMoment(providerItem.lastSyncAt)
    ));

    const error = String(providerItem.errorMessage || '').trim();
    if (error) {
      info.appendChild(create('p', 'pw-hint pw-hint-bad', error));
    }

    row.appendChild(info);

    const actions = create('div', 'pw-actions');

    if (providerItem.succeeded === false) {
      const reauthBtn = createButton('重新登录', 'pw-btn pw-btn-sm');
      reauthBtn.disabled = state.busy;
      reauthBtn.addEventListener('click', () => {
        void reauthEntry(account, providerItem.provider);
      });
      actions.appendChild(reauthBtn);
    }

    if (account.family === 'Google') {
      const toggleBtn = createButton(
        providerEnabled ? '暂停同步' : '恢复同步',
        'pw-btn pw-btn-sm'
      );
      toggleBtn.disabled = state.busy;
      toggleBtn.addEventListener('click', () => {
        void toggleProvider(account.accountId, providerItem.provider, !providerEnabled);
      });
      actions.appendChild(toggleBtn);
    }

    const syncBtn = createButton(
      effectiveEnabled ? '立即同步' : '已暂停同步',
      'pw-btn pw-btn-sm' + (effectiveEnabled ? ' pw-btn-primary' : '')
    );
    syncBtn.disabled = state.busy || !state.paired || !effectiveEnabled;
    syncBtn.addEventListener('click', () => {
      void syncSingleEntry(account, providerItem.provider);
    });
    actions.appendChild(syncBtn);

    row.appendChild(actions);
    return row;
  }

  function buildAccountCard(account) {
    const accountEnabled = account.enabled !== false;
    const familyLabel = FAMILY_BADGES[account.family] || account.family;
    const card = create('article', 'pw-account-card');

    const head = create('div', 'pw-account-head');
    const identity = create('div', 'pw-account-identity');
    identity.appendChild(createAvatarNode(account.avatarUrl, accountInitial(account), 'pw-avatar-lg'));

    const titles = create('div', 'pw-account-titles');

    // 第 1 行：主标题与可选套餐等级徽章
    const titleRow = create('div', 'pw-account-title-row');
    const primaryTitle = String(
      account.label || account.displayName || account.accountHint || (familyLabel + ' 账号')
    ).trim();
    titleRow.appendChild(create('h3', 'pw-account-name', primaryTitle));

    const planName = resolveAccountPlanName(account);
    if (planName) {
      titleRow.appendChild(create('span', getPlanBadgeClass(planName), planName));
    }
    titles.appendChild(titleRow);

    // 第 2 行：纯文本副标题（避免重复展示相同邮箱）
    const subtitle = buildAccountSubtitle(account, primaryTitle);
    if (subtitle) {
      titles.appendChild(create('p', 'pw-account-subtitle', subtitle));
    }

    // 第 3 行：平台、状态与登录顺序轻标签
    const tags = create('div', 'pw-account-tags');
    tags.appendChild(create('span', 'pw-meta-tag', familyLabel));
    tags.appendChild(create(
      'span',
      'pw-meta-tag' + (accountEnabled ? ' pw-meta-tag-ok' : ''),
      accountEnabled ? '已启用' : '已暂停同步'
    ));

    if (account.family === 'Google') {
      const loginOrder = (Number.isInteger(account.authUser) ? account.authUser : 0) + 1;
      tags.appendChild(create('span', 'pw-meta-tag', '登录顺序 ' + loginOrder));
    }
    titles.appendChild(tags);
    identity.appendChild(titles);
    head.appendChild(identity);

    const actions = create('div', 'pw-actions');

    const isEditing = state.editingAccountId === account.accountId;
    const editBtn = createButton(
      isEditing ? '收起编辑' : '编辑',
      'pw-btn pw-btn-sm'
    );
    editBtn.disabled = state.busy;
    editBtn.setAttribute('aria-expanded', isEditing ? 'true' : 'false');
    editBtn.addEventListener('click', () => {
      state.editingAccountId = isEditing ? '' : account.accountId;
      state.confirmDeleteId = '';
      renderAccountList();
    });
    actions.appendChild(editBtn);

    const toggleAccBtn = createButton(
      accountEnabled ? '暂停同步' : '恢复同步',
      'pw-btn pw-btn-sm'
    );
    toggleAccBtn.disabled = state.busy;
    toggleAccBtn.addEventListener('click', () => {
      void toggleAccount(account.accountId, !accountEnabled);
    });
    actions.appendChild(toggleAccBtn);

    if (state.confirmDeleteId === account.accountId) {
      const confirmBtn = createButton('确认删除', 'pw-btn pw-btn-sm pw-btn-danger');
      confirmBtn.disabled = state.busy;
      confirmBtn.addEventListener('click', () => {
        void deleteAccount(account.accountId);
      });

      const cancelDeleteBtn = createButton('取消', 'pw-btn pw-btn-sm');
      cancelDeleteBtn.disabled = state.busy;
      cancelDeleteBtn.addEventListener('click', () => {
        state.confirmDeleteId = '';
        renderAccountList();
      });

      actions.appendChild(confirmBtn);
      actions.appendChild(cancelDeleteBtn);
    } else {
      const deleteBtn = createButton('删除', 'pw-btn pw-btn-sm pw-btn-danger');
      deleteBtn.disabled = state.busy;
      deleteBtn.addEventListener('click', () => {
        state.confirmDeleteId = account.accountId;
        state.editingAccountId = '';
        renderAccountList();
      });
      actions.appendChild(deleteBtn);
    }

    head.appendChild(actions);
    card.appendChild(head);

    if (state.editingAccountId === account.accountId) {
      card.appendChild(buildEditPanel(account));
    }

    const providerList = create('div', 'pw-provider-list');
    account.providers.forEach((providerItem) => {
      providerList.appendChild(buildProviderRow(account, providerItem));
    });
    card.appendChild(providerList);

    return card;
  }

  function renderAccountList() {
    const list = state.els.accountList;
    if (!list) {
      return;
    }

    state.els.editScanBillingBtn = null;
    const fragment = document.createDocumentFragment();

    if (state.managedAccounts.length === 0) {
      fragment.appendChild(create('p', 'pw-empty', '尚未配置任何浏览器账号，请在上方添加账号。'));
    } else {
      state.managedAccounts.forEach((account) => {
        fragment.appendChild(buildAccountCard(account));
      });
    }

    const preserveScroll = mounted && list.childElementCount > 0;
    const prevY = window.scrollY;
    list.replaceChildren(fragment);
    if (preserveScroll && Math.abs(window.scrollY - prevY) > 2) {
      window.scrollTo(0, prevY);
    }
  }

  function renderLogs() {
    const list = state.els.logList;
    if (!list) {
      return;
    }

    const fragment = document.createDocumentFragment();
    const entries = (Array.isArray(state.logs) ? state.logs : [])
      .slice(-LOG_VIEW_LIMIT)
      .reverse();

    if (entries.length === 0) {
      fragment.appendChild(create('p', 'pw-empty', '暂无同步记录。'));
    } else {
      entries.forEach((entry) => {
        const row = create('div', 'pw-log');
        row.appendChild(create('span', 'pw-log-time', formatTime(entry.at)));
        row.appendChild(create('span', entry.ok ? 'pw-log-ok' : 'pw-log-bad', entry.ok ? '成功' : '失败'));

        const labelPart = entry.label ? '（' + entry.label + '）' : '';
        const source = providerLabel(entry.provider) + labelPart
          + ' · ' + (TRIGGER_LABELS[entry.trigger] || TRIGGER_LABELS.schedule);
        row.appendChild(create('span', 'pw-log-text', source + '：' + (entry.message || '无附加说明')));
        fragment.appendChild(row);
      });
    }

    list.replaceChildren(fragment);
  }

  function updateGlobalButtons() {
    const hasEnabled = state.managedAccounts.some(
      (account) => account
        && account.enabled !== false
        && Array.isArray(account.providers)
        && account.providers.some((item) => item && item.enabled !== false)
    );

    if (state.els.refreshBtn) {
      state.els.refreshBtn.disabled = state.busy;
    }

    if (state.els.syncAllBtn) {
      state.els.syncAllBtn.disabled = state.busy || !state.paired || !hasEnabled;
    }

    if (state.els.pollSaveBtn) {
      state.els.pollSaveBtn.disabled = state.busy;
    }

    if (state.els.portSaveBtn) {
      state.els.portSaveBtn.disabled = state.busy;
    }

    if (state.els.clearCacheBtn) {
      state.els.clearCacheBtn.disabled = state.busy;
    }

    if (state.els.clearLogsBtn) {
      state.els.clearLogsBtn.disabled = state.busy;
    }

    if (state.els.scanBtn) {
      state.els.scanBtn.disabled = state.busy || state.scanningGoogle;
    }

    if (state.els.addScanBillingBtn) {
      state.els.addScanBillingBtn.disabled = state.busy || state.addForm.scanningBilling;
    }

    if (state.els.editScanBillingBtn) {
      state.els.editScanBillingBtn.disabled = state.busy || state.editScanningBilling;
    }

    if (state.els.addSubmitBtn) {
      state.els.addSubmitBtn.disabled = state.busy || state.managedAccounts.length >= MAX_MANAGED_ACCOUNTS;
    }
  }

  function applyState(payload, options) {
    if (!payload) {
      return;
    }

    const silent = Boolean(options && options.silent);

    state.paired = Boolean(payload.paired);
    state.bridgeOk = Boolean(payload.bridgeOk);
    state.bridgeTone = payload.bridgeTone || '';
    state.bridgeText = payload.bridgeText || '尚未连接';
    state.bridgeErrorMessage = payload.bridgeErrorMessage || '';
    state.port = normalizePort(payload.port);
    state.pollSeconds = Number(payload.pollSeconds) || POLL_DEFAULT_SECONDS;
    state.version = payload.version || state.version;
    state.updateIntervalMinutes = payload.updateIntervalMinutes || null;
    state.managedAccounts = Array.isArray(payload.managedAccounts) ? payload.managedAccounts : [];
    state.logs = Array.isArray(payload.logs) ? payload.logs : [];

    if (state.els.pollInput && (!silent || document.activeElement !== state.els.pollInput)) {
      state.els.pollInput.value = String(state.pollSeconds);
    }

    if (state.els.portInput && (!silent || document.activeElement !== state.els.portInput)) {
      state.els.portInput.value = String(state.port);
    }

    renderHeader();
    const editingAddForm = silent
      && state.els.addFormBody
      && document.activeElement
      && state.els.addFormBody.contains(document.activeElement);
    if (!editingAddForm) {
      renderAddForm();
    }
    renderAccountList();
    renderLogs();
    updateGlobalButtons();
  }

  /* -------------------------------------------------------------- 数据操作 */

  async function refreshState(options) {
    const silent = Boolean(options && options.silent);
    if (silent && (state.busy || state.editingAccountId)) {
      return;
    }

    const seq = ++stateRequestSeq;

    try {
      const result = await sendMessage({ type: 'get-settings-state' });
      if (seq !== stateRequestSeq) {
        return;
      }

      if (silent && (state.busy || state.editingAccountId)) {
        return;
      }

      if (result && result.ok) {
        applyState(result, { silent });
        const editingAddForm = silent
          && state.els.addFormBody
          && document.activeElement
          && state.els.addFormBody.contains(document.activeElement);
        if (!editingAddForm && state.addForm.family === 'Google' && !state.addForm.accountHint) {
          state.addForm.loginOrder = suggestNextLoginOrder();
          renderAddForm();
        }
      }
    } catch (error) {
      if (seq !== stateRequestSeq || silent) {
        return;
      }

      state.bridgeOk = false;
      state.bridgeTone = 'bad';
      state.bridgeText = '扩展异常';
      state.bridgeErrorMessage = '无法连接扩展后台，请重新加载扩展后刷新本页。';
      renderHeader();
      updateGlobalButtons();
    }
  }

  async function scanGoogleAccounts(hintNode) {
    if (state.scanningGoogle) {
      return;
    }

    state.scanningGoogle = true;
    renderAddForm();
    setHint(hintNode || state.els.scanHint, '正在扫描当前浏览器已登录的 Google 账号…');

    try {
      const result = await sendMessage({ type: 'scan-google-accounts' });
      if (result && Array.isArray(result.discoveredGoogleAccounts)) {
        state.discoveredGoogleAccounts = result.discoveredGoogleAccounts;
      }

      renderAddForm();
      if (state.editingAccountId) {
        renderAccountList();
      }

      setHint(
        state.els.scanHint,
        (result && result.message) || '扫描完成。',
        result && result.ok ? 'ok' : 'bad'
      );
    } catch (error) {
      renderAddForm();
      setHint(state.els.scanHint, '扫描请求失败，请检查扩展状态后重试。', 'bad');
    } finally {
      state.scanningGoogle = false;
      renderAddForm();
    }
  }

  function validateGoogleOrder(orderText) {
    const trimmed = String(orderText || '').trim();
    if (!trimmed) {
      return { ok: true, authUser: 0 };
    }

    const parsed = Number(trimmed);
    if (!Number.isInteger(parsed) || parsed < MIN_LOGIN_ORDER || parsed > MAX_LOGIN_ORDER) {
      return {
        ok: false,
        message: '登录顺序须为 ' + MIN_LOGIN_ORDER + '–' + MAX_LOGIN_ORDER + ' 之间的整数。',
      };
    }

    return { ok: true, authUser: parsed - 1 };
  }

  async function submitAddAccount() {
    if (state.busy) {
      return;
    }

    const form = state.addForm;
    const payload = {
      type: 'save-account',
      family: form.family,
      label: String(form.label || '').trim(),
      enabled: true,
    };

    if (form.family === 'Google') {
      const email = String(form.accountHint || '').trim();
      if (email && !EMAIL_PATTERN.test(email)) {
        showToast('请输入有效的 Google 邮箱地址。', 'bad');
        return;
      }

      const orderCheck = validateGoogleOrder(form.loginOrder);
      if (!orderCheck.ok) {
        showToast(orderCheck.message, 'bad');
        return;
      }

      const providers = GOOGLE_SERVICES
        .filter((svc) => form.providers.has(svc.provider))
        .map((svc) => ({ provider: svc.provider, enabled: true }));

      if (providers.length === 0) {
        showToast('请至少勾选 1 项已开通的 Google 服务。', 'bad');
        return;
      }

      payload.accountHint = email;
      payload.displayName = form.displayName || '';
      payload.authUser = orderCheck.authUser;
      payload.avatarUrl = form.avatarUrl || '';
      if (form.providers.has('AiStudioBillingWeb')) {
        payload.billingAccountId = form.billingAccountId || '';
        payload.billingAccountName = form.billingAccountId ? (form.billingAccountName || '') : '';
      } else {
        payload.billingAccountId = '';
        payload.billingAccountName = '';
      }
      payload.providers = providers;
    } else if (form.family === 'WorkBuddy') {
      payload.providers = [{ provider: 'WorkBuddy', enabled: true }];
    } else if (form.family === 'DeepSeekWeb') {
      payload.providers = [{ provider: 'DeepSeekWeb', enabled: true }];
    }

    state.busy = true;
    updateGlobalButtons();
    if (state.els.addSubmitBtn) {
      state.els.addSubmitBtn.disabled = true;
      state.els.addSubmitBtn.textContent = '正在保存并同步…';
    }

    try {
      const result = await sendMessage(payload);
      if (!result || !result.ok) {
        showToast((result && result.message) || '添加失败，请检查输入后重试。', 'bad');
        return;
      }

      state.addForm.label = '';
      state.addForm.displayName = '';
      state.addForm.accountHint = '';
      state.addForm.avatarUrl = '';
      state.addForm.selectedGoogleKey = '';
      resetBillingDraft(state.addForm);
      state.addForm.providers = new Set();

      if (result.state) {
        applyState(result.state);
      } else {
        await refreshState();
      }

      state.addForm.loginOrder = suggestNextLoginOrder();
      renderAddForm();
      showToast(result.message || '账号已添加。', 'ok');
    } catch (error) {
      showToast('保存请求失败，请重新加载扩展后重试。', 'bad');
    } finally {
      state.busy = false;
      if (state.els.addSubmitBtn) {
        state.els.addSubmitBtn.textContent = '添加账号';
      }
      renderAddForm();
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function submitEditAccount(account, draft, hintNode) {
    if (state.busy) {
      return;
    }

    const payload = {
      type: 'save-account',
      accountId: account.accountId,
      family: account.family,
      label: String(draft.label || '').trim(),
      enabled: account.enabled !== false,
    };

    if (account.family === 'Google') {
      const email = String(draft.accountHint || '').trim();
      if (email && !EMAIL_PATTERN.test(email)) {
        setHint(hintNode, '请输入有效的 Google 邮箱地址。', 'bad');
        return;
      }

      const orderCheck = validateGoogleOrder(draft.loginOrder);
      if (!orderCheck.ok) {
        setHint(hintNode, orderCheck.message, 'bad');
        return;
      }

      const existingMap = new Map(account.providers.map((item) => [item.provider, item.enabled !== false]));
      const providers = GOOGLE_SERVICES
        .filter((svc) => draft.providers.has(svc.provider))
        .map((svc) => ({
          provider: svc.provider,
          enabled: existingMap.has(svc.provider) ? existingMap.get(svc.provider) : true,
        }));

      if (providers.length === 0) {
        setHint(hintNode, '请至少保留 1 项 Google 服务。', 'bad');
        return;
      }

      payload.accountHint = email;
      payload.displayName = draft.displayName || '';
      payload.authUser = orderCheck.authUser;
      payload.avatarUrl = draft.avatarUrl || '';
      if (draft.providers.has('AiStudioBillingWeb')) {
        payload.billingAccountId = draft.billingAccountId || '';
        payload.billingAccountName = draft.billingAccountId ? (draft.billingAccountName || '') : '';
      } else {
        payload.billingAccountId = '';
        payload.billingAccountName = '';
      }
      payload.providers = providers;
    } else {
      payload.providers = account.providers.map((item) => ({
        provider: item.provider,
        enabled: item.enabled !== false,
      }));
    }

    state.busy = true;
    updateGlobalButtons();
    setHint(hintNode, '正在保存修改…');

    try {
      const result = await sendMessage(payload);
      if (!result || !result.ok) {
        setHint(hintNode, (result && result.message) || '保存修改失败。', 'bad');
        return;
      }

      state.editingAccountId = '';
      if (result.state) {
        applyState(result.state);
      } else {
        await refreshState();
      }

      showToast(result.message || '账号配置已更新。', 'ok');
    } catch (error) {
      setHint(hintNode, '保存修改请求失败，请重试。', 'bad');
    } finally {
      state.busy = false;
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function toggleAccount(accountId, enabled) {
    if (state.busy) {
      return;
    }

    const target = state.managedAccounts.find((item) => item && item.accountId === accountId);
    const prevEnabled = target ? target.enabled : undefined;
    if (target) {
      target.enabled = enabled;
    }

    state.busy = true;
    renderAccountList();
    updateGlobalButtons();

    try {
      const result = await sendMessage({
        type: 'toggle-account',
        accountId,
        enabled,
      });

      if (result && result.ok) {
        if (result.state) {
          applyState(result.state);
        } else {
          await refreshState();
        }
        showToast(result.message || '状态已更新。', result.tone || 'ok');
      } else {
        if (target && prevEnabled !== undefined) {
          target.enabled = prevEnabled;
        }
        if (result && result.state) {
          applyState(result.state);
        }
        showToast((result && result.message) || '切换账号状态失败，请重试。', 'bad');
      }
    } catch (error) {
      if (target && prevEnabled !== undefined) {
        target.enabled = prevEnabled;
      }
      showToast('切换账号状态失败，请重试。', 'bad');
    } finally {
      state.busy = false;
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function toggleProvider(accountId, provider, enabled) {
    if (state.busy) {
      return;
    }

    const targetAccount = state.managedAccounts.find((item) => item && item.accountId === accountId);
    const targetProvider = targetAccount && Array.isArray(targetAccount.providers)
      ? targetAccount.providers.find((item) => item && item.provider === provider)
      : null;
    const prevEnabled = targetProvider ? targetProvider.enabled : undefined;
    if (targetProvider) {
      targetProvider.enabled = enabled;
    }

    state.busy = true;
    renderAccountList();
    updateGlobalButtons();

    try {
      const result = await sendMessage({
        type: 'toggle-provider',
        accountId,
        provider,
        enabled,
      });

      if (result && result.ok) {
        if (result.state) {
          applyState(result.state);
        } else {
          await refreshState();
        }
        showToast(result.message || '服务状态已更新。', result.tone || 'ok');
      } else {
        if (targetProvider && prevEnabled !== undefined) {
          targetProvider.enabled = prevEnabled;
        }
        if (result && result.state) {
          applyState(result.state);
        }
        showToast((result && result.message) || '切换服务状态失败，请重试。', 'bad');
      }
    } catch (error) {
      if (targetProvider && prevEnabled !== undefined) {
        targetProvider.enabled = prevEnabled;
      }
      showToast('切换服务状态失败，请重试。', 'bad');
    } finally {
      state.busy = false;
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function deleteAccount(accountId) {
    if (state.busy) {
      return;
    }

    state.busy = true;
    updateGlobalButtons();

    try {
      const result = await sendMessage({
        type: 'delete-account',
        accountId,
      });

      state.confirmDeleteId = '';
      if (state.editingAccountId === accountId) {
        state.editingAccountId = '';
      }

      if (result && result.state) {
        applyState(result.state);
      } else {
        await refreshState();
      }

      if (result && result.ok && state.addForm.family === 'Google' && !state.addForm.accountHint) {
        state.addForm.loginOrder = suggestNextLoginOrder();
      }

      showToast(
        (result && result.message) || '账号已移除。',
        result && result.ok ? 'ok' : 'bad'
      );
    } catch (error) {
      showToast('删除账号失败，请重试。', 'bad');
    } finally {
      state.busy = false;
      renderAddForm();
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function syncSingleEntry(account, provider) {
    if (state.busy) {
      return;
    }

    state.busy = true;
    updateGlobalButtons();
    renderAccountList();

    const name = providerLabel(provider) + (account.label ? '（' + account.label + '）' : '');

    try {
      const result = await sendMessage({
        type: 'sync-entry',
        accountId: account.accountId,
        provider,
      });

      if (result && result.state) {
        applyState(result.state);
      } else {
        await refreshState();
      }

      showToast(
        name + '：' + ((result && result.message) || '同步完成。'),
        result && result.ok ? 'ok' : 'bad'
      );
    } catch (error) {
      showToast('同步请求失败，请重试。', 'bad');
    } finally {
      state.busy = false;
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function syncAllAccounts() {
    if (state.busy) {
      return;
    }

    state.busy = true;
    updateGlobalButtons();
    renderAccountList();
    if (state.els.syncAllBtn) {
      state.els.syncAllBtn.textContent = '同步中…';
    }

    try {
      const result = await sendMessage({ type: 'sync-all' });
      if (result && result.state) {
        applyState(result.state);
      } else {
        await refreshState();
      }

      showToast(
        (result && result.message) || '已完成主动同步。',
        result && result.ok ? 'ok' : 'bad'
      );
    } catch (error) {
      showToast('批量同步失败，请稍后重试。', 'bad');
    } finally {
      state.busy = false;
      if (state.els.syncAllBtn) {
        state.els.syncAllBtn.textContent = '全部立即同步';
      }
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function reauthEntry(account, provider) {
    if (state.busy) {
      return;
    }

    state.busy = true;
    updateGlobalButtons();

    try {
      const result = await sendMessage({
        type: 'reauth-account',
        accountId: account.accountId,
        provider,
        authUser: account.authUser,
      });

      if (result && result.ok) {
        showToast('已打开对应登录页，完成登录后请点击「立即同步」。', 'ok');
      } else {
        showToast((result && result.message) || '未能打开登录页。', 'bad');
      }
    } catch (error) {
      showToast('打开登录页失败，请重试。', 'bad');
    } finally {
      state.busy = false;
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function savePollSeconds() {
    const input = state.els.pollInput;
    if (!input || state.busy) {
      return;
    }

    const value = Number(String(input.value || '').trim());
    if (!Number.isInteger(value) || value < POLL_MIN_SECONDS || value > POLL_MAX_SECONDS) {
      showToast('请输入 ' + POLL_MIN_SECONDS + '–' + POLL_MAX_SECONDS + ' 之间的整数。', 'bad');
      input.value = String(state.pollSeconds);
      return;
    }

    const seq = ++stateRequestSeq;
    const saveBtn = state.els.pollSaveBtn;
    if (saveBtn) {
      saveBtn.disabled = true;
      saveBtn.textContent = '保存中…';
    }

    try {
      const result = await sendMessage({ type: 'save-config', pollSeconds: value });
      if (!result || !result.ok) {
        showToast((result && result.message) || '保存失败，请重试。', 'bad');
        input.value = String(state.pollSeconds);
        return;
      }

      if (result.state && seq === stateRequestSeq) {
        applyState(result.state);
      }

      showToast(
        result.paired
          ? (result.synced
            ? '已保存为 ' + value + ' 秒，并已同步至 Pawland。'
            : '已保存为 ' + value + ' 秒，将在下次轮询时同步。')
          : '已保存为 ' + value + ' 秒。',
        result.paired && !result.synced ? 'warn' : 'ok'
      );
    } catch (error) {
      showToast('保存失败，请重试。', 'bad');
    } finally {
      if (saveBtn) {
        saveBtn.textContent = '保存';
        saveBtn.disabled = state.busy;
      }
    }
  }

  async function savePortValue(value) {
    const seq = ++stateRequestSeq;
    const saveBtn = state.els.portSaveBtn;
    if (saveBtn) {
      saveBtn.disabled = true;
      saveBtn.textContent = '保存中…';
    }

    try {
      const result = await sendMessage({ type: 'save-config', port: value });
      if (!result || !result.ok) {
        showToast((result && result.message) || '保存失败，请重试。', 'bad');
        if (state.els.portInput) {
          state.els.portInput.value = String(state.port);
        }
        return;
      }

      if (result.state && seq === stateRequestSeq) {
        applyState(result.state);
      }

      if (!result.paired) {
        showToast('已保存端口 ' + value + '。请确认与 Pawland 设置页端口一致。', 'ok');
      } else if (result.synced) {
        showToast('已保存端口 ' + value + '，并已连接本机 Pawland。', 'ok');
      } else {
        showToast('已保存端口 ' + value + '；暂未连接到该端口，请确认 Pawland 已在对应端口运行。', 'warn');
      }
    } catch (error) {
      showToast('保存端口失败，请重试。', 'bad');
    } finally {
      if (saveBtn) {
        saveBtn.textContent = '保存';
        saveBtn.disabled = state.busy;
      }
    }
  }

  async function savePort() {
    const input = state.els.portInput;
    if (!input || state.busy) {
      return;
    }

    const value = Number(String(input.value || '').trim());
    if (!Number.isInteger(value) || value < PORT_MIN || value > PORT_MAX) {
      showToast('端口须为 ' + PORT_MIN + '–' + PORT_MAX + ' 之间的整数。', 'bad');
      input.value = String(state.port);
      return;
    }

    await savePortValue(value);
  }

  async function applyPagePort() {
    if (state.busy) {
      return;
    }

    await savePortValue(state.pagePort);
  }

  async function clearCache() {
    if (state.busy) {
      return;
    }

    state.busy = true;
    updateGlobalButtons();
    if (state.els.clearCacheBtn) {
      state.els.clearCacheBtn.textContent = '清理中…';
    }

    try {
      const result = await sendMessage({ type: 'clear-cache' });
      showToast(
        (result && result.message) || '清理完成。',
        (result && result.tone) || (result && result.ok ? 'ok' : 'bad')
      );
    } catch (error) {
      showToast('清理请求失败，请稍后重试。', 'bad');
    } finally {
      state.busy = false;
      if (state.els.clearCacheBtn) {
        state.els.clearCacheBtn.textContent = '清理无效缓存';
      }
      renderAccountList();
      updateGlobalButtons();
    }
  }

  async function clearLogs() {
    if (state.busy) {
      return;
    }

    try {
      const result = await sendMessage({ type: 'clear-logs' });
      if (result && result.ok) {
        state.logs = [];
        renderLogs();
      }
    } catch (error) {
      // 忽略瞬时通信错误。
    }
  }

  /* -------------------------------------------------------------- 接管与挂载 */

  function claimOwnership() {
    const root = document.getElementById('pawland-settings-root');
    if (!root) {
      return null;
    }

    if (!ownershipClaimed) {
      root.dataset.pawlandOwner = 'extension';
      ownershipClaimed = true;
    }

    return root;
  }

  function injectStyles() {
    if (document.getElementById('pawland-extension-settings-style')) {
      return;
    }

    const style = document.createElement('style');
    style.id = 'pawland-extension-settings-style';
    style.textContent = SETTINGS_CSS;
    const target = document.head || document.documentElement;
    if (target) {
      target.appendChild(style);
    }
  }

  function showMountError(error) {
    const stateNode = document.querySelector('#pawland-settings-root .state');
    if (stateNode) {
      const detail = error && error.message ? '：' + error.message : '。';
      stateNode.textContent = '配置页初始化失败' + detail;
      stateNode.className = 'state';
    }
  }

  function mount() {
    if (mounted) {
      return;
    }

    const root = claimOwnership();
    if (!root) {
      return;
    }

    try {
      mounted = true;
      state.pagePort = normalizePort(root.dataset.port || location.port || DEFAULT_PORT);
      injectStyles();
      clearChildren(root);

      root.appendChild(buildHeaderSection());
      root.appendChild(buildAddAccountSection());
      root.appendChild(buildAccountListSection());
      root.appendChild(buildSettingsSection());
      root.appendChild(buildLogSection());
      ensureToastContainer();

      renderHeader();
      renderAddForm();
      renderAccountList();
      renderLogs();
      updateGlobalButtons();
      void refreshState();
    } catch (error) {
      mounted = false;
      showMountError(error);
    }
  }

  function registerMessageListener() {
    if (!chrome || !chrome.runtime || !chrome.runtime.onMessage) {
      return;
    }

    chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
      if (sender && sender.id && sender.id !== chrome.runtime.id) {
        return false;
      }

      if (message && message.type === 'ping-settings-page') {
        sendResponse({ ok: true, mounted });
        return false;
      }

      if (message && message.type === 'settings-state-updated') {
        if (mounted && !state.busy && !state.editingAccountId) {
          void refreshState({ silent: true });
        }
        return false;
      }

      return false;
    });
  }

  function bootstrap() {
    registerMessageListener();
    claimOwnership();

    if (!ownershipClaimed) {
      const observer = new MutationObserver(() => {
        if (claimOwnership()) {
          observer.disconnect();
        }
      });
      observer.observe(document, { childList: true, subtree: true });
    }

    if (document.readyState === 'loading') {
      document.addEventListener('DOMContentLoaded', mount, { once: true });
      window.addEventListener('load', mount, { once: true });
    } else {
      mount();
    }
  }

  bootstrap();
})();
