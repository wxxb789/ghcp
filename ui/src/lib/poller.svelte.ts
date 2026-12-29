import type { BehaviorResponse, DashboardModelsResponse, DashboardOverviewResponse, MetadataRefreshResponse, RequestsResponse } from '@contract'
import type { View } from './router.svelte.ts'
import type { DataScope, Scope } from './store.svelte.ts'
import { api, ApiError } from './api.ts'
import { formatClock } from './format.ts'
import { refreshM365StateIfLoaded } from './m365-load.svelte.ts'
import { router } from './router.svelte.ts'
import { isRestart, pushSample, sampleFrom } from './samples.ts'
import { announce, app, clearFault, faultMessage, metadataUnavailableReason, raiseFault, samples, timers } from './store.svelte.ts'

const PRIORITY = { selected: 1, all: 2, metadata: 3 } as const
type Pending = keyof typeof PRIORITY

const ALL_SCOPES = ['overview', 'accounts', 'models', 'behavior', 'requests'] as const
/** Views whose scope Live also polls; Overview adds nothing to its own refresh. */
const LIVE_SCOPES: Partial<Record<View, DataScope>> = { accounts: 'accounts', behavior: 'behavior', requests: 'requests' }
const OVERVIEW_SCOPES = ['overview'] as const

let refreshing = false
let pending: Pending | null = null
let stops = 0

export const LIVE_INTERVAL_MS = 2000
export const isRefreshing = () => refreshing
/** Compare before and after an await to learn whether `stopAll()` ran in between. */
export const stopCount = () => stops

function enqueue(kind: Pending): void {
  if (!pending || PRIORITY[kind] < PRIORITY[pending])
    pending = kind
}

function replay(): void {
  const kind = pending
  pending = null
  if (kind === 'selected')
    void refreshSelectedView(router.view)
  else if (kind === 'all')
    void loadAllViews()
  else if (kind === 'metadata')
    void refreshMetadata()
}

async function run(task: () => Promise<void>): Promise<void> {
  const started = stops
  refreshing = true
  try {
    await task()
  }
  finally {
    refreshing = false
    if (started === stops)
      replay()
    else
      pending = null
  }
}

function locked(kind: Pending, task: () => Promise<void>): Promise<void> {
  if (refreshing) {
    enqueue(kind)
    return Promise.resolve()
  }
  return run(task)
}

async function loadOverview(): Promise<void> {
  const started = performance.now()
  let overview: DashboardOverviewResponse
  try {
    overview = await api.overview()
  }
  catch (error) {
    recordConnectionFailure(error)
    throw error
  }
  const now = Date.now()
  const connection = app.connection
  connection.rttMs = Math.round(performance.now() - started)
  if (connection.state === 'lost' || connection.state === 'blocked')
    announce('Connection restored')
  Object.assign(connection, { state: 'connected', failures: 0, lostSince: null, blockedMessage: '', blockedStatus: 0 })

  const sample = sampleFrom(overview, now)
  const previous = app.data.overview
  if (previous && isRestart(previous, sample)) {
    samples.list = []
    samples.first = null
    app.restartedAt = new Date(now)
    announce(`ghcp restarted at ${formatClock(app.restartedAt)}`)
  }
  samples.list = pushSample(samples.list, sample)
  samples.first ??= samples.list[0]!
  app.data.overview = overview
  app.loadedAt.overview = new Date(now)
}

function recordConnectionFailure(error: unknown): void {
  const connection = app.connection
  connection.failures++
  const status = error instanceof ApiError ? error.status : 0
  const wasDown = connection.state === 'lost' || connection.state === 'blocked'
  if (status === 403 || status === 421) {
    Object.assign(connection, { state: 'blocked', blockedStatus: status, blockedMessage: faultMessage(error) })
  }
  else if (!status || connection.failures >= 2) {
    connection.state = 'lost'
    connection.lostSince ??= new Date()
  }
  else {
    connection.state = 'reconnecting'
  }
  if (!wasDown && (connection.state === 'lost' || connection.state === 'blocked'))
    announce('Connection lost')
}

/** A 409 means account management is unavailable, not a polling fault. */
export async function loadAccounts(): Promise<void> {
  try {
    const accounts = await api.accounts()
    app.data.accounts = accounts
    app.loadedAt.accounts = new Date()
    app.accountsMode = accounts.routingEnabled ? 'routing' : 'legacy'
    if (!accounts.routingEnabled && !accounts.accounts.find(account => account.isDefault)?.hostname)
      throw new Error('Legacy default account is missing its dedicated hostname.')
  }
  catch (error) {
    if (!(error instanceof ApiError && error.status === 409))
      throw error
    app.accountsMode = 'unavailable'
    app.data.accounts = null
    app.loadedAt.accounts = new Date()
  }
  finally {
    // Reference parity: every accounts reload also re-reads the M365 state (GET only, the broker
    // probe stays latched once per page), so routing and availability never go stale.
    await refreshM365StateIfLoaded()
  }
}

