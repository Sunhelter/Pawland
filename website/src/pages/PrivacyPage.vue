<script setup lang="ts">
import { site } from '../site'

const tocItems = [
  { href: '#no-collect', label: '1. 我们不收集的数据' },
  { href: '#local-storage', label: '2. 本地存储与日志脱敏' },
  { href: '#third-party', label: '3. 第三方网络服务清单' },
  { href: '#browser-sync', label: '4. 浏览器同步扩展与篡改猴脚本说明' },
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
    text: '浏览器同步扩展与篡改猴脚本仅经 127.0.0.1 本机回环推送只读用量数据，Cookie、登录令牌与结算账号标识永不离开浏览器。',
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

const browserSources = [
  { name: 'Gemini', host: 'gemini.google.com', note: '按对应 Google 账号读取用量接口' },
  { name: 'Antigravity', host: 'antigravity.google.com / aicode.clients6.google.com', note: '内存读取 Cookie 生成请求签名查询额度' },
  { name: 'Stitch', host: 'stitch.google.com', note: '按账号提取页面令牌查询额度' },
  { name: 'Google Flow', host: 'flow.google.com', note: '按账号读取剩余点数与套餐等级' },
  { name: 'Gemini API', host: 'aistudio.google.com / alkalimakersuite-pa.clients6.google.com / cloudconsole-pa.clients6.google.com / payments.google.com', note: '查询结算账号赠金、本月账面费用与预付充值余额' },
  { name: 'WorkBuddy', host: 'www.workbuddy.cn / *.codebuddy.cn', note: '查询积分汇总与资源包明细' },
  { name: 'DeepSeek', host: 'platform.deepseek.com', note: '读取登录令牌查询余额与当日用量' },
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
        本隐私政策适用于 Microsoft Store 及 GitHub Releases 发布的 Pawland {{ site.version }} Windows 桌面客户端，以及配套的「Pawland 额度同步」浏览器同步扩展（Chrome / Edge）与「Pawland 额度同步桥接」篡改猴脚本。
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
            Pawland 桌面客户端、浏览器同步扩展与篡改猴脚本均不包含任何账号体系、遥测统计、崩溃自动上报或广告追踪组件。我们不会收集、上传、出售或向任何第三方共享你的设备标识符、使用习惯、屏幕内容、按键记录、聊天正文、网页浏览历史或浏览器登录凭据。
          </p>
        </section>

        <section id="local-storage" class="doc-section">
          <h2 class="doc-section-title">2. 本地存储与日志脱敏</h2>
          <p class="doc-paragraph">
            应用配置、城市选择与缓存的天气 / 模型用量快照仅保存在你本机的配置目录中（便携版支持自定义存储路径）。和风天气 API Key、OpenCode Go API Key 与本机回环配对令牌均通过 Windows 本地加密机制保护后保存，仅当前 Windows 用户账户可解密读取。
          </p>
          <p class="doc-paragraph">
            诊断日志按天写入本地文件并自动定期清理；桌面端与浏览器端同步日志输出前均会对登录令牌、API Key、邮箱与鉴权头进行脱敏处理，不会记录完整凭据。
          </p>
        </section>

        <section id="third-party" class="doc-section">
          <h2 class="doc-section-title">3. 第三方网络服务清单</h2>
          <p class="doc-paragraph">
            仅当你启用对应功能时，桌面客户端才会直接向以下第三方服务发起 HTTPS 请求：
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

        <section id="browser-sync" class="doc-section">
          <h2 class="doc-section-title">4. 浏览器同步扩展与篡改猴脚本说明</h2>
          <p class="doc-paragraph">
            「Pawland 额度同步」浏览器同步扩展（Chrome / Edge，推荐）与「Pawland 额度同步桥接」篡改猴脚本（备选）均为可选组件，仅在你需要监控以下网页源的模型用量时安装与配对：
          </p>
          <div class="doc-table-wrap">
            <table class="doc-table">
              <thead>
                <tr>
                  <th scope="col">来源</th>
                  <th scope="col">访问域名</th>
                  <th scope="col">用途说明</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="source in browserSources" :key="source.name">
                  <td class="doc-table-name">{{ source.name }}</td>
                  <td><span class="doc-code">{{ source.host }}</span></td>
                  <td>{{ source.note }}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <p class="doc-paragraph">
            扩展与脚本还会按需访问
            <span class="doc-code">accounts.google.com</span>
            读取当前浏览器已登录的 Google 账号列表，仅用于你在本机配置页主动点选账号，以及在多 Google 账号场景下实时核对邮箱与登录顺序，防止串号。上述扫描结果不会自动加入账号清单，也不会上报未添加的账号。
          </p>
          <p class="doc-paragraph">
            所有数据处理均在你的浏览器本地与本机回环地址
            <span class="doc-code">http://127.0.0.1</span>
            之间完成：
          </p>
          <ul class="doc-list">
            <li>Cookie、会话令牌（如 DeepSeek 登录令牌）、按账号隔离的页面令牌与结算账号标识仅保存在浏览器私有存储中，绝不离开浏览器或写入发往 <span class="doc-code">127.0.0.1</span> 的业务请求体。</li>
            <li>浏览器扩展申请的 <span class="doc-code">cookies</span> 权限仅用于在后台内存中生成 Google 官方用量接口所需的请求签名；<span class="doc-code">declarativeNetRequestWithHostAccess</span> 仅创建限定 <span class="doc-code">tabIds: [-1]</span> 的会话规则修正扩展自身后台请求的 <span class="doc-code">Origin</span> / <span class="doc-code">Referer</span>，不影响任何用户浏览标签页。</li>
            <li>Google 账号头像地址仅放行官方头像域名（<span class="doc-code">googleusercontent.com</span> / <span class="doc-code">ggpht.com</span>）并仅用于本机配置页展示，不写入日志。</li>
            <li>不包含任何远程加载代码，不上传数据至开发者或第三方分析服务器，不出售或转移用户数据，不读取聊天内容，不追踪浏览历史。</li>
          </ul>
        </section>

        <section id="deletion" class="doc-section">
          <h2 class="doc-section-title">5. 数据清理与删除方式</h2>
          <p class="doc-paragraph">
            你可以在 Pawland「设置」窗口中随时清除已保存的 API Key、取消浏览器配对或切换回离线区划表；卸载 Microsoft Store 版本时系统将自动清理应用沙盒数据，便携版只需直接删除配置存储目录即可彻底清除全部本地数据。
          </p>
          <p class="doc-paragraph">
            对于浏览器同步扩展与篡改猴脚本，可在浏览器本机配置页（<span class="doc-code">http://127.0.0.1:19820/settings</span>）中删除已配置账号、清理缓存或清空同步日志；在浏览器中直接卸载扩展或移除脚本即可彻底删除其私有存储中的全部本地数据。
          </p>
        </section>

        <section id="audit" class="doc-section">
          <h2 class="doc-section-title">6. 开源审计与联系反馈</h2>
          <p class="doc-paragraph">
            Pawland 桌面客户端、浏览器同步扩展与篡改猴脚本均基于 MIT 协议完全开源，所有网络请求与本地加密逻辑均可在 GitHub 仓库公开审计。如有任何隐私疑问或安全建议，欢迎前往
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
