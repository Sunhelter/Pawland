// 本机配对页轻量脚本：读取地址栏中的配对码与端口并交由扩展后台完成配对。
(() => {
  'use strict';

  const DEFAULT_PORT = 19820;

  function setPairState(text, tone) {
    const node = document.querySelector('.state');
    if (!node) {
      return;
    }

    node.textContent = text;
    node.className = tone ? 'state ' + tone : 'state';
  }

  async function runPairing() {
    if (location.hostname !== '127.0.0.1' || !location.pathname.startsWith('/pair')) {
      return;
    }

    const code = String(new URLSearchParams(location.search).get('code') || '').trim();
    const port = Number(location.port) || DEFAULT_PORT;

    if (!code) {
      setPairState('未收到配对码。请返回 Pawland 设置页「模型用量」，点击「一键配对」重新打开本页。', 'bad');
      return;
    }

    setPairState('正在与本机 Pawland 配对…', '');

    let result;
    try {
      result = await chrome.runtime.sendMessage({
        type: 'pair',
        code,
        port,
      });
    } catch (error) {
      setPairState('无法连接扩展后台，请重新加载扩展后刷新本页重试。', 'bad');
      return;
    }

    if (!result || result.ok !== true) {
      setPairState(
        (result && result.message) || '配对失败，请返回 Pawland 设置页重新生成配对码。',
        'bad'
      );
      return;
    }

    const appVersion = result.appVersion ? '，Pawland ' + result.appVersion : '';
    const extVersion = result.version ? '扩展 ' + result.version : '扩展';
    setPairState(
      '配对成功（' + extVersion + appVersion + '）。现在可以关闭本页，扩展将在后台按计划同步额度。',
      'ok'
    );
  }

  void runPairing();
})();
