import { fileURLToPath } from 'node:url'
import { svelte } from '@sveltejs/vite-plugin-svelte'
import { defineConfig } from 'vite'

const uiRoot = fileURLToPath(new URL('.', import.meta.url))

export default defineConfig({
  root: uiRoot,
  base: '/dashboard/',
  plugins: [
    // Component CSS stays external (emitCss default): the CSP blocks injected <style>.
    // fragments 'tree' builds DOM nodes without <template>.innerHTML; it measured ~50 B gzip
    // smaller than the default 'html' and needs no Trusted Types allowance.
    // cssHash: a 6-character scoped class instead of `svelte-xxxxxxx` (it repeats in every template).
    svelte({
      configFile: false,
      compilerOptions: {
        runes: true,
        discloseVersion: false,
        fragments: 'tree',
        cssHash: ({ hash, css }) => `s${hash(css).slice(-5)}`,
      },
    }),
  ],
  resolve: {
    alias: {
      '@contract': fileURLToPath(new URL('./src/lib/contract.generated.ts', import.meta.url)),
    },
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    assetsInlineLimit: 0,
    cssCodeSplit: false,
    modulePreload: false,
    target: 'es2022',
    sourcemap: false,
    rolldownOptions: {
      input: fileURLToPath(new URL('./index.html', import.meta.url)),
      output: {
        codeSplitting: false,
        entryFileNames: 'assets/app.js',
        chunkFileNames: 'assets/app.js',
        assetFileNames: 'assets/app[extname]',
      },
    },
  },
})
