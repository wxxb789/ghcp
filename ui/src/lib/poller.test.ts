import type { RouteHandler } from '../test/fake-fetch.ts'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'
import { accountsLegacy, accountsRouting, clearFaults, dashboardRoutes, overview, refreshResult } from '../test/fixtures.ts'
import * as poller from './poller.svelte.ts'
import { router } from './router.svelte.ts'
import * as store from './store.svelte.ts'

const OVERVIEW = 'GET /dashboard/api/overview'
const ACCOUNTS = 'GET /dashboard/api/accounts'
const MODELS = 'GET /dashboard/api/models'
const BEHAVIOR = 'GET /dashboard/api/behavior'
const REQUESTS = 'GET /dashboard/api/requests'
const REFRESH = 'POST /dashboard/api/refresh'
const INITIAL = [OVERVIEW, ACCOUNTS, MODELS, BEHAVIOR, REQUESTS]
const NOW = Date.parse('2026-11-05T14:10:00Z')

function setup(routes: Record<string, RouteHandler> = {}) {
  store.app.data.overview = null
  store.app.data.accounts = null
  store.app.loadedAt.overview = null
  store.app.loadedAt.accounts = null
  store.app.accountsMode = 'unknown'
  store.app.live = true
  store.app.restartedAt = null
  Object.assign(store.app.connection, { state: 'connecting', failures: 0, rttMs: null, lostSince: null, blockedMessage: '', blockedStatus: 0 })
  store.samples.list = []
  store.samples.first = null
  store.announcer.text = ''
  clearFaults()
  vi.useFakeTimers()
  vi.setSystemTime(NOW)
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false)
  const fake = createFakeFetch(dashboardRoutes(routes))
  vi.stubGlobal('fetch', fake.fetch)
  const flush = () => vi.advanceTimersByTimeAsync(0)
  return { fake, poller, store, hidden, flush }
}

