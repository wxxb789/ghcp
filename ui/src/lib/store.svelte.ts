import type {
  BehaviorResponse,
  DashboardAccountAuthenticationResponse,
  DashboardAccountsResponse,
  DashboardModelsResponse,
  DashboardOverviewResponse,
  RequestsResponse,
} from '@contract'
import type { Sample } from './samples.ts'

export type DataScope = 'overview' | 'accounts' | 'requests' | 'models' | 'behavior'
export type Scope = DataScope | 'metadata'

export const SCOPE_LABEL: Record<Scope, string> = {
  overview: 'Overview',
  accounts: 'Accounts',
  requests: 'Requests',
  models: 'Models',
  behavior: 'Behavior',
  metadata: 'Metadata refresh',
}

export interface Fault {
  scope: Scope
  message: string
  since: Date
  count: number
}

/** Fault per scope (a `$state` record: deleting a key notifies readers). */
export type Faults = Partial<Record<Scope, Fault>>

export type ConnectionState = 'connecting' | 'connected' | 'reconnecting' | 'lost' | 'blocked'
export type AccountsMode = 'unknown' | 'routing' | 'legacy' | 'unavailable'
export type ThemePref = 'system' | 'light' | 'dark'
export type AccountBusy = 'default' | 'remove'
/** Effect counts captured at the first Behavior load since process start. */
export interface EffectsBaseline {
  /** Captured at least once; `restartedAt` alone cannot tell the first load from a null-to-null compare. */
  captured: boolean
  restartedAt: Date | null
  counts: Record<string, number>
}

/** Last-known payloads. `$state.raw`: replaced on every load, never mutated in place. */
class LastKnown {
  overview = $state.raw<DashboardOverviewResponse | null>(null)
  accounts = $state.raw<DashboardAccountsResponse | null>(null)
  requests = $state.raw<RequestsResponse | null>(null)
  models = $state.raw<DashboardModelsResponse | null>(null)
  behavior = $state.raw<BehaviorResponse | null>(null)
}

/** The overview sample ring plus the first sample since page open or restart. */
class SampleBuffer {
  list = $state.raw<Sample[]>([])
  first = $state.raw<Sample | null>(null)
}

export const app = $state({
  data: new LastKnown(),
  loadedAt: { overview: null, accounts: null, requests: null, models: null, behavior: null } as Record<DataScope, Date | null>,
  accountsMode: 'unknown' as AccountsMode,
  connection: {
    state: 'connecting' as ConnectionState,
    failures: 0,
    rttMs: null as number | null,
    lostSince: null as Date | null,
    /** 403/421 server message while `blocked`. */
    blockedMessage: '',
    blockedStatus: 0,
  },
  live: true,
  /** When the last proxy restart was detected. */
  restartedAt: null as Date | null,
  busy: { metadata: false, bootstrap: false },
  /** One in-flight mutation per account row. */
  accountBusy: {} as Record<string, AccountBusy | undefined>,
  /** Selected request id (the Requests view mirrors it into `?id=`). */
  selection: {
    requestId: null as string | null,
    /** Model ids selected in the Models table; a target switch clears them. */
    models: [] as string[],
    /** The target the selection belongs to. */
    modelsTarget: null as string | null,
  },
  ui: {
    issuesOpen: false,
    shortcutsOpen: false,
    insightsOpen: true,
    rawJsonOpen: false,
    /** Accounts rows whose details disclosure is open. */
    targetsOpen: [] as string[],
    /** Behavior `Raw JSON` toggles per panel. */
    behaviorRaw: { routing: false, params: false },
    hideZeroEffects: false,
    /** Dismissed issue ids (P1 restart notices). */
    dismissed: [] as string[],
  },
  /** The pending add-account device authorization, shared across mounts. */
  deviceAuth: {
    busy: false,
    session: null as DashboardAccountAuthenticationResponse['authentication'] | null,
  },
  /** Effect counts captured at the first Behavior load since process start (the "Since open" column). */
  effectsBaseline: { captured: false, restartedAt: null, counts: {} } as EffectsBaseline,
  prefs: { theme: 'system' as ThemePref, shortcuts: true },
})

/** Fault per scope; cleared only when the same scope succeeds (or `metadata` is dismissed). */
export const faults: Faults = $state({})
export const samples = new SampleBuffer()

/** Timer handles kept outside `$state`. `stopAll()` clears every one. */
export const timers = {
  live: undefined as ReturnType<typeof setInterval> | undefined,
  deviceAuth: undefined as number | undefined,
}

/** One polite live region; speaks transitions only. */
export const announcer = $state({ text: '' })
let lastAnnounceAt = 0

/** Messages within 250 ms of each other (one poll settling) are spoken together. */
export function announce(text: string): void {
  const now = Date.now()
  announcer.text = now - lastAnnounceAt < 250 && announcer.text ? `${announcer.text} ${text}` : text
  lastAnnounceAt = now
}

export function faultMessage(reason: unknown): string {
  return reason instanceof Error ? reason.message : 'Dashboard refresh failed'
}

export function raiseFault(scope: Scope, reason: unknown): void {
  const message = faultMessage(reason)
  const now = new Date()
  const existing = faults[scope]
  faults[scope] = existing
    ? { ...existing, message, count: existing.count + 1 }
    : { scope, message, since: now, count: 1 }
  if (!existing || existing.message !== message)
    announce(scope === 'metadata' ? message : `${SCOPE_LABEL[scope]}: ${message}`)
}

export function clearFault(scope: Scope): void {
  if (!faults[scope])
    return
  delete faults[scope]
  if (scope !== 'metadata')
    announce(`${SCOPE_LABEL[scope]} recovered`)
}

/** Why Refresh metadata is unavailable, or `null` while it may run. */
export function metadataUnavailableReason(): string | null {
  if (app.accountsMode === 'legacy')
    return 'Needs named accounts'
  if (app.accountsMode === 'unavailable')
    return 'Account management is unavailable for this process'
  return null
}

/** Live on/off (memory only, never persisted). Shared by the toggle and the `l` shortcut. */
export function toggleLive(): void {
  app.live = !app.live
  announce(app.live ? 'Live resumed' : 'Live paused')
}
