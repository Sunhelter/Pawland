<script setup lang="ts">
import { VfkAnchorButton } from '@yysubs/vue-fluent-kit/anchor-button'
import { VfkBadge } from '@yysubs/vue-fluent-kit/badge'
import { VfkTag } from '@yysubs/vue-fluent-kit/tag'
import { site } from '../site'
import SiteIcon from './SiteIcon.vue'
</script>

<template>
  <section id="download" class="download" aria-labelledby="download-title">
    <div class="download-heading">
      <span class="eyebrow mono">GET PAWLAND</span>
      <h2 id="download-title" class="download-title">下载安装 {{ site.version }}</h2>
    </div>

    <div class="download-grid">
      <article class="download-card download-card--base">
        <header class="download-card-header">
          <div class="download-card-top">
            <span class="eyebrow mono">MICROSOFT STORE</span>
            <VfkBadge appearance="ghost" shape="circular" class="recommend-badge">推荐</VfkBadge>
          </div>
          <h3 class="download-card-title">Microsoft Store</h3>
          <p class="download-card-desc">
            通过微软商店一键安装，支持自动更新与系统托管开机自启动，开箱即用无需额外配置运行库。
          </p>
        </header>
        <footer class="download-card-footer">
          <VfkAnchorButton
            :href="site.storeUrl"
            target="_blank"
            rel="noopener noreferrer"
            appearance="primary"
            class="paw-button store-button"
          >
            <template #start>
              <SiteIcon name="store" :size="18" />
            </template>
            前往 Microsoft Store
          </VfkAnchorButton>
        </footer>
      </article>

      <article class="download-card download-card--low">
        <header class="download-card-header">
          <div class="download-card-top">
            <span class="eyebrow eyebrow--muted mono">PORTABLE ARCHIVE</span>
          </div>
          <h3 class="download-card-title">GitHub Releases 便携版（x64 ZIP）</h3>
          <p class="download-card-desc">
            解压即用免安装，已内置 .NET 10 运行时，支持自定义配置目录随身携带。
          </p>
        </header>
        <footer class="download-card-footer">
          <VfkAnchorButton
            :href="site.releasesUrl"
            target="_blank"
            rel="noopener noreferrer"
            appearance="secondary"
            class="paw-button"
          >
            <template #start>
              <SiteIcon name="archive" :size="18" />
            </template>
            下载便携版
          </VfkAnchorButton>
        </footer>
      </article>
    </div>

    <div class="script-bar">
      <div class="script-text">
        <div class="script-title-row">
          <span class="script-title">网页模型用量同步：Edge 加载项扩展</span>
          <VfkBadge appearance="ghost" shape="circular" class="recommend-badge">推荐</VfkBadge>
        </div>
        <p class="script-desc">
          监控 Gemini、Antigravity、Stitch、Google Flow、Gemini API、WorkBuddy 与 DeepSeek 等网页源时安装；推荐前往 Microsoft Edge 加载项一键安装「Pawland 额度同步」扩展（支持自动更新、0 标签页后台常驻与多 Google 账号管理）。Chrome 用户可参照扩展说明手动加载，也可选用篡改猴脚本作为备选。Cookie 永不离开浏览器。
        </p>
      </div>
      <div class="script-actions">
        <VfkAnchorButton
          :href="site.edgeAddonsUrl"
          target="_blank"
          rel="noopener noreferrer"
          appearance="primary"
          class="paw-button store-button"
        >
          <template #start>
            <SiteIcon name="extension" :size="18" />
          </template>
          前往 Edge 加载项
        </VfkAnchorButton>
        <a
          :href="site.extensionGuideUrl"
          target="_blank"
          rel="noopener noreferrer"
          class="text-button"
        >
          <span>Chrome / 手动加载</span>
          <SiteIcon name="arrow-up-right" :size="16" />
        </a>
        <a
          :href="site.userscriptUrl"
          target="_blank"
          rel="noopener noreferrer"
          class="text-button"
        >
          <span>GreasyFork 脚本</span>
          <SiteIcon name="arrow-up-right" :size="16" />
        </a>
      </div>
    </div>

    <div class="teaser-strip">
      <div class="teaser-text">
        <span class="teaser-title">桌面小猫</span>
        <p class="teaser-desc">
          2D 矢量陪伴小猫即将推出，与灵动岛共享形态切换，支持顶边弹簧吸附与键鼠联动，关闭即释放渲染资源。
        </p>
      </div>
      <VfkTag
        appearance="filled"
        size="small"
        shape="circular"
        class="teaser-tag"
      >
        即将推出
      </VfkTag>
    </div>
  </section>
