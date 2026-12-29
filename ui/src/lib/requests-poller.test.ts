import type { RouteHandler } from '../test/fake-fetch.ts'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'
import { clearFaults, dashboardRoutes, requests } from '../test/fixtures.ts'
import * as poller from './poller.svelte.ts'
import { router } from './router.svelte.ts'
import * as store from './store.svelte.ts'

const OVERVIEW = 'GET /dashboard/api/overview'
const ACCOUNTS = 'GET /dashboard/api/accounts'
const MODELS = 'GET /dashboard/api/models'
const BEHAVIOR = 'GET /dashboard/api/behavior'
const REQUESTS = 'GET /dashboard/api/requests'

function setup(routes: Record<string, RouteHandler> = {}) {
  router.view = 'requests'
  router.params = {}
  store.app.data.overview = null
  store.app.data.accounts = null
  store.app.data.requests = null
  store.app.loadedAt.overview = null
  store.app.loadedAt.accounts = null
  store.app.loadedAt.requests = null
  store.app.accountsMode = 'unknown'
  store.app.live = true
  store.announcer.text = ''
  Object.assign(store.app.connection, { state: 'connecting', failures: 0, rttMs: null, lostSince: null, blockedMessage: '', blockedStatus: 0 })
  clearFaults()
  vi.useFakeTimers()
  vi.setSystemTime(Date.parse('2026-11-05T14:10:00Z'))
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false)
  const fake = createFakeFetch(dashboardRoutes(routes))
  vi.stubGlobal('fetch', fake.fetch)
  return { fake, hidden }
}

afterEach(() => {
  poller.stopAll()
  router.view = 'overview'
  router.params = {}
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('requests polling', () => {
  it('loads the requests ring with every other data scope at startup', async () => {
    const { fake } = setup()
    await poller.startPolling()
    expect(fake.calls()).toEqual([OVERVIEW, ACCOUNTS, MODELS, BEHAVIOR, REQUESTS])
    expect(store.app.data.requests?.capacity).toBe(256)
    expect(store.app.loadedAt.requests).toEqual(new Date(Date.parse('2026-11-05T14:10:00Z')))
  })

  it('polls overview and requests together on a live tick in the Requests view', async () => {
    const { fake } = setup()
    await poller.liveTick()
    expect(fake.calls()).toEqual([OVERVIEW, REQUESTS])
    fake.clear()
    router.view = 'overview'
    await poller.liveTick()
    expect(fake.calls()).toEqual([OVERVIEW])
  })

  it('drops a live tick while paused, hidden or holding the lock', async () => {
    const { fake, hidden } = setup()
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
    await vi.advanceTimersByTimeAsync(0)
    expect(fake.calls()).toEqual([OVERVIEW, REQUESTS])
  })

  it('refreshes only the requests scope when the view is entered', async () => {
    const { fake } = setup()
    await poller.refreshSelectedView('requests')
    expect(fake.calls()).toEqual([REQUESTS])
    expect(store.app.data.requests).toEqual(requests())
    expect(store.app.data.overview).toBeNull()
  })

  it('keeps a requests fault independent of the overview connection and clears it on retry', async () => {
    let fail = true
    const { fake } = setup({ '/dashboard/api/requests': () => fail ? jsonError(500, 'Requests offline') : requests({ recent: [] }) })
    await poller.loadAllViews()
    expect(store.app.connection.state).toBe('connected')
    expect(store.faults.requests?.message).toBe('Requests offline')
    expect(store.faults.overview).toBeUndefined()
    expect(store.app.data.requests).toBeNull()

    fail = false
    fake.clear()
    await poller.retryScope('requests')
    expect(fake.calls()).toEqual([REQUESTS])
    expect(store.faults.requests).toBeUndefined()
    expect(store.app.data.requests?.capacity).toBe(256)
    expect(store.announcer.text).toContain('Requests recovered')
  })
})
