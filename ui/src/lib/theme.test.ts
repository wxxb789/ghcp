import { afterEach, describe, expect, it, vi } from 'vitest'
import { followSystemTheme, readThemePref, setThemePref } from './theme.ts'

const KEY = 'ghcp-dashboard-theme'
const root = document.documentElement

function systemTheme(dark: boolean) {
  const query = Object.assign(new EventTarget(), { matches: dark })
  vi.stubGlobal('matchMedia', () => query)
  return (dark: boolean) => {
    query.matches = dark
    query.dispatchEvent(new Event('change'))
  }
}

afterEach(() => {
  delete root.dataset.theme
  delete root.dataset.themePref
  localStorage.removeItem(KEY)
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('theme preferences', () => {
  it('reads the initial preference set on the document, not storage', () => {
    localStorage.setItem(KEY, 'dark')
    root.dataset.themePref = 'light'
    expect(readThemePref()).toBe('light')
    delete root.dataset.themePref
    expect(readThemePref()).toBe('system')
  })

  it.each(['light', 'dark'] as const)('applies and stores the explicit %s choice', (pref) => {
    systemTheme(pref === 'light')
    setThemePref(pref)
    expect(root.dataset.theme).toBe(pref)
    expect(root.dataset.themePref).toBe(pref)
    expect(localStorage.getItem(KEY)).toBe(pref)
  })

  it('removes the stored override and applies the OS theme when set to system', () => {
    systemTheme(true)
    setThemePref('light')
    setThemePref('system')
    expect(root.dataset.theme).toBe('dark')
    expect(root.dataset.themePref).toBe('system')
    expect(localStorage.getItem(KEY)).toBeNull()
  })

  it('follows OS changes only for the system preference and unsubscribes cleanly', () => {
    const change = systemTheme(false)
    const stop = followSystemTheme()
    try {
      setThemePref('system')
      change(true)
      expect(root.dataset.theme).toBe('dark')
      setThemePref('dark')
      change(false)
      expect(root.dataset.theme).toBe('dark')
      setThemePref('system')
      expect(root.dataset.theme).toBe('light')
    }
    finally {
      stop()
    }
    change(true)
    expect(root.dataset.theme).toBe('light')
  })

  it('still applies an explicit choice when storage is unavailable', () => {
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new DOMException('Storage disabled') })
    setThemePref('dark')
    expect(root.dataset.theme).toBe('dark')
    expect(readThemePref()).toBe('dark')
  })
})
