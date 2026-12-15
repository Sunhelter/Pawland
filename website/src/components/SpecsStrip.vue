<script setup lang="ts">
import { specs } from '../site'
</script>

<template>
  <section id="specs" class="specs" aria-label="技术参数">
    <div class="specs-grid">
      <div v-for="spec in specs" :key="spec.label" class="spec-item">
        <span class="spec-label">{{ spec.label }}</span>
        <span class="spec-value mono" :class="{ tabular: spec.tabular }">{{ spec.value }}</span>
      </div>
    </div>
  </section>
</template>

<style scoped>
.specs {
  border-top: 1px solid var(--outline-variant);
  background: var(--surface-container-low);
}

.specs-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 24px;
  max-width: 1120px;
  margin: 0 auto;
  padding: 32px 24px;
}

.spec-item {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.spec-label {
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
  color: var(--on-surface-variant);
}

.spec-value {
  font-size: 13px;
  line-height: 18px;
  color: var(--on-surface);
}

@media (min-width: 768px) {
  .specs-grid {
    grid-template-columns: repeat(4, minmax(0, 1fr));
  }
}
</style>
