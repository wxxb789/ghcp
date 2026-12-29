import { fileURLToPath } from 'node:url'
import { defineConfig } from 'vite'

// The no-flash theme script is a classic (non-module) script: it must run
// synchronously in <head> before first paint. A separate IIFE library build
// emits it as `dist/theme-init.js` next to the app build's `index.html`.
export default defineConfig({
  root: fileURLToPath(new URL('.', import.meta.url)),
  build: {
    outDir: 'dist',
    emptyOutDir: false,
    target: 'es2022',
    sourcemap: false,
    minify: true,
    lib: {
      entry: fileURLToPath(new URL('./src/theme-init.ts', import.meta.url)),
      formats: ['iife'],
      name: 'ghcpThemeInit',
      fileName: () => 'theme-init.js',
    },
  },
})
