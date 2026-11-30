<script setup lang="ts">
import FeatureCard from './components/FeatureCard.vue'
import { features, site } from './site'
</script>

<template>
  <header class="site-header">
    <div class="wrap">
      <a class="brand" href="/">
        <span class="brand-mark">
          <img src="/logo.png" alt="Pawland logo" width="28" height="28" />
        </span>
        <span>{{ site.name }}<em>{{ site.nameCn }}</em></span>
      </a>
      <nav class="nav">
        <a :href="site.docs">文档</a>
        <a :href="site.issues">反馈</a>
        <a :href="site.repo">GitHub</a>
      </nav>
    </div>
  </header>

  <main class="wrap">
    <section class="hero">
      <img class="hero-logo" src="/logo.png" alt="Pawland 爪爪岛" width="200" height="200" />
      <p class="badge">{{ site.version }}</p>
      <h1>{{ site.name }} · {{ site.nameCn }}</h1>
      <p class="tagline">{{ site.tagline }}</p>
      <div class="actions">
        <a class="btn btn-primary" :href="site.repo">在 GitHub 查看</a>
        <a class="btn" :href="site.docs">阅读文档</a>
      </div>
    </section>

    <section class="features">
      <h2>核心特性<small>（规划中）</small></h2>
      <div class="grid">
        <FeatureCard v-for="feature in features" :key="feature.title" :feature="feature" />
      </div>
    </section>

    <section class="note">
      <p>
        当前处于 Phase 0：解决方案可编译，主程序仅含占位窗口。发行版尚未发布，下载入口会随首个
        Preview 版本一起上线。
      </p>
    </section>
  </main>

  <footer class="site-footer">
    <div class="wrap">
      <p>MIT License · 基于 C# + WPF + .NET 10</p>
      <p>
        设计灵感来自
        <a href="https://github.com/Renly1994/xiaotang-daozai">xiaotang-daozai</a> 与
        <a href="https://github.com/7wdn/7paws">7paws</a>（均为 MIT 许可）。
      </p>
    </div>
  </footer>
</template>

<style scoped>
.wrap {
  width: 100%;
  max-width: var(--max-width);
  margin: 0 auto;
  padding: 0 24px;
}

/* 顶栏 */
.site-header {
  position: sticky;
  top: 0;
  z-index: 10;
  backdrop-filter: blur(12px);
  background: rgba(11, 20, 34, 0.72);
  border-bottom: 1px solid var(--border);
}

.site-header .wrap {
  height: 64px;
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.brand {
  display: flex;
  align-items: center;
  gap: 10px;
  font-weight: 650;
  letter-spacing: 0.02em;
}

/* logo 的描边是深藏青，直接放在深色顶栏上会糊成一团，垫一块浅色底当小图标 */
.brand-mark {
  display: grid;
  place-items: center;
  width: 34px;
  height: 34px;
  border-radius: 10px;
  background: #eef3fa;
  box-shadow: inset 0 0 0 1px rgba(11, 20, 34, 0.15);
}

.brand em {
  font-style: normal;
  font-weight: 400;
  color: var(--text-muted);
  margin-left: 8px;
  font-size: 14px;
}

.nav {
  display: flex;
  gap: 22px;
  font-size: 14px;
  color: var(--text-muted);
}

.nav a:hover {
  color: var(--text);
}

/* 主视觉 */
.hero {
  padding: 64px 0 40px;
  text-align: center;
  display: flex;
  flex-direction: column;
  align-items: center;
}

.hero-logo {
  width: 200px;
  height: 200px;
  filter: drop-shadow(0 18px 40px rgba(0, 0, 0, 0.5));
}

.badge {
  margin-top: 12px;
  font-size: 12px;
  letter-spacing: 0.08em;
  color: var(--mint);
  border: 1px solid rgba(111, 227, 176, 0.35);
  background: rgba(111, 227, 176, 0.1);
  border-radius: 999px;
  padding: 3px 12px;
}

h1 {
  margin-top: 18px;
  font-size: clamp(30px, 5vw, 46px);
}

.tagline {
  margin-top: 14px;
  max-width: 30em;
  color: var(--text-muted);
  font-size: 17px;
}

.actions {
  margin-top: 30px;
  display: flex;
  gap: 12px;
  flex-wrap: wrap;
  justify-content: center;
}

.btn {
  display: inline-flex;
  align-items: center;
  height: 42px;
  padding: 0 22px;
  border-radius: 999px;
  border: 1px solid var(--border);
  font-size: 14px;
  color: var(--text);
  transition:
    background 0.2s ease,
    border-color 0.2s ease;
}

.btn:hover {
  background: var(--surface);
  border-color: rgba(150, 175, 215, 0.34);
}

.btn-primary {
  background: var(--mint);
  border-color: var(--mint);
  color: #07231a;
  font-weight: 600;
}

.btn-primary:hover {
  background: #86eebd;
  border-color: #86eebd;
}

/* 特性 */
.features {
  padding: 28px 0 8px;
}

h2 {
  font-size: 20px;
  margin-bottom: 20px;
}

h2 small {
  font-size: 13px;
  font-weight: 400;
  color: var(--text-muted);
  margin-left: 6px;
}

.grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(240px, 1fr));
  gap: 16px;
}

/* 说明条 */
.note {
  margin: 40px 0 72px;
  padding: 18px 22px;
  border-left: 2px solid var(--sun);
  border-radius: 0 10px 10px 0;
  background: var(--surface);
  font-size: 14px;
  color: var(--text-muted);
}

/* 页脚 */
.site-footer {
  border-top: 1px solid var(--border);
  padding: 26px 0 40px;
  font-size: 13px;
  color: var(--text-muted);
}

.site-footer .wrap {
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.site-footer a {
  color: var(--text);
  border-bottom: 1px solid var(--border);
}

.site-footer a:hover {
  border-bottom-color: var(--mint);
}
</style>
