<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { VfkAnchorButton } from '@yysubs/vue-fluent-kit/anchor-button'
import { VfkButton } from '@yysubs/vue-fluent-kit/button'
import { useRoute } from '../router'
import { navItems, site } from '../site'
import { persistThemeMode, useTheme } from '../theme'
import SiteIcon from './SiteIcon.vue'

const { resolvedTheme, setTheme } = useTheme()
const route = useRoute()
const menuOpen = ref(false)
let desktopQuery: MediaQueryList | null = null

const isDark = computed(() => resolvedTheme.value === 'dark')
const themeLabel = computed(() => (isDark.value ? '切换到浅色主题' : '切换到深色主题'))
const themeIcon = computed(() => (isDark.value ? 'sun' : 'moon'))

function isCurrentPage(href: string): boolean {
  return href === route.value
}

function toggleTheme(): void {
  const next = isDark.value ? 'light' : 'dark'
  setTheme(next)
  persistThemeMode(next)
}

function closeMenu(): void {
  menuOpen.value = false
}

function handleKeydown(event: KeyboardEvent): void {
  if (event.key === 'Escape') {
    menuOpen.value = false
  }
}

function handleDesktopChange(event: MediaQueryListEvent): void {
  if (event.matches) {
    menuOpen.value = false
  }
}

onMounted(() => {
  window.addEventListener('keydown', handleKeydown)
  desktopQuery = window.matchMedia('(min-width: 901px)')
  desktopQuery.addEventListener('change', handleDesktopChange)
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', handleKeydown)
  desktopQuery?.removeEventListener('change', handleDesktopChange)
})
</script>

<template>
  <header class="site-header">
    <div class="header-inner">
      <a class="brand" href="/" aria-label="Pawland 首页" @click="closeMenu">
        <img class="brand-logo" src="/logo.png" alt="" width="32" height="32" />
        <span class="brand-name">Pawland</span>
      </a>

      <nav class="desktop-nav" aria-label="主导航">
        <a
          v-for="item in navItems"
          :key="item.href"
          :href="item.href"
          class="nav-link"
          :aria-current="isCurrentPage(item.href) ? 'page' : undefined"
        >
          {{ item.label }}
        </a>
      </nav>

      <div class="header-actions">
        <VfkButton
          appearance="secondary"
          class="paw-button paw-button--compact paw-button--icon header-theme-toggle"
          icon-only
          :aria-label="themeLabel"
          :title="themeLabel"
          @click="toggleTheme"
        >
          <template #start>
            <SiteIcon :name="themeIcon" :size="18" />
          </template>
        </VfkButton>

        <VfkAnchorButton
          :href="site.repo"
          target="_blank"
          rel="noopener noreferrer"
          appearance="secondary"
          class="paw-button paw-button--compact header-github"
        >
          GitHub
          <template #end>
            <SiteIcon name="arrow-up-right" :size="16" />
          </template>
        </VfkAnchorButton>

        <VfkButton
          appearance="secondary"
          class="paw-button paw-button--compact paw-button--icon header-menu-toggle"
          icon-only
          :aria-label="menuOpen ? '关闭导航菜单' : '打开导航菜单'"
          :aria-expanded="menuOpen"
          aria-controls="mobile-nav"
          @click="menuOpen = !menuOpen"
        >
          <template #start>
            <SiteIcon :name="menuOpen ? 'close' : 'menu'" :size="18" />
          </template>
        </VfkButton>
      </div>
    </div>

    <nav
      v-if="menuOpen"
      id="mobile-nav"
      class="mobile-nav"
      aria-label="移动端主导航"
      @click="closeMenu"
    >
      <a
        v-for="item in navItems"
        :key="item.href"
        :href="item.href"
        class="mobile-nav-link"
        :aria-current="isCurrentPage(item.href) ? 'page' : undefined"
      >
        {{ item.label }}
      </a>
    </nav>
  </header>
</template>

<style scoped>
.site-header {
  border-bottom: 1px solid var(--outline-variant);
  background: var(--surface);
}

.header-inner {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  max-width: 1120px;
  height: 64px;
  margin: 0 auto;
  padding: 0 24px;
}

.brand {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  flex-shrink: 0;
  transition: opacity 120ms ease-out;
}

.brand:hover {
  opacity: 0.8;
}

.brand-logo {
  width: 32px;
  height: 32px;
  object-fit: contain;
}

.brand-name {
  font-family: var(--font-display);
  font-size: 18px;
  font-weight: 600;
  line-height: 26px;
  letter-spacing: -0.01em;
  color: var(--on-surface);
}

.desktop-nav {
  display: flex;
  align-items: center;
  gap: 24px;
}

.nav-link {
  font-size: 14px;
  font-weight: 500;
  line-height: 20px;
  color: var(--on-surface-variant);
  white-space: nowrap;
  transition: color 120ms ease-out;
}

.nav-link:hover {
  color: var(--on-surface);
}

.nav-link[aria-current='page'],
.nav-link[aria-current='page']:hover {
  color: var(--primary);
}

.header-actions {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-shrink: 0;
}

.header-github {
  --icon-spacing: 4px;
}

.header-menu-toggle {
  display: none;
}

.mobile-nav {
  display: none;
}

@media (max-width: 900px) {
  .desktop-nav {
    display: none;
  }

  .header-menu-toggle {
    display: inline-flex;
  }

  .mobile-nav {
    display: flex;
    flex-direction: column;
    padding: 8px 24px 16px;
    border-top: 1px solid var(--outline-variant);
  }

  .mobile-nav-link {
    padding: 10px 0;
    font-size: 14px;
    font-weight: 500;
    line-height: 20px;
    color: var(--on-surface-variant);
    border-bottom: 1px solid var(--outline-variant);
    transition: color 120ms ease-out;
  }

  .mobile-nav-link:last-child {
    border-bottom: 0;
  }

  .mobile-nav-link:hover {
    color: var(--on-surface);
  }

  .mobile-nav-link[aria-current='page'],
  .mobile-nav-link[aria-current='page']:hover {
    color: var(--primary);
  }
}
</style>
