<script setup lang="ts">
import { VfkAnchorButton } from '@yysubs/vue-fluent-kit/anchor-button'
import { navigate } from '../router'
import { site, type PlaceholderCopy } from '../site'

defineProps<{ page: PlaceholderCopy }>()

function goHome(event: MouseEvent): void {
  event.preventDefault()
  navigate('/')
}
</script>

<template>
  <section class="placeholder" aria-labelledby="page-title">
    <div class="placeholder-card">
      <span class="eyebrow mono">{{ page.eyebrow }}</span>
      <h1 id="page-title" class="placeholder-title">{{ page.title }}</h1>
      <p class="placeholder-desc">{{ page.description }}</p>
      <div class="placeholder-actions">
        <VfkAnchorButton
          href="/"
          appearance="primary"
          class="paw-button"
          @click="goHome"
        >
          返回首页
        </VfkAnchorButton>
        <VfkAnchorButton
          :href="site.repo"
          target="_blank"
          rel="noopener noreferrer"
          appearance="secondary"
          class="paw-button"
        >
          前往 GitHub
        </VfkAnchorButton>
      </div>
    </div>
  </section>
</template>

<style scoped>
.placeholder {
  width: 100%;
  max-width: 1120px;
  margin: 0 auto;
  padding: 64px 24px 96px;
}

.placeholder-card {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-width: 720px;
  margin: 0 auto;
  padding: 32px;
  border-radius: 8px;
  background: var(--card-base);
  border: 1px solid var(--outline-variant);
}

.eyebrow {
  font-size: 13px;
  line-height: 18px;
  letter-spacing: 0.01em;
  color: var(--primary);
}

.placeholder-title {
  font-family: var(--font-display);
  font-size: 32px;
  font-weight: 600;
  line-height: 40px;
  letter-spacing: -0.5px;
  color: var(--on-surface);
}

.placeholder-desc {
  font-size: 16px;
  line-height: 26px;
  color: var(--on-surface-variant);
}

.placeholder-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 16px;
  padding-top: 8px;
}

@media (max-width: 520px) {
  .placeholder {
    padding: 48px 24px 64px;
  }

  .placeholder-card {
    padding: 24px;
  }
}
</style>
