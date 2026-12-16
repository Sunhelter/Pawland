import { watch } from 'vue'
import { useTheme, type BrandVariants } from '@yysubs/vue-fluent-kit/theme'

export const THEME_STORAGE_KEY = 'pawland-theme'

const THEME_COLOR_LIGHT = '#FFF8F6'
const THEME_COLOR_DARK = '#161312'

/**
 * 赤陶红 16 级品牌色阶，对齐 DESIGN.md 的 #9B2F00 / #C2410C / #FFB59D。
 * 70（#C2410C）与 80（#9B2F00）刻意调换深浅，以适配 Fluent 浅色主按钮默认取 80、悬浮取 70 的映射。
 */
export const pawlandBrand: BrandVariants = {
  10: '#1F0900',
  20: '#351000',
  30: '#4A1500',
  40: '#611C00',
  50: '#7C2300',
  60: '#8C2A00',
  70: '#C2410C',
  80: '#9B2F00',
  90: '#D95620',
  100: '#FFB59D',
  110: '#FFA172',
  120: '#FFB59D',
  130: '#FFC8B4',
  140: '#FFDCCF',
  150: '#FFEDE6',
  160: '#FFF7F4',
}

export type ThemeMode = 'light' | 'dark' | 'system'

let initialized = false

function readStoredMode(): ThemeMode | null {
  try {
    const saved = window.localStorage.getItem(THEME_STORAGE_KEY)
    if (saved === 'light' || saved === 'dark' || saved === 'system') {
      return saved
    }
  } catch {
    // 禁用存储的环境下退回跟随系统
  }
  return null
}

function syncThemeColor(isDark: boolean): void {
  const meta = document.querySelector('meta[name="theme-color"]')
  if (meta) {
    meta.setAttribute('content', isDark ? THEME_COLOR_DARK : THEME_COLOR_LIGHT)
  }
}

/** 初始化全局主题与品牌色，需在挂载前调用一次 */
export function initTheme(): void {
  if (initialized) return
  initialized = true

  const { setTheme, applyBrandTokens, resolvedTheme } = useTheme()
  applyBrandTokens(pawlandBrand)

  const saved = readStoredMode()
  if (saved) {
    setTheme(saved)
  }

  watch(
    resolvedTheme,
    (theme) => {
      syncThemeColor(theme === 'dark')
    },
    { immediate: true },
  )
}

export function persistThemeMode(mode: ThemeMode): void {
  try {
    window.localStorage.setItem(THEME_STORAGE_KEY, mode)
  } catch {
    // 存储不可用时仅本次会话生效
  }
}

export { useTheme }
