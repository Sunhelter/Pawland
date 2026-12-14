# Pawland 官网

Vue 3 + TypeScript + Vite 的单页站，独立于 .NET 工程，不参与 `dotnet build`。线上地址 <https://pawland.yysubs.com>。

```bash
pnpm install
pnpm dev        # http://localhost:5173
pnpm build      # 类型检查 + 打包到 dist/
```

部署由 Cloudflare Workers 的 Git 集成完成，构建命令 `pnpm build`，产物目录 `dist/`，配置见 `wrangler.jsonc`。

## 结构

```
website/
├── DESIGN.md               # 官网极简编辑风设计规范（色彩、字体、布局、动效）
├── design/
│   ├── pawland.html        # 首页静态设计稿（可直接浏览器打开预览，不参与构建）
│   └── privacy.html        # 隐私政策页静态设计稿（可直接浏览器打开预览，不参与构建）
├── index.html              # 入口，页面 meta / favicon
├── wrangler.jsonc          # Cloudflare Workers 配置
├── public/logo.png         # 来自 assets/logo 的副本
└── src/
    ├── App.vue             # 应用入口
    ├── site.ts             # 站点文案与外部链接
    ├── style.css           # 全局变量与基础样式
    └── main.ts
```

## 待办

- 按 [DESIGN.md](./DESIGN.md) 与 [design/pawland.html](./design/pawland.html) 重构 v1.0.0 正式官网首页与交互演示。
- 按 [design/privacy.html](./design/privacy.html) 补齐 `/privacy` 隐私政策页与 `/support` 支持页（供 Microsoft Store 提审使用）。
- Microsoft Store 过审后回填正式商店直链。

