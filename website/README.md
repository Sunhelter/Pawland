# Pawland 官网

Vue 3 + TypeScript + Vite 的单页站，独立于 .NET 工程，不参与 `dotnet build`。线上地址 <https://pawland.yysubs.com>。

UI 控件统一使用 [@yysubs/vue-fluent-kit](https://www.npmjs.com/package/@yysubs/vue-fluent-kit)（基于 Fluent 2 的 Vue 3 薄封装），按组件子路径按需导入；全局主题与品牌色由 `src/theme.ts` 调用 `useTheme()` 与 `applyBrandTokens()` 管理，暖纸张 Token 与 Fluent 控件对齐写在 `src/style.css`。

```bash
pnpm install
pnpm dev        # http://localhost:5173
pnpm build      # 类型检查 + 打包到 dist/
```

部署由 Cloudflare Workers 的 Git 集成完成，构建命令 `pnpm build`，产物目录 `dist/`，配置见 `wrangler.jsonc`（`single-page-application` 回退适配 `/privacy`、`/support` 等路由）。

## 结构

```
website/
├── DESIGN.md               # 官网极简编辑风设计规范（色彩、字体、布局、动效）
├── design/
│   ├── pawland.html        # 首页静态设计稿（可直接浏览器打开预览，不参与构建）
│   └── privacy.html        # 隐私政策页静态设计稿（可直接浏览器打开预览，不参与构建）
├── index.html              # 入口，页面 meta / favicon / 防白闪主题脚本
├── wrangler.jsonc          # Cloudflare Workers 配置
├── public/logo.png         # 复制自 assets/logo/pawland-logo-512.png
└── src/
    ├── App.vue             # 顶栏 / 路由页面 / 页脚布局
    ├── main.ts             # 样式与主题初始化、挂载入口
    ├── router.ts           # History API 轻量路由（/、/privacy、/support 与锚点跳转）
    ├── site.ts             # 站点文案与外部链接
    ├── theme.ts            # 主题持久化与赤陶红 16 级品牌色阶
    ├── usage.ts            # 模型用量三档语义色判定
    ├── icons.ts            # 内联 SVG 图标名称
    ├── style.css           # 暖纸张浅/深 Token、基础样式与 Fluent 控件对齐
    ├── components/
    │   ├── SiteHeader.vue      # 顶栏、主题切换与移动端导航
    │   ├── SiteFooter.vue      # 页脚与开源致谢
    │   ├── HeroSection.vue     # 首屏 Hero
    │   ├── IslandShowcase.vue  # 交互演示舞台（形态 / 切页 / 双环 / 岛体明暗）
    │   ├── UsageRing.vue       # 双环时间刻度与迷你进度环
    │   ├── SiteIcon.vue        # 内联 SVG 图标
    │   ├── FeaturesSection.vue # 核心特性不对称网格
    │   ├── DownloadSection.vue # 下载安装与 v1.1.0 预告
    │   └── SpecsStrip.vue      # 技术参数条
    └── pages/
        ├── HomePage.vue        # 首页
        └── PlaceholderPage.vue # /privacy 与 /support 过渡视图
```

## 待办

- 按 [design/privacy.html](./design/privacy.html) 补齐 `/privacy` 隐私政策页与 `/support` 支持页（供 Microsoft Store 提审使用）。
- Microsoft Store 过审后在 `src/site.ts` 回填 `storeUrl` 正式商店直链，下载卡片按钮会自动启用。
