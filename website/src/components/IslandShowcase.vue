<script setup lang="ts">
import { ref } from 'vue'
import { VfkTab, VfkTabList } from '@yysubs/vue-fluent-kit/tabs'
import { VfkThemeProvider } from '@yysubs/vue-fluent-kit/theme'
import { resolveUsageTone } from '../usage'
import SiteIcon from './SiteIcon.vue'
import UsageRing from './UsageRing.vue'

type DockMode = 'notch' | 'floating'
type CardPage = 1 | 2
type UsageStyle = 'ring' | 'numeric'
type IslandTheme = 'light' | 'dark'

interface UsageSource {
  id: string
  name: string
  letter: string
  outer: number
  inner: number
  tickAngle: number
}

const usageSources: UsageSource[] = [
  { id: 'gemini', name: 'Gemini', letter: 'G', outer: 32, inner: 45, tickAngle: 140 },
  { id: 'antigravity', name: 'Antigravity', letter: 'A', outer: 84, inner: 60, tickAngle: 210 },
  { id: 'opencode', name: 'OpenCode Go', letter: 'O', outer: 18, inner: 25, tickAngle: 95 },
]

const dockMode = ref<DockMode>('notch')
const cardPage = ref<CardPage>(2)
const usageStyle = ref<UsageStyle>('ring')
const islandTheme = ref<IslandTheme>('dark')
const updatedAt = ref('14:20')

function setDockMode(value: string): void {
  if (value === 'notch' || value === 'floating') {
    dockMode.value = value
  }
}

function togglePage(): void {
  cardPage.value = cardPage.value === 2 ? 1 : 2
}

function setPage(page: CardPage): void {
  cardPage.value = page
}

function toggleUsageStyle(): void {
  usageStyle.value = usageStyle.value === 'ring' ? 'numeric' : 'ring'
  if (cardPage.value !== 2) {
    cardPage.value = 2
  }
}

function toggleIslandTheme(): void {
  islandTheme.value = islandTheme.value === 'dark' ? 'light' : 'dark'
}

function refreshUpdatedAt(): void {
  const now = new Date()
  const hours = String(now.getHours()).padStart(2, '0')
  const minutes = String(now.getMinutes()).padStart(2, '0')
  updatedAt.value = `${hours}:${minutes}`
}
</script>

