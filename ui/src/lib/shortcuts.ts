import type { View } from './router.svelte.ts'

const SHORTCUTS_KEY = 'ghcp-dashboard-shortcuts'

export type ShortcutAction
  = | { kind: 'view', view: View }
    | { kind: 'filter' }
    | { kind: 'live' }
    | { kind: 'help' }

/** Single-key shortcuts are on unless the user stored `'off'` (WCAG 2.1.4 off switch). */
export function readShortcutsEnabled(): boolean {
  try {
    return localStorage.getItem(SHORTCUTS_KEY) !== 'off'
  }
  catch {
    return true
  }
}

export function writeShortcutsEnabled(enabled: boolean): void {
  try {
    if (enabled)
      localStorage.removeItem(SHORTCUTS_KEY)
    else
      localStorage.setItem(SHORTCUTS_KEY, 'off')
  }
  catch {
    // Storage can be unavailable; the switch still applies for this page.
  }
}

function isEditable(target: EventTarget | null): boolean {
  return target instanceof Element && !!target.closest('input, textarea, select, [contenteditable]:not([contenteditable="false"])')
}

/**
 * Maps a keydown to a global single-key shortcut, or `null` when a guard
 * applies (spec §8.4). No shortcut ever refreshes, probes or mutates.
 */
export function matchShortcut(event: KeyboardEvent, enabled: boolean, filterTarget?: HTMLElement | null): ShortcutAction | null {
  if (!enabled || event.ctrlKey || event.altKey || event.metaKey || event.isComposing || event.defaultPrevented)
    return null
  if (isEditable(event.target) || document.querySelector('dialog[open]'))
    return null
  if (event.key === '1')
    return { kind: 'view', view: 'overview' }
  if (event.key === '2')
    return { kind: 'view', view: 'requests' }
  if (event.key === '3')
    return { kind: 'view', view: 'accounts' }
  if (event.key === '4')
    return { kind: 'view', view: 'models' }
  if (event.key === '5')
    return { kind: 'view', view: 'behavior' }
  if (event.key === '/' && filterTarget)
    return { kind: 'filter' }
  if (event.key === 'l')
    return { kind: 'live' }
  if (event.key === '?')
    return { kind: 'help' }
  return null
}
