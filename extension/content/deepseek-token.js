// DeepSeek 控制台轻量脚本：读取页面登录令牌并静默同步至扩展私有存储。
(() => {
  'use strict';

  let lastSentToken = '';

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

  async function syncToken() {
    const token = readDeepSeekToken();
    if (!token || token === lastSentToken) {
      return;
    }

    try {
      const result = await chrome.runtime.sendMessage({
        type: 'saveDeepSeekToken',
        token,
      });
      if (result && result.ok === true) {
        lastSentToken = token;
      }
    } catch (error) {
      // 扩展重载或后台休眠期间跳过，下次页面聚焦或刷新时再同步。
    }
  }

  window.addEventListener('storage', (event) => {
    if (!event || event.key === null || event.key === 'userToken') {
      void syncToken();
    }
  });

  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) {
      void syncToken();
    }
  });

  window.addEventListener('focus', () => {
    void syncToken();
  });

  void syncToken();
})();
