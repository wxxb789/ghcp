import { MediaQuery } from 'svelte/reactivity'

let query: MediaQuery | undefined

export const drawer = $state({ open: false })

/** Keep in sync with the rail breakpoint in app.css. */
export function isCompactChrome(): boolean {
  if (typeof matchMedia !== 'function')
    return false
  query ??= new MediaQuery('max-width: 900px')
  return query.current
}

export function closeDrawer(restoreFocus = false): void {
  if (!drawer.open)
    return
  drawer.open = false
  if (restoreFocus)
    document.getElementById('menu-button')?.focus()
}
