import { isFluentCustomElement } from '@yysubs/vue-fluent-kit/custom-elements'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    vue({
      template: {
        compilerOptions: {
          isCustomElement: isFluentCustomElement,
        },
      },
    }),
  ],
})