<template>
  <section id="demo" class="demo-section" aria-label="v1.0.0 实机交互演示">
    <div class="demo-panel">
      <div class="demo-header">
        <VfkTabList
          :model-value="dockMode"
          class="mode-tablist"
          appearance="transparent"
          size="small"
          aria-label="灵动岛形态切换"
          @update:model-value="setDockMode"
        >
          <VfkTab value="notch">
            <template #start>
              <SiteIcon name="notch" :size="16" />
            </template>
            <span class="mode-tab-label">刘海附着态</span>
          </VfkTab>
          <VfkTab value="floating">
            <template #start>
              <SiteIcon name="floating" :size="16" />
            </template>
            <span class="mode-tab-label">悬浮岛态</span>
          </VfkTab>
        </VfkTabList>

        <div class="telemetry">
          <span class="telemetry-dot" aria-hidden="true" />
          <span class="mono tabular">静止 0% CPU · 置顶不抢焦点</span>
        </div>
      </div>

      <div class="stage">
        <VfkThemeProvider :theme="islandTheme" class="island-preview">
          <div class="dock-wrap" :class="{ 'dock-wrap--floating': dockMode === 'floating' }">
            <div class="island-line">
              <svg
                v-if="dockMode === 'notch'"
                class="notch-ear notch-ear--left"
                width="9"
                height="8"
                viewBox="0 0 9 8"
                aria-hidden="true"
              >
                <path class="notch-ear-fill" d="M 0 0 L 9 0 L 9 8 L 8 8 A 8 8 0 0 0 0 0 Z" />
                <path class="notch-ear-line" d="M 8 8 A 8 8 0 0 0 0 0" />
              </svg>

              <div
                class="collapsed-island"
                :class="dockMode === 'notch' ? 'collapsed-island--notch' : 'collapsed-island--floating'"
              >
                <img class="island-logo" src="/logo.png" alt="" width="20" height="20" />
                <div class="island-weather">
                  <SiteIcon name="sun" :size="15" />
                  <span class="tabular">晴 24°</span>
                </div>
                <span class="island-divider" aria-hidden="true" />
                <div class="mini-rings">
                  <UsageRing
                    v-for="source in usageSources"
                    :key="source.id"
                    mini
                    :outer="source.outer"
                    :inner="source.inner"
                    :label="`${source.name} 用量 ${source.outer}% / ${source.inner}%`"
                  />
                </div>
                <span class="island-balance mono tabular">1,280 · ¥42.50</span>
              </div>

              <svg
                v-if="dockMode === 'notch'"
                class="notch-ear notch-ear--right"
                width="9"
                height="8"
                viewBox="0 0 9 8"
                aria-hidden="true"
              >
                <path class="notch-ear-fill" d="M 0 0 L 9 0 A 8 8 0 0 0 1 8 L 0 8 Z" />
                <path class="notch-ear-line" d="M 9 0 A 8 8 0 0 0 1 8" />
              </svg>
            </div>
          </div>

          <div class="card-wrap">
            <div class="expanded-card">
              <div class="card-top">
                <div class="card-identity">
                  <img class="card-logo" src="/logo.png" alt="" width="28" height="28" />
                  <div class="card-title-group">
                    <span class="card-title">爪爪岛</span>
                    <span class="card-updated mono tabular" role="status">更新于 {{ updatedAt }}</span>
                  </div>
                </div>
                <button
                  type="button"
                  class="icon-action"
                  aria-label="刷新演示数据"
                  title="刷新演示数据"
                  @click="refreshUpdatedAt"
                >
                  <SiteIcon name="refresh" :size="16" />
                </button>
              </div>

              <div class="card-body">
                <button type="button" class="page-arrow" aria-label="上一页" @click="togglePage">
                  <SiteIcon name="chevron-left" :size="16" />
                </button>

                <div class="card-content">
                  <Transition name="card-page" mode="out-in">
                    <div v-if="cardPage === 2" key="usage" class="usage-grid">
                      <article
                        v-for="source in usageSources"
                        :key="source.id"
                        class="usage-card"
                      >
                        <UsageRing
                          v-if="usageStyle === 'ring'"
                          :outer="source.outer"
                          :inner="source.inner"
                          :letter="source.letter"
                          :tick-angle="source.tickAngle"
                          :label="`${source.name} 用量`"
                        />
                        <div
                          v-else
                          class="usage-numeric"
                          :class="`usage-numeric--${resolveUsageTone(source.outer, source.inner)}`"
                        >
                          <span class="usage-numeric-value mono tabular">{{ source.outer }}%</span>
                          <div class="usage-bar" aria-hidden="true">
                            <span class="usage-bar-fill" :style="{ width: `${source.outer}%` }" />
                          </div>
                        </div>
                        <span class="usage-name">{{ source.name }}</span>
                        <span class="usage-values mono tabular">
                          {{ source.outer }}% · {{ source.inner }}%
                        </span>
                      </article>

                      <article class="balance-card">
                        <span class="balance-name">WorkBuddy</span>
                        <div class="balance-value-row">
                          <span class="balance-value mono tabular">1,280</span>
                          <span class="balance-unit">积分</span>
                        </div>
                        <span class="balance-note">可用总积分 · 7 天内过期 120 积分</span>
                      </article>

                      <article class="balance-card">
                        <span class="balance-name">DeepSeek</span>
                        <div class="balance-value-row">
                          <span class="balance-value mono tabular">¥42.50</span>
                        </div>
                        <span class="balance-note">账户余额</span>
                      </article>
                    </div>

                    <div v-else key="weather" class="weather-page">
                      <div class="weather-main">
                        <div class="weather-main-left">
                          <SiteIcon name="sun" :size="28" class="weather-icon" />
                          <div class="weather-main-text">
                            <span class="weather-city">上海 · 晴 · 24°</span>
                            <span class="weather-range mono tabular">今日 18° / 27°</span>
                          </div>
                        </div>
                        <span class="weather-temp tabular">24°</span>
                      </div>
                      <div class="weather-metrics">
                        <div class="weather-metric">
                          <span class="metric-label">降水概率</span>
                          <span class="metric-value mono tabular">10%</span>
                        </div>
                        <div class="weather-metric">
                          <span class="metric-label">风向风力</span>
                          <span class="metric-value metric-value--text">东南风 2 级</span>
                        </div>
                        <div class="weather-metric">
                          <span class="metric-label">相对湿度</span>
                          <span class="metric-value mono tabular">48%</span>
                        </div>
                      </div>
                    </div>
                  </Transition>
                </div>

                <button type="button" class="page-arrow" aria-label="下一页" @click="togglePage">
                  <SiteIcon name="chevron-right" :size="16" />
                </button>
              </div>

              <div class="card-bottom">
                <span class="card-page-name">{{ cardPage === 2 ? '模型用量' : '天气' }}</span>
                <div class="card-page-meta">
                  <span class="card-page-num mono tabular">{{ cardPage }} / 2</span>
                  <div class="page-dots">
                    <button
                      type="button"
                      class="page-dot"
                      :class="{ 'page-dot--active': cardPage === 1 }"
                      aria-label="查看天气页"
                      :aria-current="cardPage === 1 ? 'true' : undefined"
                      @click="setPage(1)"
                    />
                    <button
                      type="button"
                      class="page-dot"
                      :class="{ 'page-dot--active': cardPage === 2 }"
                      aria-label="查看模型用量页"
                      :aria-current="cardPage === 2 ? 'true' : undefined"
                      @click="setPage(2)"
                    />
                  </div>
                </div>
              </div>
            </div>
          </div>
        </VfkThemeProvider>

        <div class="stage-controls">
          <div class="control-chips">
            <button type="button" class="chip" @click="togglePage">
              <SiteIcon name="swap" :size="15" />
              <span>切换天气 / 模型用量页</span>
            </button>
            <button type="button" class="chip" @click="toggleUsageStyle">
              <SiteIcon name="ring" :size="15" />
              <span>切换双环 / 数值风格</span>
            </button>
            <button type="button" class="chip" @click="toggleIslandTheme">
              <SiteIcon name="contrast" :size="15" />
              <span>切换浅色 / 深色岛体</span>
            </button>
          </div>
          <span class="stage-note mono">v1.0.0 实机交互演示</span>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.demo-section {
  width: 100%;
  max-width: 1120px;
  margin: 0 auto;
  padding: 0 24px 64px;
}

