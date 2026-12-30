<script setup lang="ts">
import { VfkAnchorButton } from '@yysubs/vue-fluent-kit/anchor-button'
import SiteIcon from '../components/SiteIcon.vue'
import { site } from '../site'

const tocItems = [
  { href: '#install', label: '1. 安装与系统要求' },
  { href: '#browser-sync', label: '2. 浏览器同步扩展与篡改猴脚本配对指南' },
  { href: '#weather', label: '3. 天气服务与定位配置' },
  { href: '#faq', label: '4. 常见问题' },
  { href: '#feedback', label: '5. 问题反馈与开源支持' },
]

const summaryItems = [
  {
    label: '01 · 双渠道安装',
    text: '支持 Windows 10 1903 及以上与 Windows 11 64 位，提供商店版与便携版。',
  },
  {
    label: '02 · 一键配对同步',
    text: '配合浏览器同步扩展（推荐）或篡改猴脚本经 127.0.0.1 本机回环推送，无需配置云端账号。',
  },
  {
    label: '03 · 故障排查与反馈',
    text: '可在「通用设置」打开脱敏日志目录，或通过 GitHub Issues 提交问题。',
  },
]
</script>

<template>
  <div class="doc-page">
    <header class="doc-header">
      <div class="doc-meta-row">
        <span class="doc-eyebrow">SUPPORT · {{ site.version }}</span>
        <span class="doc-updated">更新日期：2026 年 12 月</span>
      </div>
      <h1 class="doc-title">Pawland（爪爪岛）使用支持</h1>
      <p class="doc-subtitle">
        涵盖系统要求、安装方式、浏览器同步扩展与篡改猴脚本配对、天气定位配置与常见问题说明。
      </p>
    </header>

    <section aria-label="支持核心指引" class="doc-summary">
      <div v-for="item in summaryItems" :key="item.label" class="doc-summary-item">
        <span class="doc-summary-label">{{ item.label }}</span>
        <p class="doc-summary-text">{{ item.text }}</p>
      </div>
    </section>

    <div class="doc-layout">
      <aside aria-label="使用支持目录" class="doc-toc">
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
        <section id="install" class="doc-section">
          <h2 class="doc-section-title">1. 安装与系统要求</h2>
          <p class="doc-paragraph">
            Pawland 支持 Windows 10（1903 及以上）与 Windows 11 64 位操作系统；推荐在 Windows 11 上运行，以获得完整的 Fluent 2、Mica 与 Acrylic 原生界面体验。
          </p>
          <ul class="doc-list">
            <li>
              <strong>Microsoft Store 商店版：</strong>前往
              <a
                :href="site.storeUrl"
                target="_blank"
                rel="noopener noreferrer"
                class="doc-link"
              >Microsoft Store</a>
              一键安装，支持自动更新与系统托管开机自启动，配置文件由应用沙盒统一管理。
            </li>
            <li>
              <strong>GitHub Releases 免安装便携版：</strong>前往
              <a
                :href="site.releasesUrl"
                target="_blank"
                rel="noopener noreferrer"
                class="doc-link"
              >GitHub Releases</a>
              下载 x64 ZIP 压缩包解压即可运行，已内置 .NET 10 运行时（无需额外安装运行库），并支持在「通用设置」中自定义数据存储目录，方便随文件夹迁移配置；可在「通用设置」开启开机自启动。
            </li>
          </ul>
        </section>

        <section id="browser-sync" class="doc-section">
          <h2 class="doc-section-title">2. 浏览器同步扩展与篡改猴脚本配对指南</h2>
          <p class="doc-paragraph">
            如需在灵动岛查看 Gemini、Antigravity、Stitch、Google Flow、Gemini API、WorkBuddy 与 DeepSeek 等网页源的模型用量，请任选以下方式完成本地桥接配对（同时启用时由扩展优先接管）：
          </p>
          <ol class="doc-steps">
            <li>
              <strong>方式一：浏览器同步扩展（推荐，0 标签页后台常驻）</strong>——前往
              <a
                :href="site.edgeAddonsUrl"
                target="_blank"
                rel="noopener noreferrer"
                class="doc-link"
              >Microsoft Edge 加载项</a>
              一键安装「Pawland 额度同步」扩展（支持自动更新）；Chrome 用户或开发者模式可从
              <a
                :href="site.releasesUrl"
                target="_blank"
                rel="noopener noreferrer"
                class="doc-link"
              >GitHub Releases</a>
              下载扩展压缩包并解压，参照
              <a
                :href="site.extensionGuideUrl"
                target="_blank"
                rel="noopener noreferrer"
                class="doc-link"
              >扩展安装说明</a>
              手动加载。
            </li>
            <li>
              <strong>方式二：篡改猴脚本（备选）</strong>——在浏览器中安装「篡改猴」（Tampermonkey）等用户脚本管理器扩展，再前往
              <a
                :href="site.userscriptUrl"
                target="_blank"
                rel="noopener noreferrer"
                class="doc-link"
              >GreasyFork 安装「Pawland 额度同步桥接」</a>
              脚本。
            </li>
            <li>
              打开 Pawland 设置窗口，进入「模型用量」设置页并点击「一键配对」，浏览器将自动打开本机配对页面完成授权。
            </li>
            <li>
              配对完成后打开 <span class="doc-code">http://127.0.0.1:19820/settings</span>（或在扩展弹窗点击「管理账号与设置」、在篡改猴菜单点击「管理浏览器账号与设置」），添加需要同步的账号并保存即可。
            </li>
          </ol>
          <p class="doc-paragraph">
            OpenCode Go 直接在「模型用量」设置页填写 API Key 即可直连查询，无需安装浏览器扩展或篡改猴脚本。使用篡改猴脚本时，如希望在未打开上述网页源时维持定时同步，可固定本机 <span class="doc-code">/settings</span> 标签页或在脚本管理器的「用户匹配」中添加常用网页。
          </p>
        </section>

        <section id="weather" class="doc-section">
          <h2 class="doc-section-title">3. 天气服务与定位配置</h2>
          <p class="doc-paragraph">
            「天气服务」支持两条数据路径：免 API Key 直连的 Open-Meteo，以及支持填写「专属 Host」与「API Key」的高精度和风天气（凭据经 Windows 本地加密保存）。
          </p>
          <p class="doc-paragraph">
            客户端内置 2,849 条中国大陆区县级坐标对照表，支持中文、全拼、简拼与六位区划代码快速检索；同时支持手动点击自动定位当前城市。当关闭灵动岛天气模块时，客户端会保持网络静默，不发起任何天气或定位请求。
          </p>
        </section>

        <section id="faq" class="doc-section">
          <h2 class="doc-section-title">4. 常见问题</h2>
          <ul class="doc-list">
            <li>
              <strong>鼠标穿透模式下如何展开或拖动灵动岛？</strong>开启鼠标穿透后，灵动岛默认不遮挡下方窗口操作；将鼠标悬停片刻即可唤醒展开卡片，按住
              <span class="doc-code">Alt</span>
              键可临时接管拖动位置与右键菜单，移开鼠标后自动收起。
            </li>
            <li>
              <strong>全屏应用或游戏时灵动岛会遮挡画面吗？</strong>不会。检测到前台进入全屏应用时，灵动岛会自动隐藏避让，退出全屏后自动恢复显示。
            </li>
            <li>
              <strong>如何更换配置目录、查看日志或清除本地数据？</strong>便携版可在「通用设置」自定义数据存储目录并打开按天脱敏的诊断日志目录；在设置页可随时清除已保存的 API Key 或取消浏览器配对；卸载商店版或删除便携版数据目录即可清除全部本地数据。
            </li>
            <li>
              <strong>桌面小猫功能何时上线？</strong>桌面小猫正在重新设计，即将推出，届时将与灵动岛共享形态切换与边缘吸附体验。
            </li>
          </ul>
        </section>

        <section id="feedback" class="doc-section">
          <h2 class="doc-section-title">5. 问题反馈与开源支持</h2>
          <p class="doc-paragraph">
            遇到异常或功能建议时，可在「通用设置」打开本地日志目录并附带当日脱敏日志信息（日志已自动隐藏登录令牌、API Key 与鉴权头），前往 GitHub Issues 提交反馈，或在 GitHub 仓库查阅源码与版本说明。
          </p>
          <div class="doc-actions">
            <VfkAnchorButton
              :href="site.issues"
              target="_blank"
              rel="noopener noreferrer"
              appearance="primary"
              class="paw-button"
            >
              前往 GitHub Issues 反馈
              <template #end>
                <SiteIcon name="arrow-up-right" :size="16" />
              </template>
            </VfkAnchorButton>
            <VfkAnchorButton
              :href="site.repo"
              target="_blank"
              rel="noopener noreferrer"
              appearance="secondary"
              class="paw-button"
            >
              查看 GitHub 仓库
              <template #end>
                <SiteIcon name="arrow-up-right" :size="16" />
              </template>
            </VfkAnchorButton>
          </div>
        </section>
      </article>
    </div>
  </div>
</template>
