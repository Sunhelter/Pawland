<script setup lang="ts">
import type { IconName } from '../icons'

withDefaults(defineProps<{ name: IconName; size?: number }>(), { size: 16 })
</script>

<template>
  <svg
    class="site-icon"
    :width="size"
    :height="size"
    :style="{ width: `${size}px`, height: `${size}px` }"
    viewBox="0 0 24 24"
    fill="none"
    stroke="currentColor"
    stroke-width="1.8"
    stroke-linecap="round"
    stroke-linejoin="round"
    aria-hidden="true"
    focusable="false"
  >
    <template v-if="name === 'sun'">
      <circle cx="12" cy="12" r="4" />
      <path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41" />
    </template>
    <template v-else-if="name === 'moon'">
      <path d="M20.5 14.2A8.5 8.5 0 0 1 9.8 3.5 8.5 8.5 0 1 0 20.5 14.2Z" />
    </template>
    <template v-else-if="name === 'download'">
      <path d="M12 3v12" />
      <path d="M7 10l5 5 5-5" />
      <path d="M5 20h14" />
    </template>
    <template v-else-if="name === 'arrow-up-right'">
      <path d="M7 17 17 7" />
      <path d="M8 7h9v9" />
    </template>
    <template v-else-if="name === 'notch'">
      <path d="M3 4h18" />
      <path d="M8 4v2a2 2 0 0 0 2 2h4a2 2 0 0 0 2-2V4" />
    </template>
    <template v-else-if="name === 'floating'">
      <rect x="4" y="5" width="16" height="6" rx="3" />
      <path d="M7 16h10" />
    </template>
    <template v-else-if="name === 'swap'">
      <path d="M4 8h16" />
      <path d="M16 4l4 4-4 4" />
      <path d="M20 16H4" />
      <path d="M8 12l-4 4 4 4" />
    </template>
    <template v-else-if="name === 'contrast'">
      <circle cx="12" cy="12" r="9" />
      <path d="M12 3a9 9 0 0 0 0 18Z" fill="currentColor" stroke="none" />
    </template>
    <template v-else-if="name === 'refresh'">
      <path d="M20 12a8 8 0 0 1-13.66 5.66" />
      <path d="M4 12a8 8 0 0 1 13.66-5.66" />
      <path d="M17.66 2.5v4h-4" />
      <path d="M6.34 21.5v-4h4" />
    </template>
    <template v-else-if="name === 'chevron-left'">
      <path d="M14.5 6 8.5 12l6 6" />
    </template>
    <template v-else-if="name === 'chevron-right'">
      <path d="M9.5 6l6 6-6 6" />
    </template>
    <template v-else-if="name === 'store'">
      <path d="M8.75 7V6a3.25 3.25 0 0 1 6.5 0v1" />
      <rect x="3.5" y="7" width="17" height="14" rx="2" />
      <rect x="8.5" y="10.5" width="3.1" height="3.1" fill="currentColor" stroke="none" />
      <rect x="12.4" y="10.5" width="3.1" height="3.1" fill="currentColor" stroke="none" />
      <rect x="8.5" y="14.4" width="3.1" height="3.1" fill="currentColor" stroke="none" />
      <rect x="12.4" y="14.4" width="3.1" height="3.1" fill="currentColor" stroke="none" />
    </template>
    <template v-else-if="name === 'extension'">
      <path d="M5.5 6.5H8.5A2.25 2.25 0 1 1 12.5 6.5H15.5A2 2 0 0 1 17.5 8.5V11.5A2.25 2.25 0 1 1 17.5 15.5V18.5A2 2 0 0 1 15.5 20.5H12.5A2.25 2.25 0 1 0 8.5 20.5H5.5A2 2 0 0 1 3.5 18.5V8.5A2 2 0 0 1 5.5 6.5Z" />
    </template>
    <template v-else-if="name === 'archive'">
      <path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" />
      <path d="M9 13h6" />
    </template>
    <template v-else-if="name === 'menu'">
      <path d="M4 7h16M4 12h16M4 17h16" />
    </template>
    <template v-else-if="name === 'close'">
      <path d="M6 6l12 12M18 6 6 18" />
    </template>
  </svg>
</template>
