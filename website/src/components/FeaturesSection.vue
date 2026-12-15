<script setup lang="ts">
import { features } from '../site'
</script>

<template>
  <section id="features" class="features" aria-labelledby="features-title">
    <div class="section-heading">
      <span class="eyebrow mono">CORE FEATURES</span>
      <h2 id="features-title" class="section-title">为 Windows 11 桌面打磨的原生能力</h2>
    </div>

    <div class="features-grid">
      <article
        v-for="feature in features"
        :key="feature.key"
        class="feature-card"
        :class="[
          `feature-card--${feature.surface}`,
          feature.span === 7 ? 'feature-card--wide' : 'feature-card--narrow',
        ]"
      >
        <header class="feature-header">
          <span class="eyebrow mono">{{ feature.eyebrow }}</span>
          <h3 class="feature-title">{{ feature.title }}</h3>
          <p class="feature-desc" :class="{ 'feature-desc--lg': feature.span === 7 }">
            {{ feature.description }}
          </p>
        </header>

        <div v-if="feature.meta" class="feature-meta">
          <div v-for="item in feature.meta" :key="item.label" class="feature-meta-item">
            <span class="feature-meta-label">{{ item.label }}</span>
            <span class="feature-meta-value">{{ item.value }}</span>
          </div>
        </div>

        <div v-else-if="feature.footnote" class="feature-footnote mono">
          {{ feature.footnote }}
        </div>
      </article>
    </div>
  </section>
</template>

<style scoped>
.features {
  max-width: 1120px;
  margin: 0 auto;
  padding: 0 24px 64px;
}

.section-heading {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin-bottom: 32px;
}

.eyebrow {
  font-size: 13px;
  line-height: 18px;
  letter-spacing: 0.01em;
  color: var(--primary);
}

.section-title {
  font-family: var(--font-display);
  font-size: 32px;
  font-weight: 600;
  line-height: 40px;
  letter-spacing: -0.5px;
  color: var(--on-surface);
}

.features-grid {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 24px;
  align-items: stretch;
}

.feature-card {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  gap: 16px;
  min-width: 0;
  padding: 32px;
  border-radius: 8px;
  border: 1px solid var(--outline-variant);
  background: var(--card-base);
}

.feature-card--low {
  background: var(--card-low);
}

.feature-card--wide {
  gap: 24px;
}

.feature-header {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.feature-title {
  font-family: var(--font-display);
  font-size: 24px;
  font-weight: 600;
  line-height: 32px;
  letter-spacing: -0.25px;
  color: var(--on-surface);
  text-wrap: balance;
}

.feature-desc {
  font-size: 14px;
  line-height: 22px;
  color: var(--on-surface-variant);
  text-wrap: pretty;
}

.feature-desc--lg {
  font-size: 16px;
  line-height: 26px;
}

.feature-meta {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 16px;
  padding-top: 16px;
  border-top: 1px solid var(--outline-variant);
}

.feature-meta-item {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.feature-meta-label {
  font-size: 12px;
  font-weight: 500;
  line-height: 16px;
  color: var(--on-surface-variant);
}

.feature-meta-value {
  font-size: 18px;
  font-weight: 600;
  line-height: 26px;
  color: var(--on-surface);
}

.feature-footnote {
  padding-top: 8px;
  border-top: 1px solid var(--outline-variant);
  font-size: 13px;
  line-height: 18px;
  color: var(--on-surface-variant);
}

@media (min-width: 1024px) {
  .features-grid {
    grid-template-columns: repeat(12, minmax(0, 1fr));
  }

  .feature-card--wide {
    grid-column: span 7;
  }

  .feature-card--narrow {
    grid-column: span 5;
  }
}

@media (max-width: 520px) {
  .feature-card {
    padding: 24px;
  }

  .feature-meta {
    gap: 12px;
  }
}
</style>