afterEach(() => {
  poller.stopAll()
  router.view = 'overview'
  router.params = {}
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('initial load and Live', () => {
  it('loads every data scope independently and attaches the failure only to its scope', async () => {
    const { fake, poller, store } = await setup({ '/dashboard/api/accounts': () => jsonError(500, 'Accounts offline') })
    await poller.loadAllViews()
    expect(fake.calls()).toEqual(INITIAL)
    expect(store.app.connection.state).toBe('connected')
    expect(store.app.data.overview?.auth.accounts.currentAccount).toBe('work')
    expect(store.app.loadedAt.overview).toEqual(new Date(NOW))
    expect(store.app.loadedAt.accounts).toBeNull()
    expect(store.app.data.requests?.capacity).toBe(256)
    expect(store.app.loadedAt.requests).toEqual(new Date(NOW))
    expect(store.faults).toMatchObject({ accounts: { message: 'Accounts offline', since: new Date(NOW), count: 1 } })
    expect(store.faults.overview).toBeUndefined()
  })

  it('starts with every scope and polls only Overview every 2000 ms on Overview', async () => {
    const { fake, poller } = await setup()
    await poller.startPolling()
    expect(fake.calls()).toEqual(INITIAL)
    await vi.advanceTimersByTimeAsync(1999)
    expect(fake.calls()).toEqual(INITIAL)
    await vi.advanceTimersByTimeAsync(1)
    expect(fake.calls()).toEqual([...INITIAL, OVERVIEW])
    await vi.advanceTimersByTimeAsync(2000)
    expect(fake.calls()).toEqual([...INITIAL, OVERVIEW, OVERVIEW])
  })

  it('polls the entered scope on Live for accounts and behavior, never for models', async () => {
    const { fake, poller } = await setup()
    router.view = 'behavior'
    await poller.liveTick()
    expect(fake.calls()).toEqual([OVERVIEW, BEHAVIOR])
    fake.clear()
    router.view = 'accounts'
    await poller.liveTick()
    expect(fake.calls()).toEqual([OVERVIEW, ACCOUNTS])
    fake.clear()
    router.view = 'models'
    await poller.liveTick()
    expect(fake.calls()).toEqual([OVERVIEW])
  })

  it('drops rather than enqueues ticks while paused, hidden or busy', async () => {
    const { fake, poller, store, hidden, flush } = await setup()
    store.app.live = false
    await poller.liveTick()
    store.app.live = true
    hidden.mockReturnValue(true)
    await poller.liveTick()
    expect(fake.calls()).toEqual([])

    hidden.mockReturnValue(false)
    const hold = fake.hold(OVERVIEW)
    const active = poller.liveTick()
    await poller.liveTick()
    hold.release()
    await active
    await flush()
    expect(fake.calls()).toEqual([OVERVIEW])
  })

  it('catches up on reveal and does not poll on visibility changes after stop', async () => {
    const { fake, poller, hidden, flush } = await setup()
    await poller.startPolling()
    fake.clear()
    hidden.mockReturnValue(true)
    document.dispatchEvent(new Event('visibilitychange'))
    await vi.advanceTimersByTimeAsync(4000)
    expect(fake.calls()).toEqual([])
    hidden.mockReturnValue(false)
    document.dispatchEvent(new Event('visibilitychange'))
    await flush()
    expect(fake.calls()).toEqual([OVERVIEW])
    poller.stopAll()
    document.dispatchEvent(new Event('visibilitychange'))
    await vi.advanceTimersByTimeAsync(4000)
    expect(fake.calls()).toEqual([OVERVIEW])
  })
})

describe('locking and retries', () => {
  it.each([
    { requests: ['metadata', 'all', 'selected', 'all', 'metadata'], replay: [OVERVIEW], winner: 'selected' },
    { requests: ['metadata', 'all', 'metadata', 'all'], replay: INITIAL, winner: 'all' },
  ] as const)('coalesces queued refreshes into a single $winner reload', async ({ requests, replay }) => {
    const { fake, poller, flush } = await setup()
    const hold = fake.hold(OVERVIEW)
    const active = poller.liveTick()
    for (const kind of requests) {
      if (kind === 'selected')
        await poller.refreshSelectedView('overview')
      else if (kind === 'all')
        await poller.loadAllViews()
      else
        await poller.refreshMetadata()
    }
    expect(fake.calls()).toEqual([OVERVIEW])
    hold.release()
    await active
    await flush()
    expect(fake.calls()).toEqual([OVERVIEW, ...replay])
  })

  it('keeps last-known data and a fault until that scope really recovers', async () => {
    let fail = false
    const { fake, poller, store } = await setup({ '/dashboard/api/accounts': () => fail ? jsonError(500, 'Accounts offline') : accountsRouting() })
    await poller.loadAllViews()
    const known = store.app.data.accounts
    fail = true
    await poller.loadAllViews()
    await poller.liveTick()
    expect(store.app.data.accounts).toBe(known)
    expect(store.faults.accounts?.message).toBe('Accounts offline')

    fail = false
    fake.clear()
    await poller.retryScope('accounts')
    expect(fake.calls()).toEqual([ACCOUNTS])
    expect(store.faults.accounts).toBeUndefined()
    expect(store.announcer.text).toContain('Accounts recovered')
  })

  it('replays a retry for another scope requested while a tick is busy', async () => {
    const { fake, poller, flush } = await setup()
    const hold = fake.hold(OVERVIEW)
    const active = poller.liveTick()
    await poller.retryScope('accounts')
    expect(fake.calls()).toEqual([OVERVIEW])
    hold.release()
    await active
    await flush()
    expect(fake.calls()).toEqual([OVERVIEW, ...INITIAL])
  })

  it('does not replay requests queued before stop', async () => {
    const { fake, poller } = await setup()
    const hold = fake.hold(OVERVIEW)
    const active = poller.startPolling()
    await poller.loadAllViews()
    poller.stopAll()
    hold.release()
    await active
    await vi.advanceTimersByTimeAsync(4000)
    expect(fake.calls()).toEqual(INITIAL)
    expect(poller.isRefreshing()).toBe(false)
  })
})

describe('metadata refresh', () => {
  it('coalesces queued manual refreshes into one bodyless POST and reloads both scopes after it', async () => {
    const { fake, poller, store, flush } = await setup()
    const get = fake.hold(OVERVIEW)
    const post = fake.hold(REFRESH)
    const active = poller.liveTick()
    await poller.refreshMetadata()
    await poller.retryScope('metadata')
    expect(fake.calls()).toEqual([OVERVIEW])
    get.release()
    await active
    expect(fake.calls()).toEqual([OVERVIEW, REFRESH])
    expect(fake.log[1]).toMatchObject({ body: undefined, contentType: null })
    expect(store.app.busy.metadata).toBe(true)
    post.release()
    await flush()
    expect(fake.calls()).toEqual([OVERVIEW, REFRESH, ...INITIAL])
    expect(store.app.busy.metadata).toBe(false)
  })

  it('reloads the models and behavior snapshots after a metadata refresh', async () => {
    const { fake, poller, store } = await setup()
    await poller.refreshMetadata()
    expect(store.app.loadedAt.models).toEqual(new Date(NOW))
    expect(store.app.loadedAt.behavior).toEqual(new Date(NOW))
    expect(fake.calls()).toEqual([REFRESH, ...INITIAL])
    expect(store.app.data.models?.models.length).toBeGreaterThan(0)
    expect(store.app.data.behavior?.effects.length).toBeGreaterThan(0)
  })

  it('describes partial refreshes and clears their fault after a success', async () => {
    let failed = true
    const { poller, store } = await setup({
      [REFRESH]: () => failed
        ? refreshResult({ status: 'partial', accounts: [{ name: 'work', github: { status: 'ok' }, models: { status: 'unavailable' }, quota: { status: 'stale' } }] })
        : refreshResult(),
    })
    await poller.refreshMetadata()
    expect(store.faults.metadata?.message).toBe('Metadata refresh incomplete: work: models (unavailable); work: quota (stale)')
    failed = false
    await poller.refreshMetadata()
    expect(store.faults.metadata).toBeUndefined()
  })

  it('uses the generic message for an unavailable result without specific field failures', async () => {
    const { fake, poller, store } = await setup({ [REFRESH]: () => refreshResult({ status: 'unavailable' }) })
    await poller.refreshMetadata()
    expect(store.faults.metadata?.message).toBe('Metadata refresh incomplete.')
    expect(fake.calls()).toEqual([REFRESH, ...INITIAL])
  })

  it.each([
    { mode: 'legacy', accounts: accountsLegacy, reason: 'Needs named accounts' },
    { mode: 'unavailable', accounts: () => jsonError(409, 'Unavailable'), reason: 'Account management is unavailable for this process' },
  ])('disables refresh in $mode mode without an Accounts fault', async ({ mode, accounts, reason }) => {
    const { fake, poller, store } = await setup({ '/dashboard/api/accounts': accounts })
    await poller.loadAllViews()
    expect(store.app.accountsMode).toBe(mode)
    expect(store.faults.accounts).toBeUndefined()
    expect(store.metadataUnavailableReason()).toBe(reason)
    fake.clear()
    await poller.refreshMetadata()
    expect(fake.calls()).toEqual([])
  })

  it('records a failed POST without sending follow-up GETs', async () => {
    const { fake, poller, store } = await setup({ [REFRESH]: () => jsonError(500, 'Refresh failed') })
    await poller.refreshMetadata()
    expect(store.faults.metadata?.message).toBe('Refresh failed')
    expect(fake.calls()).toEqual([REFRESH])
  })

  it('does not start follow-up GETs if stopped during the POST', async () => {
    const { fake, poller } = await setup()
    const post = fake.hold(REFRESH)
    const refreshing = poller.refreshMetadata()
    poller.stopAll()
    post.release()
    await refreshing
    expect(fake.calls()).toEqual([REFRESH])
  })
})

describe('Overview connection and restart', () => {
  it('goes reconnecting, lost on the second HTTP failure, then connected and announces recovery', async () => {
    let connected = false
    const { poller, store } = await setup({ '/dashboard/api/overview': () => connected ? overview() : jsonError(500, 'Down') })
    await poller.liveTick()
    expect(store.app.connection).toMatchObject({ state: 'reconnecting', failures: 1, lostSince: null })
    await poller.liveTick()
    expect(store.app.connection).toMatchObject({ state: 'lost', failures: 2, lostSince: new Date(NOW) })
    expect(store.announcer.text).toContain('Connection lost')
    connected = true
    await poller.retryScope('overview')
    expect(store.app.connection).toMatchObject({ state: 'connected', failures: 0, lostSince: null })
    expect(store.announcer.text).toContain('Connection restored')
  })

  it('goes lost immediately on a network failure', async () => {
    const { poller, store } = await setup({ '/dashboard/api/overview': () => { throw new TypeError('Failed to fetch') } })
    await poller.liveTick()
    expect(store.app.connection).toMatchObject({ state: 'lost', failures: 1, lostSince: new Date(NOW) })
  })

  it.each([403, 421])('blocks immediately on %s with the server message and clears it on recovery', async (status) => {
    let blocked = true
    const { poller, store } = await setup({ '/dashboard/api/overview': () => blocked ? jsonError(status, 'Dashboard access denied') : overview() })
    await poller.liveTick()
    expect(store.app.connection).toMatchObject({ state: 'blocked', blockedStatus: status, blockedMessage: 'Dashboard access denied' })
    blocked = false
    await poller.liveTick()
    expect(store.app.connection).toMatchObject({ state: 'connected', blockedStatus: 0, blockedMessage: '' })
    expect(store.announcer.text).toContain('Connection restored')
  })

  it('resets the chart and its baseline on restart', async () => {
    let uptimeMs = 50_000
    let completed = 20
    const { poller, store } = await setup({ '/dashboard/api/overview': () => overview({ uptimeMs, activity: { completed } }) })
    await poller.liveTick()
    completed = 22
    await poller.liveTick()
    const before = store.samples.first
    expect(before?.completed).toBe(20)
    uptimeMs = 1000
    completed = 1
    vi.setSystemTime(NOW + 4000)
    await poller.liveTick()
    expect(store.samples.list).toMatchObject([{ completed: 1, gap: false, t: NOW + 4000 }])
    expect(store.samples.first).toBe(store.samples.list[0])
    expect(store.app.restartedAt).toEqual(new Date(NOW + 4000))
    expect(store.announcer.text).toMatch(/^ghcp restarted at \d{2}:\d{2}:\d{2}$/)
  })
})
