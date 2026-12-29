<script setup lang="ts">
import { site } from '../site'
</script>

<template>
  <footer class="site-footer">
    <div class="footer-inner">
      <div class="footer-top">
        <div class="footer-brand">
          <img class="footer-logo" src="/logo.png" alt="" width="20" height="20" />
          <span>Pawland · 爪爪岛 · MIT 开源许可</span>
        </div>

        <nav class="footer-nav" aria-label="页脚导航">
          <a href="/privacy" class="footer-link">隐私政策</a>
          <a href="/support" class="footer-link">使用支持</a>
          <a
            :href="site.issues"
            target="_blank"
            rel="noopener noreferrer"
            class="footer-link"
          >问题反馈</a>
          <a
            :href="site.repo"
            target="_blank"
            rel="noopener noreferrer"
            class="footer-link"
          >GitHub</a>
          <a
            :href="site.extensionGuideUrl"
            target="_blank"
            rel="noopener noreferrer"
            class="footer-link"
          >浏览器扩展</a>
          <a
            :href="site.userscriptUrl"
            target="_blank"
            rel="noopener noreferrer"
            class="footer-link"
          >GreasyFork 脚本</a>
        </nav>
      </div>

      <p class="footer-note">
        部分交互灵感参考
        <template v-for="(item, index) in site.inspiredBy" :key="item.name">
          <a
            :href="item.url"
            target="_blank"
            rel="noopener noreferrer"
            class="footer-inline-link"
          >{{ item.name }}</a>
          <span v-if="index < site.inspiredBy.length - 1"> 与 </span>
        </template>
        （MIT）。
      </p>
    </div>
  </footer>
</template>

<style scoped>
.site-footer {
  border-top: 1px solid var(--outline-variant);
  background: var(--surface);
}

.footer-inner {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-width: 1120px;
  margin: 0 auto;
  padding: 24px;
}

.footer-top {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
}

.footer-brand {
  display: flex;
  align-items: center;
  gap: 8px;
}

.footer-logo {
  width: 20px;
  height: 20px;
  object-fit: contain;
}

.footer-brand span {
  font-size: 14px;
  line-height: 22px;
  color: var(--on-surface-variant);
}

.footer-nav {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px 24px;
}

.footer-link {
  font-size: 14px;
  font-weight: 500;
  line-height: 20px;
  color: var(--on-surface-variant);
  transition: color 120ms ease-out;
}

.footer-link:hover {
  color: var(--primary);
}

.footer-note {
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
  color: var(--on-surface-variant);
}

.footer-inline-link {
  color: var(--on-surface);
  border-bottom: 1px solid var(--outline-variant);
  transition:
    color 120ms ease-out,
    border-color 120ms ease-out;
}

.footer-inline-link:hover {
  color: var(--primary);
  border-bottom-color: var(--primary);
}
</style>
