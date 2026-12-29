import { afterEach, expect, it, vi } from 'vitest'

const KEY = 'ghcp-dashboard-theme'
const root = document.documentElement

async function runInit(prefersDark: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: query === '(prefers-color-scheme: dark)' && prefersDark }))
  vi.resetModules()
  // Re-execute the separate startup script as on a new page, before the app mounts.
  await import('./theme-init.ts')
}

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  localStorage.removeItem(KEY)
  delete root.dataset.theme
  delete root.dataset.themePref
})

it.each(['light', 'dark'] as const)('sets the stored %s theme before the app mounts', async (pref) => {
  localStorage.setItem(KEY, pref)
  await runInit(pref === 'light')
  expect(root.dataset.theme).toBe(pref)
  expect(root.dataset.themePref).toBe(pref)
})

it('sets the system preference and its resolved color when no override is stored', async () => {
  await runInit(true)
  expect(root.dataset.theme).toBe('dark')
  expect(root.dataset.themePref).toBe('system')
})

it('uses the system color even if accessing storage throws', async () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new DOMException('Storage disabled') })
  await runInit(false)
  expect(root.dataset.theme).toBe('light')
  expect(root.dataset.themePref).toBe('system')
})