/** The recent-request ring spans every account; it never drives the connection state. */
async function loadRequests(): Promise<void> {
  const requests: RequestsResponse = await api.requests()
  app.data.requests = requests
  app.loadedAt.requests = new Date()
}

/** One target's catalog; the selected target comes from `?target=` (the picker re-enters this loader). */
async function loadModels(): Promise<void> {
  const models: DashboardModelsResponse = await api.models(router.params.target)
  app.data.models = models
  app.loadedAt.models = new Date()
}

/** The whole configuration plus live effect counters; the first load since process start is the delta baseline. */
async function loadBehavior(): Promise<void> {
  const behavior: BehaviorResponse = await api.behavior()
  app.data.behavior = behavior
  app.loadedAt.behavior = new Date()
  if (!app.effectsBaseline.captured || app.effectsBaseline.restartedAt !== app.restartedAt) {
    app.effectsBaseline.captured = true
    app.effectsBaseline.restartedAt = app.restartedAt
    app.effectsBaseline.counts = Object.fromEntries(behavior.effects.map(effect => [effect.id, effect.count ?? 0]))
  }
}

const LOADERS: Record<DataScope, () => Promise<void>> = {
  overview: loadOverview,
  accounts: loadAccounts,
  requests: loadRequests,
  models: loadModels,
  behavior: loadBehavior,
}

/** Each scope updates its data and fault independently. */
async function settle(scopes: readonly DataScope[]): Promise<void> {
  await Promise.all(scopes.map(async (scope) => {
    try {
      await LOADERS[scope]()
      clearFault(scope)
    }
    catch (error) {
      raiseFault(scope, error)
    }
  }))
}

export function loadAllViews(): Promise<void> {
  return locked('all', () => settle(ALL_SCOPES))
}

export function refreshSelectedView(view: View): Promise<void> {
  return locked('selected', () => settle([view]))
}

/** Live work is dropped, never queued, when paused, hidden or already refreshing. */
export function liveTick(): Promise<void> {
  if (!app.live || document.hidden || refreshing)
    return Promise.resolve()
  const scope = LIVE_SCOPES[router.view]
  return run(() => settle(scope ? ['overview', scope] : OVERVIEW_SCOPES))
}

export function retryScope(scope: Scope): Promise<void> {
  if (scope === 'metadata')
    return refreshMetadata()
  if (scope === router.view)
    return refreshSelectedView(router.view)
  return locked('all', () => settle([scope]))
}

export function metadataFailureMessage(result: MetadataRefreshResponse): string {
  const failures = result.accounts.flatMap(account => (['github', 'models', 'quota'] as const)
    .filter(field => account[field].status === 'stale' || account[field].status === 'unavailable')
    .map(field => `${account.name}: ${field} (${account[field].status})`))
  return `Metadata refresh incomplete${failures.length ? `: ${failures.join('; ')}` : '.'}`
}

/** A manual refresh posts without a body, then reloads both data scopes. */
export async function refreshMetadata(): Promise<void> {
  if (refreshing) {
    enqueue('metadata')
    return
  }
  if (metadataUnavailableReason())
    return
  app.busy.metadata = true
  const started = stops
  await run(async () => {
    try {
      const result = await api.refreshMetadata()
      if (result.status === 'ok')
        clearFault('metadata')
      else
        raiseFault('metadata', new Error(metadataFailureMessage(result)))
      if (started === stops)
        await settle(ALL_SCOPES)
    }
    catch (error) {
      raiseFault('metadata', error)
    }
    finally {
      app.busy.metadata = false
    }
  })
}

function onVisibilityChange(): void {
  if (!document.hidden)
    void liveTick()
}

export function startPolling(): Promise<void> {
  const initial = loadAllViews()
  clearInterval(timers.live)
  timers.live = setInterval(() => void liveTick(), LIVE_INTERVAL_MS)
  document.addEventListener('visibilitychange', onVisibilityChange)
  return initial
}

export function stopAll(): void {
  stops++
  pending = null
  clearInterval(timers.live)
  timers.live = undefined
  document.removeEventListener('visibilitychange', onVisibilityChange)
}
