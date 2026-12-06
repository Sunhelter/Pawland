/**
 * 官网用到的外部链接，统一在这里维护。
 * 下载地址等首个 Preview 版本发布后再填。
 */
const REPO = 'https://github.com/Sunhelter/Pawland'

export const site = {
  name: 'Pawland',
  nameCn: '爪爪岛',
  tagline: '轻量克制的 Windows 桌面灵动岛，外加一只陪你敲键盘的小猫。',
  version: 'Phase 0 · 开发中',
  repo: REPO,
  docs: `${REPO}/tree/main/docs`,
  issues: `${REPO}/issues`,
  download: '',
}

export interface Feature {
  title: string
  desc: string
  accent: string
}

export const features: Feature[] = [
  {
    title: '贴边悬浮，点击穿透',
    desc: '置顶但不抢前台焦点，岛体之外的点击自动穿透给下层窗口，全屏应用覆盖时自动避让。',
    accent: 'var(--mint)',
  },
  {
    title: '桌面小猫',
    desc: '拖到屏幕顶边吸附成岛，向下拖离还原，全程弹簧驱动；敲键盘时抬爪跟手，闲置就打盹。',
    accent: 'var(--pink)',
  },
  {
    title: '纯原生 WPF 渲染',
    desc: '岛体与小猫都由 XAML 直接绘制，不背浏览器内核，动画收敛后立即停帧，空闲 CPU 趋近 0。',
    accent: 'var(--sun)',
  },
  {
    title: '一个托盘统一管理',
    desc: '灵动岛与小猫是同一实体的两种形态，共用一个托盘与一份配置，关掉小猫即释放渲染资源。',
    accent: 'var(--mint)',
  },
]
