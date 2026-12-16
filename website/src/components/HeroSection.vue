<script setup lang="ts">
import { VfkAnchorButton } from '@yysubs/vue-fluent-kit/anchor-button'
import { VfkBadge } from '@yysubs/vue-fluent-kit/badge'
import { site } from '../site'
import SiteIcon from './SiteIcon.vue'
</script>

<template>
  <section class="hero" aria-labelledby="hero-title">
    <div class="hero-inner">
      <VfkBadge
        appearance="ghost"
        shape="circular"
        size="large"
        class="hero-badge mono"
      >
        Windows 11 · 原生 Fluent 2 · .NET 10
      </VfkBadge>

      <h1 id="hero-title" class="hero-title">
        安静贴在屏幕边缘，天气与模型用量一眼可见。
      </h1>

      <p class="hero-desc">
        Pawland（爪爪岛）是一款开源的 Windows 11 原生桌面灵动岛。置顶不抢焦点、全屏自动避让、高
        DPI 多屏自适应，静止时自动停止渲染，CPU 占用接近 0%，凭据本地加密不离开你的电脑。
      </p>

      <div class="hero-actions">
        <VfkAnchorButton href="#download" appearance="primary" class="paw-button">
          <template #start>
            <SiteIcon name="download" :size="18" />
          </template>
          获取 Pawland
        </VfkAnchorButton>
        <VfkAnchorButton
          :href="site.repo"
          target="_blank"
          rel="noopener noreferrer"
          appearance="secondary"
          class="paw-button"
        >
          查看 GitHub 源码
        </VfkAnchorButton>
      </div>
    </div>
  </section>
</template>

<style scoped>
.hero {
  max-width: 1120px;
  margin: 0 auto;
  padding: 64px 24px 32px;
}

.hero-inner {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 24px;
  max-width: 768px;
  margin: 0 auto;
  text-align: center;
}

.hero-badge {
  display: inline-flex;
  align-items: center;
  min-width: 0;
  height: auto;
  padding: 4px 12px;
  border-radius: 9999px;
  background: var(--surface-container);
  border: 1px solid var(--outline-variant);
  color: var(--primary);
  font-family: var(--font-mono);
  font-size: 13px;
  font-weight: 500;
  line-height: 18px;
}

.hero-title {
  font-family: var(--font-display);
  font-size: 32px;
  font-weight: 700;
  line-height: 38px;
  letter-spacing: -0.5px;
  color: var(--on-surface);
  text-wrap: balance;
}

.hero-desc {
  font-size: 16px;
  line-height: 26px;
  color: var(--on-surface-variant);
  text-wrap: pretty;
}

.hero-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: center;
  gap: 16px;
  padding-top: 4px;
}

@media (min-width: 768px) {
  .hero-title {
    font-size: 48px;
    line-height: 56px;
    letter-spacing: -1px;
  }
}
</style>
