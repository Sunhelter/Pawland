import { createApp } from 'vue'
import '@yysubs/vue-fluent-kit/style.css'
import './style.css'
import App from './App.vue'
import { initRouter } from './router'
import { initTheme } from './theme'

initTheme()
initRouter()
createApp(App).mount('#app')
