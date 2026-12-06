<script setup lang="ts">
import type { Feature } from '../site'

defineProps<{ feature: Feature }>()
</script>

<template>
  <article class="card">
    <span class="dot" :style="{ background: feature.accent }" />
    <h3>{{ feature.title }}</h3>
    <p>{{ feature.desc }}</p>
  </article>
</template>

<style scoped>
.card {
  position: relative;
  padding: 24px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  transition:
    border-color 0.2s ease,
    transform 0.2s ease;
}

.card:hover {
  border-color: rgba(150, 175, 215, 0.34);
  transform: translateY(-2px);
}

.dot {
  display: block;
  width: 10px;
  height: 10px;
  border-radius: 50%;
  margin-bottom: 14px;
}

h3 {
  font-size: 17px;
  margin-bottom: 8px;
}

p {
  font-size: 14px;
  color: var(--text-muted);
}
</style>