.demo-panel {
  display: flex;
  flex-direction: column;
  gap: 24px;
  padding: 24px;
  border-radius: 12px;
  background: var(--panel-bg);
  border: 1px solid var(--outline-variant);
}

.demo-header {
  display: flex;
  flex-direction: column;
  gap: 16px;
  padding-bottom: 16px;
  border-bottom: 1px solid var(--outline-variant);
}

.mode-tablist {
  display: inline-flex;
  align-items: center;
  align-self: flex-start;
  gap: 4px;
  padding: 4px;
  border-radius: 9999px;
  background: var(--surface-container);
  border: 1px solid var(--outline-variant);
  --colorCompoundBrandStroke: transparent;
  --colorNeutralStroke1Hover: transparent;
  --colorNeutralForegroundDisabled: transparent;
}

.mode-tablist :deep(fluent-tab) {
  min-height: 32px;
  padding: 6px 16px;
  gap: 8px;
  border-radius: 9999px;
  background-color: transparent;
  color: var(--on-surface-variant);
  font-family: var(--font-body);
  font-size: 14px;
  font-weight: 500;
  line-height: 20px;
  transition:
    background-color 120ms ease-out,
    color 120ms ease-out;
}

.mode-tablist :deep(fluent-tab[aria-selected='true']) {
  background-color: var(--inverse-surface);
  color: var(--inverse-on-surface);
}

.mode-tablist :deep(fluent-tab[aria-selected='false']:hover) {
  color: var(--on-surface);
}

.mode-tablist :deep(.vfk-slot-inline) {
  display: inline-flex;
  align-items: center;
  justify-content: center;
}

.telemetry {
  display: inline-flex;
  align-items: center;
  align-self: flex-start;
  gap: 8px;
  padding: 6px 12px;
  border-radius: 4px;
  background: var(--surface-container-low);
  border: 1px solid var(--outline-variant);
  color: var(--on-surface);
  font-size: 13px;
  line-height: 18px;
  white-space: nowrap;
}

.telemetry-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: var(--primary);
  flex-shrink: 0;
}

.stage {
  display: flex;
  flex-direction: column;
  min-height: 340px;
  border-radius: 8px;
  background: var(--stage-bg);
  border: 1px solid var(--outline-variant);
  overflow: hidden;
}

