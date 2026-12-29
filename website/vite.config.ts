import { readFileSync } from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { isFluentCustomElement } from '@yysubs/vue-fluent-kit/custom-elements'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vite'

const __dirname = path.dirname(fileURLToPath(import.meta.url))

function readDesktopVersion(): string {
  try {
    const propsPath = path.resolve(__dirname, '../Directory.Build.props')
    const content = readFileSync(propsPath, 'utf-8')
    const match = content.match(/<Version>([^<]+)<\/Version>/)
    return match && match[1] ? match[1].trim() : '1.1.0'
  } catch {
    return '1.1.0'
  }
}

const appVersion = readDesktopVersion()

// https://vite.dev/config/
export default defineConfig({
  define: {
    __APP_VERSION__: JSON.stringify(`v${appVersion}`),
  },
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
