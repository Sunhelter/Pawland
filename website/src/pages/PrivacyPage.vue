<script setup lang="ts">
import { site } from '../site'

const tocItems = [
  { href: '#no-collect', label: '1. 我们不收集的数据' },
  { href: '#local-storage', label: '2. 本地存储与日志脱敏' },
  { href: '#third-party', label: '3. 第三方网络服务清单' },
  { href: '#userscript', label: '4. 篡改猴脚本说明' },
  { href: '#deletion', label: '5. 数据清理与删除方式' },
  { href: '#audit', label: '6. 开源审计与联系反馈' },
]

const summaryItems = [
  {
    label: '01 · 零自建服务器',
    text: '不设自建服务器，不植入任何遥测、埋点或第三方分析 SDK。',
  },
  {
    label: '02 · 本地凭据加密',
    text: '所有天气与模型 API Key 仅通过 Windows 本地加密保存在你的电脑本机。',
  },
  {
    label: '03 · 本机回环推送',
    text: '篡改猴脚本仅经 127.0.0.1 本机回环推送用量数值，Cookie 永不离开浏览器。',
  },
]

const thirdPartyServices = [
  {
    name: 'Open-Meteo',
    purpose: '免密钥天气查询',
    payload: '所选城市经纬度坐标',
  },
  {
    name: '和风天气',
    purpose: '高精度天气查询',
    payload: '城市编码或经纬度、个人 API Key',
  },
  {
    name: 'IP 粗定位服务',
    purpose: '手动点击自动定位城市',
    payload: '标准网络请求来源 IP（仅城市级）',
  },
  {
    name: 'OpenCode Go',
    purpose: '直连查询模型用量',
    payload: '用户自备 API Key（按需开启）',
  },
]
</script>

<template>
  <div class="doc-page">
    <header class="doc-header">
      <div class="doc-meta-row">
        <span class="doc-eyebrow">PRIVACY POLICY · {{ site.version }}</span>
        <span class="doc-updated">更新日期：2026 年 12 月</span>
      </div>
      <h1 class="doc-title">Pawland（爪爪岛）隐私政策</h1>
      <p class="doc-subtitle">
        本隐私政策适用于 Microsoft Store 及 GitHub Releases 发布的 Pawland {{ site.version }} Windows 桌面客户端。
      </p>
    </header>

    <section aria-label="隐私核心摘要" class="doc-summary">
      <div v-for="item in summaryItems" :key="item.label" class="doc-summary-item">
        <span class="doc-summary-label">{{ item.label }}</span>
        <p class="doc-summary-text">{{ item.text }}</p>
      </div>
    </section>

    <div class="doc-layout">
      <aside aria-label="隐私政策目录" class="doc-toc">
        <h2 class="doc-toc-title">目录</h2>
        <nav class="doc-toc-nav">
          <a
            v-for="item in tocItems"
            :key="item.href"
            :href="item.href"
            class="doc-toc-link"
          >
            {{ item.label }}
          </a>
        </nav>
      </aside>

      <article class="doc-article">
        <section id="no-collect" class="doc-section">
          <h2 class="doc-section-title">1. 我们不收集的数据</h2>
          <p class="doc-paragraph">
            Pawland 不包含任何账号体系、遥测统计、崩溃自动上报或广告追踪组件。我们不会收集、上传或出售你的设备标识符、使用习惯、屏幕内容、按键记录或浏览器登录凭据。
          </p>
        </section>

        <section id="local-storage" class="doc-section">
          <h2 class="doc-section-title">2. 本地存储与日志脱敏</h2>
          <p class="doc-paragraph">
            应用配置、城市选择与缓存的天气 / 模型用量快照仅保存在你本机的配置目录中（便携版支持自定义存储路径）。和风天气 API Key、OpenCode Go API Key 等敏感凭据均通过 Windows 本地加密机制保护后落盘，仅当前 Windows 用户账户可解密读取。
          </p>
          <p class="doc-paragraph">
            诊断日志按天写入本地文件并自动定期清理；所有日志输出前均会对登录令牌、API Key 与鉴权头进行脱敏处理，不会记录完整凭据。
          </p>
        </section>

        <section id="third-party" class="doc-section">
          <h2 class="doc-section-title">3. 第三方网络服务清单</h2>
          <p class="doc-paragraph">
            仅当你启用对应功能时，客户端才会直接向以下第三方服务发起 HTTPS 请求：
          </p>
          <div class="doc-table-wrap">
            <table class="doc-table">
              <thead>
                <tr>
                  <th scope="col">服务名称</th>
                  <th scope="col">用途</th>
                  <th scope="col">发送内容</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="service in thirdPartyServices" :key="service.name">
                  <td class="doc-table-name">{{ service.name }}</td>
                  <td>{{ service.purpose }}</td>
                  <td>{{ service.payload }}</td>
                </tr>
              </tbody>
            </table>
          </div>
        </section>

        <section id="userscript" class="doc-section">
          <h2 class="doc-section-title">4. 篡改猴脚本说明</h2>
          <p class="doc-paragraph">
            配套脚本「Pawland 额度同步桥接」为可选组件，仅在你需要监控 Gemini、Antigravity、Stitch、WorkBuddy 或 DeepSeek 等网页模型用量时安装。脚本在浏览器内读取已登录页面的用量或余额数值后，仅通过
            <span class="doc-code">http://127.0.0.1</span>
            本机回环端口推送给 Pawland 客户端，Cookie 与完整会话令牌始终留在你的浏览器内。
          </p>
        </section>

        <section id="deletion" class="doc-section">
          <h2 class="doc-section-title">5. 数据清理与删除方式</h2>
          <p class="doc-paragraph">
            你可以在「设置」窗口中随时清除已保存的 API Key 或切换回离线区划表；卸载 Microsoft Store 版本时系统将自动清理应用沙盒数据，便携版只需直接删除配置存储目录即可彻底清除全部本地数据。
          </p>
        </section>

        <section id="audit" class="doc-section">
          <h2 class="doc-section-title">6. 开源审计与联系反馈</h2>
          <p class="doc-paragraph">
            Pawland 基于 MIT 协议完全开源，所有网络请求与本地加密逻辑均可在 GitHub 仓库公开审计。如有任何隐私疑问或安全建议，欢迎前往
            <a
              :href="site.issues"
              target="_blank"
              rel="noopener noreferrer"
              class="doc-link"
            >GitHub Issues</a>
            提交反馈。
          </p>
        </section>
      </article>
    </div>
  </div>
</template>
