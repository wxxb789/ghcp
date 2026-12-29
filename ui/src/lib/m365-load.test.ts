import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { m365Probe, m365Registered, m365State } from '../test/fixtures.ts'
import { createFakeFetch } from '../test/fake-fetch.ts'
import { startRouter } from './router.svelte.ts'
import { app } from './store.svelte.ts'
import {
  applyM365State,
  loadM365,
  loadM365Once,
  m365SnapshotKey,
  m365StatusText,
  maybeAutoProbe,
  probeM365,
  reseedM365Drafts,
  resetM365Load,
} from './m365-load.svelte.ts'

let stopRouter: () => void

function resetM365() {
  Object.assign(app.m365, {
    view: null,
    snapshotKey: '',
    status: { text: '', tone: '' },
    probeStarted: false,
    probe: null,
    readiness: [],
    drafts: { endpoint: '', custom: '', hostname: '', registerHostname: 'm365.localhost', registerAccount: '', account: '', signInUpn: '' },
    dirty: { endpoint: false, hostname: false },
  })
  Object.assign(app.busy, { m365Probe: false, m365Target: false, m365Account: false, m365Hostname: false, m365SignIn: false })
}

beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} }))
  history.replaceState(null, '', '/dashboard#/accounts')
  resetM365()
  resetM365Load()
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  stopRouter()
  vi.unstubAllGlobals()
})

describe('M365 panel loading', () => {
  it('snapshot key ignores generatedAt and tracks the backend and install state', () => {
    const base = m365Registered()
    const refreshed = { ...base, generatedAt: '2026-11-05T18:00:00.000Z' }
    expect(m365SnapshotKey(refreshed)).toBe(m365SnapshotKey(base))
    expect(m365SnapshotKey({ ...base, servingBackend: 'winrt' })).not.toBe(m365SnapshotKey(base))
    expect(m365SnapshotKey({ ...base, installState: { kind: 'failed', cause: 'boom' } })).not.toBe(m365SnapshotKey(base))
  })

  it('applies an unchanged state only when forced and leaves dirty drafts alone', () => {
    const state = m365Registered()
    expect(applyM365State(state)).toBe(true)
    expect(applyM365State(state)).toBe(false)
    app.m365.drafts.hostname = 'kept.localhost'
    app.m365.dirty.hostname = true
    app.m365.drafts.endpoint = 'https://kept.delve.office.com/api/v1/llmapi'
    app.m365.dirty.endpoint = true
    expect(applyM365State({ ...state, hostname: 'm365.localhost', endpoint: 'https://df.loki.delve.office.com/api/v1/llmapi' }, true)).toBe(true)
    expect(app.m365.drafts.hostname).toBe('kept.localhost')
    expect(app.m365.drafts.endpoint).toBe('https://kept.delve.office.com/api/v1/llmapi')
    reseedM365Drafts(state)
    expect(app.m365.drafts.hostname).toBe('kept.localhost')
  })

  it('describes the resting status for both states', () => {
    expect(m365StatusText(m365State())).toBe('Not added.')
    expect(m365StatusText(m365State({ onboarding: { status: 'unavailable', reason: 'No registry.' } }))).toBe('No registry.')
    expect(m365StatusText(m365Registered())).toBe('Ready.')
    expect(m365StatusText(m365Registered({ availability: { status: 'unavailable', cause: 'gateway down' } }))).toBe('gateway down')
  })

  it('loads once per page and auto-probes exactly once on the Accounts view', async () => {
    const fake = createFakeFetch({
      '/dashboard/api/m365': () => m365State(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
    })
    vi.stubGlobal('fetch', fake.fetch)
    await loadM365Once()
    await loadM365Once()
    // The first load auto-probes, and a probe re-applies the state with one more GET.
    expect(fake.calls().filter(call => call === 'GET /dashboard/api/m365')).toHaveLength(2)
    expect(fake.calls()).toContain('POST /dashboard/api/m365/probe')
    const probes = fake.log.filter(request => request.path === '/dashboard/api/m365/probe').length
    expect(probes).toBe(1)
    app.m365.snapshotKey = ''
    await loadM365()
    await maybeAutoProbe()
    expect(fake.log.filter(request => request.path === '/dashboard/api/m365/probe')).toHaveLength(1)
  })

  it('reports probe readiness and a probe failure in the panel only', async () => {
    const fake = createFakeFetch({
      '/dashboard/api/m365': () => m365State(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
    })
    vi.stubGlobal('fetch', fake.fetch)
    await loadM365()
    expect(app.m365.readiness.map(line => line.text)).toEqual(['Platform: supported', 'Token broker: available', 'Broker accounts: 2'])
    expect(app.m365.readiness.every(line => line.tone !== 'bad')).toBe(true)

    const failing = createFakeFetch({
      'POST /dashboard/api/m365/probe': () => Response.json({ error: { message: 'probe failed' } }, { status: 500 }),
    })
    vi.stubGlobal('fetch', failing.fetch)
    await probeM365()
    expect(app.m365.readiness).toEqual([{ text: 'probe failed', tone: 'bad' }])
  })
})
