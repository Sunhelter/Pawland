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
│   └── pawland.html        # 静态设计稿（可直接浏览器打开预览，不参与构建）
├── index.html              # 入口，页面 meta / favicon
├── wrangler.jsonc          # Cloudflare Workers 配置
├── public/logo.png         # 来自 assets/logo 的副本
└── src/
    ├── App.vue             # 整页布局：顶栏 / 主视觉 / 特性 / 页脚
    ├── components/FeatureCard.vue
    ├── site.ts             # 站点文案与外部链接
    ├── style.css           # 全局变量与基础样式
    └── main.ts
```

## 待办

- 按 [DESIGN.md](./DESIGN.md) 与 [design/pawland.html](./design/pawland.html) 设计稿重构当前占位页。
- 首个 Preview 版本发布后，补下载入口（`site.download`）与更新日志。

