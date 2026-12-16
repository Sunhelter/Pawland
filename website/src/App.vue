<script setup lang="ts">
import { onMounted } from 'vue'
import SiteFooter from './components/SiteFooter.vue'
import SiteHeader from './components/SiteHeader.vue'
import HomePage from './pages/HomePage.vue'
import PrivacyPage from './pages/PrivacyPage.vue'
import SupportPage from './pages/SupportPage.vue'
import { restoreInitialHash, useRoute } from './router'

const route = useRoute()

onMounted(() => {
  restoreInitialHash()
})
</script>

<template>
  <div class="site-shell">
    <SiteHeader />

    <main class="site-main">
      <HomePage v-if="route === '/'" />
      <PrivacyPage v-else-if="route === '/privacy'" />
      <SupportPage v-else-if="route === '/support'" />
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
