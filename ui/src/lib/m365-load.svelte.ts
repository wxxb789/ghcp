// M365 panel data loading: GET /dashboard/api/m365, snapshot de-duplication, the once-per-page
// auto-probe on the first Accounts visit and the shared probe flow. Mutations and sign-in build on
// these helpers; the panel is never a poller scope, so Live cannot re-probe the broker.
import type { DashboardM365ProbeResponse, DashboardM365Response } from '@contract'
import type { M365ReadinessLine } from './store.svelte.ts'
import { api } from './api.ts'
import { router } from './router.svelte.ts'
import { app, faultMessage } from './store.svelte.ts'

let loaded = false

/** Snapshot of everything the panel renders; fields the UI does not show are excluded on purpose. */
export function m365SnapshotKey(state: DashboardM365Response): string {
  return JSON.stringify([
    state.registered,
    state.hostname,
    state.endpoint,
    state.endpoints,
    state.account,
    state.username,
    state.tenant,
    state.tokenExpiresAt,
    state.modelCount,
    state.models,
    state.availability && { status: state.availability.status, cause: state.availability.cause },
    state.routing,
    state.client,
    state.onboarding,
    state.servingBackend,
    state.installState,
  ])
}

/** The `#m365-status` text for a freshly applied state. */
export function m365StatusText(state: DashboardM365Response): string {
  if (!state.registered) {
    return state.onboarding.status === 'available'
      ? 'Not added.'
      : state.onboarding.reason || 'Onboarding is unavailable for this process.'
  }
  return state.availability?.status === 'unavailable' ? state.availability.cause || 'The target is unavailable.' : 'Ready.'
}

/** Reseeds form drafts from server state; dirty drafts are left alone. */
export function reseedM365Drafts(state: DashboardM365Response): void {
  const { drafts, dirty } = app.m365
  if (!dirty.endpoint)
    drafts.endpoint = state.endpoint
  if (!dirty.hostname)
    drafts.hostname = state.hostname ?? ''
}

/**
 * Applies a state to the panel when its snapshot changed (or when `force`d, as after a mutation
 * response). Returns whether the view was replaced.
 */
export function applyM365State(state: DashboardM365Response, force = false): boolean {
  const key = m365SnapshotKey(state)
  if (!force && key === app.m365.snapshotKey)
    return false
  app.m365.snapshotKey = key
  app.m365.view = state
  app.m365.status = { text: m365StatusText(state), tone: '' }
  reseedM365Drafts(state)
  return true
}

/** GET /dashboard/api/m365. Errors go to the panel status only; they never enter the fault store. */
export async function loadM365(): Promise<void> {
  let state: DashboardM365Response
  try {
    state = await api.m365()
  }
  catch (error) {
    app.m365.snapshotKey = ''
    app.m365.status = { text: faultMessage(error), tone: 'error' }
    return
  }
  applyM365State(state)
  await maybeAutoProbe()
}

/** Loads the panel on the first Accounts visit of this page; later visits reuse the loaded state. */
export async function loadM365Once(): Promise<void> {
  if (loaded)
    return
  loaded = true
  await loadM365()
}

/**
 * GET-only refresh after an Accounts reload (reference parity: ghc-proxy reloads the M365 state in
 * `loadAccounts`' `finally`). The auto-probe stays latched, so Live never probes the broker.
 */
export async function refreshM365State(): Promise<void> {
  let state: DashboardM365Response
  try {
    state = await api.m365()
  }
  catch (error) {
    app.m365.snapshotKey = ''
    app.m365.status = { text: faultMessage(error), tone: 'error' }
    return
  }
  // Background parity: an unchanged state keeps the last mutation's status message visible, while a
  // real change (for example a removed target) recomputes it.
  const status = app.m365.status
  if (!applyM365State(state))
    app.m365.status = status
}

/** The `loadAccounts` hook: refreshes only after the panel loaded once, so other views never fetch it. */
export async function refreshM365StateIfLoaded(): Promise<void> {
  if (app.m365.view && app.m365.snapshotKey)
    await refreshM365State()
}

/** Test hook: forget the once-per-page latch. */
export function resetM365Load(): void {
  loaded = false
}

/** The one POST outside user action: at most once per page, on Accounts, when onboarding is available. */
export async function maybeAutoProbe(): Promise<void> {
  const state = app.m365.view
  if (!app.m365.probeStarted && router.view === 'accounts' && state?.onboarding.status === 'available')
    await probeM365()
}

export function readinessLines(result: DashboardM365ProbeResponse): M365ReadinessLine[] {
  const failed = result.failedStep
  const lines: M365ReadinessLine[] = [
    { text: `Platform: ${result.platformSupported ? 'supported' : 'Windows required'}`, tone: result.platformSupported && failed !== 'platform' ? 'ok' : 'bad' },
    { text: `Token broker: ${result.helperAvailable ? 'available' : 'unavailable'}`, tone: result.helperAvailable && failed !== 'helper' ? 'ok' : 'bad' },
  ]
  if (result.accountCount !== undefined)
    lines.push({ text: `Broker accounts: ${result.accountCount}`, tone: failed === 'accounts' ? 'bad' : undefined })
  if (result.error)
    lines.push({ text: result.error, tone: 'bad' })
  return lines
}

/** Check prerequisites / Refresh broker accounts (shared `m365Probe` busy flag). */
export async function probeM365(): Promise<void> {
  if (app.busy.m365Probe)
    return
  app.m365.probeStarted = true
  app.busy.m365Probe = true
  app.m365.readiness = [{ text: 'Checking prerequisites…' }]
  try {
    const result = await api.m365Probe()
    app.m365.probe = result
    app.m365.readiness = readinessLines(result)
    // Re-apply so a registered view picks up the new broker accounts.
    app.m365.snapshotKey = ''
    await loadM365()
  }
  catch (error) {
    app.m365.readiness = [{ text: faultMessage(error), tone: 'bad' }]
  }
  finally {
    app.busy.m365Probe = false
  }
}