/* 局部岛体明暗预览：由 VfkThemeProvider 的 data-vfk-theme 驱动 */
.island-preview {
  display: flex;
  flex-direction: column;
  flex: 1;
  width: 100%;
}

.island-preview[data-vfk-theme='dark'] {
  --island-bg: #342f2e;
  --island-fg: #f8efed;
  --island-border: #8d7168;
  --island-divider: #8d7168;
  --island-accent: #ffb59d;
  --mini-ring-track: rgba(248, 239, 237, 0.22);
  --card-bg: #342f2e;
  --card-fg: #f8efed;
  --card-border: #8d7168;
  --card-line: #59413a;
  --card-subtle: #463f3e;
  --card-accent: #ffb59d;
  --ring-track: rgba(248, 239, 237, 0.2);
  --ring-tick: #ffb59d;
  --usage-normal: #4ade80;
  --usage-warning: #facc15;
  --usage-warning-arc: #facc15;
  --usage-danger: #f87171;
}

.island-preview[data-vfk-theme='light'] {
  --island-bg: #ffffff;
  --island-fg: #1e1b1a;
  --island-border: #e1bfb5;
  --island-divider: #e1bfb5;
  --island-accent: #9b2f00;
  --mini-ring-track: rgba(141, 113, 104, 0.28);
  --card-bg: #ffffff;
  --card-fg: #1e1b1a;
  --card-border: #e1bfb5;
  --card-line: #e1bfb5;
  --card-subtle: #f5ecea;
  --card-accent: #9b2f00;
  --ring-track: rgba(141, 113, 104, 0.3);
  --ring-tick: #9b2f00;
  --usage-normal: #107c10;
  --usage-warning: #b45309;
  --usage-warning-arc: #eab308;
  --usage-danger: #ba1a1a;
}

.dock-wrap {
  display: flex;
  justify-content: center;
  width: 100%;
  transition: padding-top 240ms cubic-bezier(0.2, 0, 0, 1);
}

.dock-wrap--floating {
  padding-top: 12px;
}

.island-line {
  display: flex;
  align-items: flex-start;
  justify-content: center;
  max-width: calc(100% - 16px);
}

.notch-ear {
  position: relative;
  z-index: 1;
  width: 9px;
  height: 8px;
  flex-shrink: 0;
  overflow: visible;
}

.notch-ear--left {
  margin-right: -1px;
}

.notch-ear--right {
  margin-left: -1px;
}

.notch-ear-fill {
  fill: var(--island-bg);
  transition: fill 120ms ease-out;
}

.notch-ear-line {
  fill: none;
  stroke: var(--island-border);
  stroke-width: 1;
  transition: stroke 120ms ease-out;
}

.collapsed-island {
  display: flex;
  align-items: center;
  gap: 8px;
  max-width: 100%;
  padding: 0 14px;
  background: var(--island-bg);
  color: var(--island-fg);
  border: 1px solid var(--island-border);
  transition:
    height 240ms cubic-bezier(0.2, 0, 0, 1),
    border-radius 240ms cubic-bezier(0.2, 0, 0, 1),
    background-color 120ms ease-out,
    color 120ms ease-out,
    border-color 120ms ease-out;
}

.collapsed-island--notch {
  height: 40px;
  border-top: 0;
  border-radius: 0 0 8px 8px;
}

.collapsed-island--floating {
  height: 36px;
  border-radius: 8px;
}

.island-logo {
  width: 20px;
  height: 20px;
  object-fit: contain;
  flex-shrink: 0;
}

.island-preview[data-vfk-theme='dark'] .island-logo,
.island-preview[data-vfk-theme='dark'] .card-logo {
  filter: invert(1);
}

.island-weather {
  display: flex;
  align-items: center;
  gap: 4px;
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
  white-space: nowrap;
}

.island-weather :deep(.site-icon) {
  color: var(--island-accent);
}

.island-divider {
  width: 1px;
  height: 16px;
  background: var(--island-divider);
  flex-shrink: 0;
}

.mini-rings {
  display: flex;
  align-items: center;
  gap: 4px;
  flex-shrink: 0;
}

.island-balance {
  font-size: 13px;
  line-height: 18px;
  white-space: nowrap;
}

.card-wrap {
  display: flex;
  justify-content: center;
  padding: 8px 16px 24px;
}

