<script setup lang="ts">
import { computed, onMounted } from 'vue'
import SiteFooter from './components/SiteFooter.vue'
import SiteHeader from './components/SiteHeader.vue'
import HomePage from './pages/HomePage.vue'
import PlaceholderPage from './pages/PlaceholderPage.vue'
import { restoreInitialHash, useRoute } from './router'
import { placeholderPages } from './site'

const route = useRoute()
const placeholder = computed(() =>
  route.value === '/' ? null : placeholderPages[route.value],
)

onMounted(() => {
  restoreInitialHash()
})
</script>

<template>
  <div class="site-shell">
    <SiteHeader />

    <main class="site-main">
      <HomePage v-if="route === '/'" />
      <PlaceholderPage v-else-if="placeholder" :page="placeholder" />
    </main>

    <SiteFooter />
  </div>
</template>

<style scoped>
.site-shell {
  display: flex;
  flex-direction: column;
  min-height: 100svh;
}

.site-main {
  flex: 1;
}
</style>
