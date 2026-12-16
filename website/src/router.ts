import { nextTick, ref, type Ref } from 'vue'

export type RoutePath = '/' | '/privacy' | '/support'

export const ROUTE_TITLES: Record<RoutePath, string> = {
  '/': 'Pawland · 爪爪岛 — Windows 11 原生桌面灵动岛',
  '/privacy': '隐私政策 — Pawland · 爪爪岛',
  '/support': '使用支持 — Pawland · 爪爪岛',
}

const currentPath = ref<RoutePath>('/')
let initialized = false

function normalizePath(pathname: string): RoutePath | null {
  const normalized = pathname.replace(/\/+$/, '') || '/'
  if (normalized === '/') return '/'
  if (normalized === '/privacy') return '/privacy'
  if (normalized === '/support') return '/support'
  return null
}

function setTitle(path: RoutePath): void {
  document.title = ROUTE_TITLES[path]
}

function scrollToAnchor(hash: string, behavior: ScrollBehavior = 'smooth'): void {
  const raw = hash.replace(/^#/, '')
  let id = raw
  try {
    id = decodeURIComponent(raw)
  } catch {
    id = raw
  }
  if (!id) return
  const target = document.getElementById(id)
  if (target) {
    target.scrollIntoView({ behavior, block: 'start' })
  }
}

export function useRoute(): Ref<RoutePath> {
  return currentPath
}

export function navigate(path: string, hash = ''): void {
  const resolved = normalizePath(path) ?? '/'
  const normalizedHash = hash && hash !== '#' ? (hash.startsWith('#') ? hash : `#${hash}`) : ''
  const url = `${resolved}${normalizedHash}`

  if (window.location.pathname !== resolved || window.location.hash !== normalizedHash) {
    window.history.pushState(null, '', url)
  }

  const pathChanged = currentPath.value !== resolved
  currentPath.value = resolved
  setTitle(resolved)

  if (normalizedHash) {
    nextTick(() => {
      requestAnimationFrame(() => scrollToAnchor(normalizedHash))
    })
  } else if (pathChanged) {
    window.scrollTo({ top: 0, behavior: 'auto' })
  }
}

function handlePopState(): void {
  const resolved = normalizePath(window.location.pathname) ?? '/'
  currentPath.value = resolved
  setTitle(resolved)

  if (window.location.hash) {
    nextTick(() => {
      requestAnimationFrame(() => scrollToAnchor(window.location.hash, 'auto'))
    })
  }
}

function findLinkElement(event: MouseEvent): HTMLElement | null {
  const path = event.composedPath()
  for (const node of path) {
    if (!(node instanceof HTMLElement)) continue
    if (node.tagName === 'A' || node.tagName === 'FLUENT-ANCHOR-BUTTON') {
      return node
    }
  }
  const target = event.target as Element | null
  return (target?.closest?.('a, fluent-anchor-button') as HTMLElement | null) ?? null
}

function readLinkAttribute(anchor: HTMLElement, name: string): string | null {
  const attr = anchor.getAttribute(name)
  if (attr !== null) return attr
  const value = (anchor as HTMLElement & Record<string, unknown>)[name]
  return typeof value === 'string' ? value : null
}

function isFluentAnchorElement(anchor: HTMLElement): boolean {
  return (
    anchor.tagName === 'FLUENT-ANCHOR-BUTTON' ||
    anchor.parentElement?.tagName === 'FLUENT-ANCHOR-BUTTON'
  )
}

function handleDocumentClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0) return
  if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return

  const anchor = findLinkElement(event)
  if (!anchor) return

  const target = readLinkAttribute(anchor, 'target')
  if (target && target !== '_self') return
  if (anchor.hasAttribute('download')) return

  const href = readLinkAttribute(anchor, 'href')
  if (!href) return

  const fluentAnchor = isFluentAnchorElement(anchor)

  if (href.startsWith('#') && href.length > 1) {
    event.preventDefault()
    if (fluentAnchor) {
      // 阻止 fluent-anchor-button 在目标阶段触发内部代理 <a> 的原生跳转
      event.stopPropagation()
    }
    const targetUrl = `${currentPath.value}${href}`
    if (window.location.hash !== href) {
      window.history.pushState(null, '', targetUrl)
    }
    // 等待同次点击引发的布局变化（例如移动端菜单收起）完成后再滚动
    nextTick(() => {
      requestAnimationFrame(() => scrollToAnchor(href))
    })
    return
  }

  if (href.startsWith('/') && !href.startsWith('//')) {
    const [path, hash] = href.split('#')
    const resolved = normalizePath(path || '/')
    if (!resolved) return

    event.preventDefault()
    if (fluentAnchor) {
      event.stopPropagation()
    }
    navigate(resolved, hash ? `#${hash}` : '')
  }
}

export function initRouter(): void {
  if (initialized || typeof window === 'undefined') return
  initialized = true

  const resolved = normalizePath(window.location.pathname)
  if (!resolved) {
    window.history.replaceState(null, '', '/')
    currentPath.value = '/'
  } else {
    currentPath.value = resolved
  }
  setTitle(currentPath.value)

  window.addEventListener('popstate', handlePopState)
  // 在捕获阶段拦截，确保早于 fluent-anchor-button 自身 clickHandler 触发原生代理跳转
  document.addEventListener('click', handleDocumentClick, true)
}

/** 首次进入带锚点的地址时，等待页面渲染完成后滚动到目标区块 */
export function restoreInitialHash(): void {
  const hash = window.location.hash
  if (!hash) return
  nextTick(() => {
    requestAnimationFrame(() => scrollToAnchor(hash, 'auto'))
  })
}