.expanded-card {
  display: flex;
  flex-direction: column;
  gap: 16px;
  width: 100%;
  max-width: 400px;
  padding: 16px;
  border-radius: 8px;
  background: var(--card-bg);
  color: var(--card-fg);
  border: 1px solid var(--card-border);
  transition:
    background-color 120ms ease-out,
    color 120ms ease-out,
    border-color 120ms ease-out;
}

.card-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.card-identity {
  display: flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.card-logo {
  width: 28px;
  height: 28px;
  object-fit: contain;
  flex-shrink: 0;
}

.card-title-group {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.card-title {
  font-size: 14px;
  font-weight: 500;
  line-height: 1.3;
}

.card-updated {
  font-size: 12px;
  line-height: 16px;
  opacity: 0.75;
}

.icon-action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 32px;
  height: 32px;
  flex-shrink: 0;
  padding: 0;
  border-radius: 4px;
  border: 1px solid var(--card-line);
  background: transparent;
  color: var(--card-fg);
  cursor: pointer;
  transition: border-color 120ms ease-out;
}

.icon-action:hover {
  border-color: var(--card-accent);
}

.card-body {
  display: flex;
  align-items: center;
  gap: 4px;
}

.page-arrow {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 28px;
  height: 28px;
  flex-shrink: 0;
  padding: 0;
  border-radius: 50%;
  border: 1px solid var(--card-line);
  background: transparent;
  color: var(--card-fg);
  cursor: pointer;
  transition: border-color 120ms ease-out;
}

.page-arrow:hover {
  border-color: var(--card-accent);
}

.card-content {
  flex: 1;
  min-width: 0;
}

.usage-grid {
  display: grid;
  grid-template-columns: repeat(6, minmax(0, 1fr));
  gap: 8px;
}

.usage-card {
  grid-column: span 2;
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 4px;
  min-width: 0;
  padding: 8px;
  border-radius: 8px;
  border: 1px solid var(--card-line);
  text-align: center;
}

.usage-card .ring--card {
  color: var(--card-fg);
}

.usage-numeric {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 4px;
  width: 100%;
  min-height: 40px;
  padding: 4px 0;
}

.usage-numeric--normal {
  --usage-tone-color: var(--usage-normal);
}

.usage-numeric--warning {
  --usage-tone-color: var(--usage-warning);
}

.usage-numeric--danger {
  --usage-tone-color: var(--usage-danger);
}

.usage-numeric-value {
  font-size: 18px;
  line-height: 26px;
  color: var(--usage-tone-color);
}

.usage-bar {
  width: 100%;
  height: 6px;
  border-radius: 9999px;
  background: var(--card-subtle);
  overflow: hidden;
}

.usage-bar-fill {
  display: block;
  height: 100%;
  border-radius: 9999px;
  background: var(--usage-tone-color);
}

.usage-name {
  max-width: 100%;
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
  white-space: nowrap;
}

.usage-values {
  font-size: 12px;
  line-height: 16px;
  opacity: 0.75;
  white-space: nowrap;
}

.balance-card {
  grid-column: span 3;
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  gap: 4px;
  min-width: 0;
  padding: 10px;
  border-radius: 8px;
  border: 1px solid var(--card-line);
}

.balance-name {
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
}

.balance-value-row {
  display: flex;
  align-items: baseline;
  gap: 4px;
}

.balance-value {
  font-size: 18px;
  line-height: 26px;
}

.balance-unit,
.balance-note {
  font-size: 12px;
  line-height: 16px;
  opacity: 0.75;
}

.weather-page {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.weather-main {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding: 12px;
  border-radius: 8px;
  border: 1px solid var(--card-line);
}

.weather-main-left {
  display: flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.weather-icon {
  color: var(--card-accent);
  flex-shrink: 0;
}

.weather-main-text {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.weather-city {
  font-size: 18px;
  font-weight: 600;
  line-height: 26px;
  white-space: nowrap;
}

.weather-range {
  font-size: 12px;
  line-height: 16px;
  opacity: 0.75;
  white-space: nowrap;
}

.weather-temp {
  font-family: var(--font-display);
  font-size: 24px;
  font-weight: 600;
  line-height: 32px;
  white-space: nowrap;
}

.weather-metrics {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
}

.weather-metric {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
  padding: 8px;
  border-radius: 8px;
  border: 1px solid var(--card-line);
}

.metric-label {
  font-size: 12px;
  line-height: 16px;
  opacity: 0.75;
  white-space: nowrap;
}

.metric-value {
  font-size: 14px;
  font-weight: 500;
  line-height: 20px;
  white-space: nowrap;
}

.card-bottom {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding-top: 4px;
  border-top: 1px solid var(--card-line);
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
}

.card-page-name,
.card-page-num {
  opacity: 0.8;
}

.card-page-meta {
  display: flex;
  align-items: center;
  gap: 8px;
}

.page-dots {
  display: flex;
  align-items: center;
  gap: 4px;
}

.page-dot {
  width: 6px;
  height: 6px;
  padding: 0;
  border: 0;
  border-radius: 9999px;
  background: var(--card-line);
  cursor: pointer;
  transition:
    width 160ms cubic-bezier(0.2, 0, 0, 1),
    background-color 120ms ease-out;
}

.page-dot--active {
  width: 12px;
  background: var(--card-accent);
}

.card-page-enter-active {
  transition:
    opacity 240ms cubic-bezier(0.2, 0, 0, 1),
    transform 240ms cubic-bezier(0.2, 0, 0, 1);
}

.card-page-leave-active {
  transition:
    opacity 160ms cubic-bezier(0.3, 0, 1, 1),
    transform 160ms cubic-bezier(0.3, 0, 1, 1);
}

.card-page-enter-from {
  opacity: 0;
  transform: translateY(4px);
}

.card-page-leave-to {
  opacity: 0;
  transform: translateY(-4px);
}

.stage-controls {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 16px 24px;
  background: var(--panel-bg);
  border-top: 1px solid var(--outline-variant);
}

.control-chips {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 6px 12px;
  border-radius: 9999px;
  background: var(--control-surface);
  border: 1px solid var(--outline-variant);
  color: var(--on-surface);
  font-family: var(--font-body);
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
  cursor: pointer;
  transition:
    border-color 120ms ease-out,
    color 120ms ease-out;
}

.chip:hover {
  border-color: var(--primary);
  color: var(--primary);
}

.stage-note {
  font-size: 13px;
  line-height: 18px;
  color: var(--on-surface-variant);
}

@media (min-width: 768px) {
  .demo-panel {
    padding: 32px;
  }

  .demo-header {
    flex-direction: row;
    align-items: center;
    justify-content: space-between;
  }

  .telemetry {
    align-self: auto;
  }

  .card-wrap {
    padding: 8px 24px 24px;
  }
}

@media (max-width: 639px) {
  .island-balance,
  .stage-note {
    display: none;
  }

  .demo-section {
    padding: 0 24px 48px;
  }
}

@media (max-width: 520px) {
  .demo-panel {
    padding: 12px;
    gap: 16px;
  }

  .demo-header {
    padding-bottom: 12px;
  }

  .island-line {
    max-width: calc(100% - 8px);
  }

  .collapsed-island {
    gap: 6px;
    padding: 0 10px;
  }

  .card-wrap {
    padding: 8px 8px 16px;
  }

  .expanded-card {
    gap: 12px;
    padding: 8px;
  }

  .card-body {
    gap: 2px;
  }

  .usage-grid {
    gap: 4px;
  }

  .usage-card {
    gap: 3px;
    padding: 6px 3px;
  }

  .usage-name {
    display: flex;
    align-items: center;
    justify-content: center;
    min-height: 28px;
    font-size: 11px;
    line-height: 14px;
    letter-spacing: -0.01em;
    white-space: normal;
    text-wrap: balance;
  }

  .usage-values {
    font-size: 11px;
  }

  .balance-card {
    padding: 8px;
  }

  .balance-value {
    font-size: 16px;
    line-height: 24px;
  }

  .weather-main {
    gap: 4px;
    padding: 8px;
  }

  .weather-main-left {
    gap: 6px;
  }

  .weather-city {
    font-size: 15px;
    line-height: 22px;
  }

  .weather-temp {
    font-size: 20px;
    line-height: 26px;
  }

  .weather-metrics {
    gap: 4px;
  }

  .weather-metric {
    padding: 6px 4px;
  }

  .metric-value {
    font-size: 12px;
    line-height: 17px;
    white-space: normal;
  }

  .stage-controls {
    padding: 14px 12px;
  }
}
</style>
