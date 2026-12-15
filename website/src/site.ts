/**
 * 官网外部链接与站点文案统一收口在此维护。
 */
const REPO = 'https://github.com/Sunhelter/Pawland'

export const site = {
  name: 'Pawland',
  nameCn: '爪爪岛',
  fullName: 'Pawland · 爪爪岛',
  version: 'v1.0.0',
  repo: REPO,
  releasesUrl: `${REPO}/releases`,
  issues: `${REPO}/issues`,
  /** Microsoft Store 过审后回填正式商店直链 */
  storeUrl: '',
  userscriptUrl: 'https://greasyfork.org/zh-CN/scripts/608986',
  inspiredBy: [
    { name: 'xiaotang-daozai', url: 'https://github.com/Renly1994/xiaotang-daozai' },
    { name: '7paws', url: 'https://github.com/7wdn/7paws' },
  ],
}

export interface NavItem {
  label: string
  href: string
}

export const navItems: NavItem[] = [
  { label: '功能演示', href: '/#demo' },
  { label: '核心特性', href: '/#features' },
  { label: '下载安装', href: '/#download' },
  { label: '隐私政策', href: '/privacy' },
  { label: '使用支持', href: '/support' },
]

export interface FeatureMeta {
  label: string
  value: string
}

export interface FeatureItem {
  key: string
  eyebrow: string
  title: string
  description: string
  /** wide 对应 7 列大卡（body-lg），narrow 对应 5 列卡片（body-md） */
  span: 7 | 5
  surface: 'base' | 'low'
  meta?: FeatureMeta[]
  footnote?: string
}

export const features: FeatureItem[] = [
  {
    key: 'island',
    eyebrow: 'NATIVE DYNAMIC ISLAND',
    title: '双形态原生灵动岛',
    description:
      '悬浮岛与 0 px 贴边物理刘海随吸附阈值自动切换，拖近顶边或底边出现刘海虚影、松手弹簧吸附。支持混合 DPI 多屏拖拽与工作区变更自动重锚、全屏自动避让，静止时完全停止渲染（~0% CPU）。',
    span: 7,
    surface: 'base',
    meta: [
      { label: '贴边与避让', value: '弹簧吸附 · 全屏自动隐藏' },
      { label: '多屏与功耗', value: '混合 DPI 自适应 · 静止 0%' },
    ],
  },
  {
    key: 'usage',
    eyebrow: 'MODEL QUOTA MONITOR',
    title: '6 源模型用量监控',
    description:
      '聚合 Gemini、Antigravity、Stitch、WorkBuddy、DeepSeek 与 OpenCode Go；支持双环时间刻度与数值风格、单源轮播与全部铺开。5 个网页源由篡改猴脚本经本机 127.0.0.1 回环推送，Cookie 不离开浏览器，API Key 经 Windows 本地加密保存。',
    span: 5,
    surface: 'low',
    footnote: '127.0.0.1 本地回环 · Windows 本地加密',
  },
  {
    key: 'weather',
    eyebrow: 'WEATHER & LOCATION',
    title: '双路径天气与离线区划表',
    description:
      '支持免密钥 Open-Meteo 与和风天气（专属 Host + 本地加密 API Key）；内置 2,849 条中国大陆区县级坐标对照表，支持中文、拼音、简拼与六位区划代码快速检索及自动定位。',
    span: 5,
    surface: 'low',
    footnote: 'Open-Meteo · 和风天气 · 2,849 区县',
  },
  {
    key: 'settings',
    eyebrow: 'MICA SETTINGS & OPS',
    title: '原生 Mica 设置与极简运维',
    description:
      'Windows 11 原生 Mica 设置窗口涵盖通用设置、灵动岛、天气服务与模型用量四大分区；支持跟随系统 / 浅色 / 深色主题、开机自启动、便携自定义存储目录与按天诊断日志自动清理。',
    span: 7,
    surface: 'base',
    meta: [
      { label: '配置管理', value: '支持便携自定义存储目录' },
      { label: '诊断维护', value: '按天脱敏日志自动清理' },
    ],
  },
]

export interface SpecItem {
  label: string
  value: string
  tabular?: boolean
}

export const specs: SpecItem[] = [
  { label: '运行系统', value: 'Windows 11（64 位）' },
  { label: '核心技术栈', value: 'C# · WPF · .NET 10' },
  { label: '空闲资源占用', value: '~0% CPU（停止渲染）', tabular: true },
  { label: '隐私与安全', value: '零遥测 · Windows 本地加密' },
]

export interface PlaceholderCopy {
  eyebrow: string
  title: string
  description: string
}

export const placeholderPages: Record<'/privacy' | '/support', PlaceholderCopy> = {
  '/privacy': {
    eyebrow: 'PRIVACY POLICY',
    title: '隐私政策',
    description:
      'Pawland 隐私政策正文正在整理中，将在 v1.0.0 正式发布前补充完整的本地数据、网络请求与第三方服务说明。',
  },
  '/support': {
    eyebrow: 'SUPPORT',
    title: '使用支持',
    description:
      '安装指引、Pawland 额度同步桥接配对说明与常见问题正在整理中，将在 v1.0.0 正式发布前补充完整。',
  },
}