</template>

<style scoped>
.download {
  display: flex;
  flex-direction: column;
  gap: 24px;
  max-width: 1120px;
  margin: 0 auto;
  padding: 0 24px 64px;
}

.download-heading {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.eyebrow {
  font-size: 13px;
  line-height: 18px;
  letter-spacing: 0.01em;
  color: var(--primary);
}

.eyebrow--muted {
  color: var(--on-surface-variant);
}

.download-title {
  font-family: var(--font-display);
  font-size: 32px;
  font-weight: 600;
  line-height: 40px;
  letter-spacing: -0.5px;
  color: var(--on-surface);
}

.download-grid {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 24px;
  align-items: stretch;
}

.download-card {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  gap: 24px;
  min-width: 0;
  padding: 32px;
  border-radius: 8px;
  border: 1px solid var(--outline-variant);
  background: var(--card-base);
}

.download-card--low {
  background: var(--card-low);
}

.download-card-header {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.download-card-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.recommend-badge {
  display: inline-flex;
  align-items: center;
  min-width: 0;
  height: auto;
  padding: 2px 10px;
  border-radius: 9999px;
  background: var(--surface-variant);
  color: var(--primary);
  font-family: var(--font-body);
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
}

.download-card-title {
  font-family: var(--font-display);
  font-size: 24px;
  font-weight: 600;
  line-height: 32px;
  letter-spacing: -0.25px;
  color: var(--on-surface);
  text-wrap: balance;
}

.download-card-desc {
  font-size: 14px;
  line-height: 22px;
  color: var(--on-surface-variant);
}

.download-card-footer {
  padding-top: 16px;
  border-top: 1px solid var(--outline-variant);
}

.store-button {
  max-width: 100%;
  height: auto;
  min-height: 40px;
  padding-top: 8px;
  padding-bottom: 8px;
}

.script-bar {
  display: flex;
  flex-direction: column;
  gap: 16px;
  padding: 24px;
  border-radius: 8px;
  background: var(--card-low);
  border: 1px solid var(--outline-variant);
}

.script-text {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.script-title-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.script-title {
  font-size: 18px;
  font-weight: 600;
  line-height: 26px;
  color: var(--on-surface);
}

.script-desc {
  font-size: 14px;
  line-height: 22px;
  color: var(--on-surface-variant);
}

.script-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  flex-shrink: 0;
}

.text-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  align-self: flex-start;
  gap: 4px;
  flex-shrink: 0;
  padding: 8px 16px;
  border-radius: 4px;
  background: var(--control-surface);
  border: 1px solid var(--outline-variant);
  color: var(--on-surface);
  font-family: var(--font-body);
  font-size: 14px;
  font-weight: 500;
  line-height: 20px;
  white-space: nowrap;
  transition: border-color 120ms ease-out;
}

.text-button:hover {
  border-color: var(--primary);
}

.teaser-strip {
  display: flex;
  flex-direction: column;
  gap: 16px;
  padding: 24px;
  border-radius: 8px;
  border: 1px dashed var(--outline);
  background: var(--surface);
}

.teaser-text {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.teaser-title {
  font-size: 18px;
  font-weight: 600;
  line-height: 26px;
  color: var(--on-surface);
}

.teaser-desc {
  font-size: 14px;
  line-height: 22px;
  color: var(--on-surface-variant);
}

.teaser-tag {
  align-self: flex-start;
  flex-shrink: 0;
  --vfk-tag-height: 24px;
  --vfk-tag-padding-start: 12px;
  --vfk-tag-padding-end: 12px;
  --vfk-tag-background: var(--surface-container);
  --vfk-tag-foreground: var(--on-surface-variant);
  --vfk-tag-border-color: transparent;
  --vfk-tag-font-size: 12px;
  --vfk-tag-line-height: 16px;
  font-family: var(--font-mono);
  font-weight: 500;
}

@media (min-width: 640px) {
  .script-bar,
  .teaser-strip {
    flex-direction: row;
    align-items: center;
    justify-content: space-between;
  }

  .text-button,
  .teaser-tag {
    align-self: center;
  }
}

@media (min-width: 768px) {
  .download-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 520px) {
  .download-card {
    padding: 24px;
  }
}
</style>
