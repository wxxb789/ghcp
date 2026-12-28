// Resolves the theme before first paint and always sets data-theme and
// data-theme-pref. The CSP forbids inline script, so this file is a separate
// classic (non-module) script in <head>. If it fails to run, the CSS default
// (dark) applies.
const THEME_KEY = 'ghcp-dashboard-theme'

let pref: string | null = null
try {
  const stored = localStorage.getItem(THEME_KEY)
  if (stored === 'light' || stored === 'dark')
    pref = stored
}
catch {
  // Storage can be unavailable; follow the system preference.
}

const dark = matchMedia('(prefers-color-scheme: dark)').matches
const root = document.documentElement
root.dataset.theme = pref ?? (dark ? 'dark' : 'light')
root.dataset.themePref = pref ?? 'system'
