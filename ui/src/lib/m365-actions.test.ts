import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { accountsRouting, clearFaults, m365Probe, m365Registered, m365SignIn, m365State } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'
import { startRouter } from './router.svelte.ts'
import { app } from './store.svelte.ts'
import {
  m365AccountCandidates,
  m365EndpointOptions,
  m365EndpointStatus,
  m365RegisterAccount,
  m365SelectedAccount,
  m365TargetAction,
  registerM365,
  saveM365Endpoint,
  signInM365,
} from './m365-actions.svelte.ts'
import { applyM365State, resetM365Load } from './m365-load.svelte.ts'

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
  Object.assign(m365TargetAction, { current: '' })
  Object.assign(m365EndpointStatus, { text: '', tone: '' })
  app.accountBusy = {}
  clearFaults()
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

describe('M365 panel mutations', () => {
  it('lists endpoint options and broker account candidates with the registered account prepended', () => {
    applyM365State(m365Registered({ account: 'missing.contoso', username: 'missing@contoso.com' }))
    app.m365.drafts.endpoint = 'https://draft.delve.office.com/api/v1/llmapi'
    expect(m365EndpointOptions()).toContain('https://draft.delve.office.com/api/v1/llmapi')
    expect(new Set(m365EndpointOptions()).size).toBe(m365EndpointOptions().length)

    app.m365.probe = m365Probe()
    const candidates = m365AccountCandidates()
    expect(candidates[0]).toEqual({ homeAccountId: 'missing.contoso', upn: 'missing@contoso.com', environment: 'broker' })
    expect(candidates).toHaveLength(3)
    expect(m365SelectedAccount(candidates)).toBe('missing.contoso')
    app.m365.drafts.account = 'grace.contoso'
    expect(m365SelectedAccount(candidates)).toBe('grace.contoso')
    expect(m365RegisterAccount()).toBe('ada.contoso')
  })

  it('registers the target with the selected broker account, hostname and endpoint and reloads accounts', async () => {
    const state = m365Registered()
    const fake = createFakeFetch({
      '/dashboard/api/accounts': () => accountsRouting(),
      '/dashboard/api/m365': () => state,
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'POST /dashboard/api/m365/register': () => m365Registered(),
    })
    vi.stubGlobal('fetch', fake.fetch)
    applyM365State(state, true)
    app.m365.probe = m365Probe()
    await registerM365()
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/register')?.body).toEqual({
      account: 'ada.contoso',
      hostname: 'm365.localhost',
      endpoint: 'https://loki.delve.office.com/api/v1/llmapi',
    })
    expect(app.m365.view?.registered).toBe(true)
    expect(app.m365.status).toEqual({ text: 'Saved.', tone: 'ok' })
    expect(fake.calls()).toContain('GET /dashboard/api/accounts')
  })

  it('saves the selected endpoint and reports it in the endpoint status', async () => {
    const fake = createFakeFetch({
      '/dashboard/api/accounts': () => accountsRouting(),
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'POST /dashboard/api/m365/endpoint': () => m365Registered({ endpoint: 'https://df.loki.delve.office.com/api/v1/llmapi' }),
    })
    vi.stubGlobal('fetch', fake.fetch)
    applyM365State(m365Registered(), true)
    app.m365.drafts.endpoint = 'https://df.loki.delve.office.com/api/v1/llmapi'
    app.m365.dirty.endpoint = true
    await saveM365Endpoint(false)
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/endpoint')?.body).toEqual({ endpoint: 'https://df.loki.delve.office.com/api/v1/llmapi' })
    expect(m365EndpointStatus).toEqual({ text: 'Saved upstream endpoint: https://df.loki.delve.office.com/api/v1/llmapi', tone: 'ok' })
    expect(app.m365.dirty.endpoint).toBe(false)
  })

  it('posts a custom endpoint with the merged endpoint list and keeps the error locally', async () => {
    const fake = createFakeFetch({
      '/dashboard/api/accounts': () => accountsRouting(),
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/endpoint': () => jsonError(400, 'Invalid M365 endpoint payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.'),
    })
    vi.stubGlobal('fetch', fake.fetch)
    applyM365State(m365Registered(), true)
    app.m365.drafts.custom = 'https://custom.example.test/api/v1/llmapi'
    await saveM365Endpoint(true)
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/endpoint')?.body).toEqual({
      endpoint: 'https://custom.example.test/api/v1/llmapi',
      endpoints: [...m365EndpointOptions(), 'https://custom.example.test/api/v1/llmapi'],
    })
    expect(m365EndpointStatus.tone).toBe('bad')
    expect(m365EndpointStatus.text).toContain('Invalid M365 endpoint payload')
    expect(app.m365.status.tone).toBe('error')
    expect(app.m365.drafts.custom).toBe('https://custom.example.test/api/v1/llmapi')
  })

  it('signs in through the broker, probes again and preselects the new account without applying it', async () => {
    const fake = createFakeFetch({
      '/dashboard/api/m365': () => m365State(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'POST /dashboard/api/m365/sign-in': () => m365SignIn(),
    })
    vi.stubGlobal('fetch', fake.fetch)
    applyM365State(m365State(), true)
    app.m365.drafts.signInUpn = 'new@contoso.com'
    await signInM365()
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/sign-in')?.body).toEqual({ upn: 'new@contoso.com' })
    expect(app.m365.drafts.account).toBe('new.contoso')
    expect(app.m365.drafts.registerAccount).toBe('new.contoso')
    expect(app.m365.readiness[0]?.text).toContain('Signed in as new@contoso.com')
    expect(fake.log.filter(request => request.path === '/dashboard/api/m365/probe').length).toBe(1)
  })
})
