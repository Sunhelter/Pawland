<script setup lang="ts">
import { computed } from 'vue'
import { resolveUsageTone } from '../usage'

const props = withDefaults(
  defineProps<{
    outer: number
    inner: number
    label: string
    letter?: string
    tickAngle?: number
    mini?: boolean
  }>(),
  { mini: false },
)

const tone = computed(() => resolveUsageTone(props.outer, props.inner))

function clampPercent(value: number): number {
  return Math.min(Math.max(value, 0), 100)
}

const CIRCUMFERENCE_MINI_OUTER = 2 * Math.PI * 9.5
const CIRCUMFERENCE_MINI_INNER = 2 * Math.PI * 6
const CIRCUMFERENCE_CARD_OUTER = 2 * Math.PI * 16
const CIRCUMFERENCE_CARD_INNER = 2 * Math.PI * 11

const outerDashMini = computed(() => {
  const ratio = clampPercent(props.outer) / 100
  return { array: CIRCUMFERENCE_MINI_OUTER, offset: CIRCUMFERENCE_MINI_OUTER * (1 - ratio) }
})

const innerDashMini = computed(() => {
  const ratio = clampPercent(props.inner) / 100
  return { array: CIRCUMFERENCE_MINI_INNER, offset: CIRCUMFERENCE_MINI_INNER * (1 - ratio) }
})

const outerDashCard = computed(() => {
  const ratio = clampPercent(props.outer) / 100
  return { array: CIRCUMFERENCE_CARD_OUTER, offset: CIRCUMFERENCE_CARD_OUTER * (1 - ratio) }
})

const innerDashCard = computed(() => {
  const ratio = clampPercent(props.inner) / 100
  return { array: CIRCUMFERENCE_CARD_INNER, offset: CIRCUMFERENCE_CARD_INNER * (1 - ratio) }
})
</script>

<template>
  <svg
    v-if="mini"
    class="ring ring--mini"
    :class="`ring--${tone}`"
    width="24"
    height="24"
    viewBox="0 0 24 24"
    role="img"
    :aria-label="label"
  >
    <circle cx="12" cy="12" r="9.5" fill="none" class="ring-track" stroke-width="2" />
    <circle
      cx="12"
      cy="12"
      r="9.5"
      fill="none"
      class="ring-arc"
      stroke-width="2"
      :stroke-dasharray="outerDashMini.array"
      :stroke-dashoffset="outerDashMini.offset"
      stroke-linecap="round"
      transform="rotate(-90 12 12)"
    />
    <circle cx="12" cy="12" r="6" fill="none" class="ring-track" stroke-width="1.5" />
    <circle
      cx="12"
      cy="12"
      r="6"
      fill="none"
      class="ring-arc"
      stroke-width="1.5"
      :stroke-dasharray="innerDashMini.array"
      :stroke-dashoffset="innerDashMini.offset"
      stroke-linecap="round"
      transform="rotate(-90 12 12)"
    />
  </svg>

  <svg
    v-else
    class="ring ring--card"
    :class="`ring--${tone}`"
    width="40"
    height="40"
    viewBox="0 0 40 40"
    role="img"
    :aria-label="label"
  >
    <circle cx="20" cy="20" r="16" fill="none" class="ring-track" stroke-width="2.5" />
    <circle
      cx="20"
      cy="20"
      r="16"
      fill="none"
      class="ring-arc"
      stroke-width="2.5"
      :stroke-dasharray="outerDashCard.array"
      :stroke-dashoffset="outerDashCard.offset"
      stroke-linecap="round"
      transform="rotate(-90 20 20)"
    />
    <circle cx="20" cy="20" r="11" fill="none" class="ring-track" stroke-width="2" />
    <circle
      cx="20"
      cy="20"
      r="11"
      fill="none"
      class="ring-arc"
      stroke-width="2"
      :stroke-dasharray="innerDashCard.array"
      :stroke-dashoffset="innerDashCard.offset"
      stroke-linecap="round"
      transform="rotate(-90 20 20)"
    />
    <line
      x1="20"
      y1="2"
      x2="20"
      y2="6"
      class="ring-tick"
      stroke-width="1.5"
      :transform="`rotate(${tickAngle ?? 0} 20 20)`"
    />
    <text x="20" y="23" text-anchor="middle" font-size="10" font-weight="600" fill="currentColor">
      {{ letter }}
    </text>
  </svg>
</template>

<style scoped>
.ring {
  flex-shrink: 0;
}

.ring--normal {
  --ring-color: var(--usage-normal);
}

.ring--warning {
  --ring-color: var(--usage-warning-arc);
}

.ring--danger {
  --ring-color: var(--usage-danger);
}

.ring-track {
  stroke: var(--ring-track, rgba(141, 113, 104, 0.3));
}

.ring-arc {
  stroke: var(--ring-color);
}

.ring-tick {
  stroke: var(--ring-tick, var(--primary));
}

.ring--mini .ring-track {
  stroke: var(--mini-ring-track, rgba(248, 239, 237, 0.24));
}
</style>
