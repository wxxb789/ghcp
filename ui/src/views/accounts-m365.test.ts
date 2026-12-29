import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/svelte'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App.svelte'
import { resetM365Load } from '../lib/m365-load.svelte.ts'
import * as poller from '../lib/poller.svelte.ts'
import { startRouter } from '../lib/router.svelte.ts'
import { app } from '../lib/store.svelte.ts'
import { accountsRouting, clearFaults, dashboardRoutes, m365Probe, m365Registered, m365SignIn, m365State, overview } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'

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
  Object.assign(app.busy, { metadata: false, bootstrap: false, m365Probe: false, m365Target: false, m365Account: false, m365Hostname: false, m365SignIn: false })
  app.accountBusy = {}
}

function setup(routes: Parameters<typeof createFakeFetch>[0]) {
  const fake = createFakeFetch(dashboardRoutes(routes))
  vi.stubGlobal('fetch', fake.fetch)
  app.data.overview = overview()
  app.data.accounts = accountsRouting()
  app.loadedAt.accounts = new Date()
  app.accountsMode = 'routing'
  app.connection.state = 'connected'
  app.ui.targetsOpen = []
  resetM365()
  resetM365Load()
  clearFaults()
  return fake
}

function accountsUnavailable() {
  app.data.accounts = null
  app.loadedAt.accounts = new Date()
  app.accountsMode = 'unavailable'
}

beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} }))
  history.replaceState(null, '', '/dashboard#/accounts')
  localStorage.clear()
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  poller.stopAll()
  stopRouter()
  vi.unstubAllGlobals()
})

describe('M365 panel', () => {
  it('probes once on the first Accounts visit and offers the register form', async () => {
    const fake = setup({})
    render(App)
    expect(screen.getByRole('heading', { level: 2, name: 'M365 Copilot target' })).toBeVisible()
    await waitFor(() => expect(document.getElementById('m365-register')).toBeTruthy())
    const probes = fake.log.filter(request => request.path === '/dashboard/api/m365/probe')
    expect(probes).toHaveLength(1)
    expect(document.getElementById('m365-status')).toHaveTextContent('Not added.')
    expect(screen.getByRole('button', { name: 'Sign in another M365 account' })).toBeVisible()
    expect(document.getElementById('m365-readiness')).toHaveTextContent('Platform: supported')
  })

  it('registers the M365 target and shows the serving backend and its install state', async () => {
    const fake = setup({
      'POST /dashboard/api/m365/register': () => m365Registered(),
      '/dashboard/api/m365': () => m365State({ routing: m365Registered().routing }),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
    })
    app.m365.probe = m365Probe()
    render(App)
    await waitFor(() => expect(document.getElementById('m365-register')).toBeTruthy())
    await fireEvent.click(document.getElementById('m365-register')!)
    await waitFor(() => expect(fake.log.some(request => request.path === '/dashboard/api/m365/register')).toBe(true))
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/register')?.body).toEqual({
      account: 'ada.contoso',
      hostname: 'm365.localhost',
      endpoint: 'https://loki.delve.office.com/api/v1/llmapi',
    })
    await waitFor(() => expect(screen.getByText(/Saved\./)).toBeVisible())
  })

  it('shows the registered target with backend, install state, models and the client environment', async () => {
    setup({
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-active')).toBeTruthy())
    expect(document.getElementById('m365-summary')).toHaveTextContent('ada@contoso.com')
    expect(document.getElementById('m365-backend')).toHaveTextContent('msal')
    expect(document.getElementById('m365-install')).toHaveTextContent('installed')
    expect(document.getElementById('m365-install')).toHaveTextContent('1.2.3')
    expect(document.getElementById('m365-models')).toHaveTextContent('claude-opus-5.5')
    expect(document.getElementById('m365-client')).toHaveTextContent('ANTHROPIC_BASE_URL=http://m365.localhost:8787')
    expect(document.getElementById('m365-hostname')).toHaveValue('m365.localhost')
  })

  it('saves the selected upstream endpoint', async () => {
    const fake = setup({
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'POST /dashboard/api/m365/endpoint': () => m365Registered({ endpoint: 'https://df.loki.delve.office.com/api/v1/llmapi' }),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-endpoint')).toBeTruthy())
    const select = document.getElementById('m365-endpoint') as HTMLSelectElement
    await fireEvent.change(select, { target: { value: 'https://df.loki.delve.office.com/api/v1/llmapi' } })
    await fireEvent.click(document.getElementById('m365-endpoint-save')!)
    await waitFor(() => expect(document.getElementById('m365-endpoint-status')).toHaveTextContent('Saved upstream endpoint'))
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/endpoint')?.body).toEqual({ endpoint: 'https://df.loki.delve.office.com/api/v1/llmapi' })
  })

  it('shows the server validation error for a non-Microsoft custom endpoint', async () => {
    const fake = setup({
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'POST /dashboard/api/m365/endpoint': () => jsonError(400, 'Invalid M365 endpoint payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.'),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-custom-endpoint')).toBeTruthy())
    await fireEvent.input(document.getElementById('m365-custom-endpoint')!, { target: { value: 'https://example.test/api/v1/llmapi' } })
    await fireEvent.click(document.getElementById('m365-custom-endpoint-save')!)
    await waitFor(() => expect(document.getElementById('m365-endpoint-status')).toHaveTextContent('Invalid M365 endpoint payload'))
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/endpoint')?.body).toEqual({
      endpoint: 'https://example.test/api/v1/llmapi',
      endpoints: expect.arrayContaining(['https://example.test/api/v1/llmapi']),
    })
  })

  it('saves the hostname with the typed draft', async () => {
    const fake = setup({
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'POST /dashboard/api/m365/hostname': () => m365Registered({ hostname: 'copilot.localhost' }),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-hostname')).toBeTruthy())
    await fireEvent.input(document.getElementById('m365-hostname')!, { target: { value: 'copilot.localhost' } })
    const save = screen.getAllByRole('button', { name: 'Save hostname' })[0]!
    await fireEvent.click(save)
    await waitFor(() => expect(fake.log.some(request => request.path === '/dashboard/api/m365/hostname')).toBe(true))
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/hostname')?.body).toEqual({ hostname: 'copilot.localhost' })
  })

  it('signs in through the broker and preselects the new account', async () => {
    const fake = setup({
      'POST /dashboard/api/m365/sign-in': () => m365SignIn(),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-sign-in')).toBeTruthy())
    await fireEvent.input(document.getElementById('m365-sign-in-upn')!, { target: { value: 'new@contoso.com' } })
    await fireEvent.click(document.getElementById('m365-sign-in')!)
    await waitFor(() => expect(document.getElementById('m365-readiness')).toHaveTextContent('Signed in as new@contoso.com'))
    expect(fake.log.find(request => request.path === '/dashboard/api/m365/sign-in')?.body).toEqual({ upn: 'new@contoso.com' })
  })

  it('removes the registered M365 target after confirmation', async () => {
    let registered = true
    const fake = setup({
      '/dashboard/api/m365': () => registered ? m365Registered() : m365State(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
      'DELETE /dashboard/api/accounts/m365': () => {
        registered = false
        return accountsRouting()
      },
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-active')).toBeTruthy())
    const remove = screen.getByRole('button', { name: 'Remove M365 target' })
    await fireEvent.click(remove)
    await waitFor(() => expect(screen.getByRole('dialog', { name: /Remove m365/ })).toBeVisible())
    await fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }))
    await waitFor(() => expect(fake.log.some(request => request.path === '/dashboard/api/accounts/m365')).toBe(true))
    await waitFor(() => expect(document.getElementById('accounts-status')).toHaveTextContent('Removed m365.'))
    // The state GET after the removal changes the snapshot, so the panel returns to its not-added status.
    await waitFor(() => expect(document.getElementById('m365-status')).toHaveTextContent('Not added.'))
  })

  it('explains the unavailable onboarding state and offers no forms', async () => {
    const fake = setup({
      '/dashboard/api/m365': () => m365State({ onboarding: { status: 'unavailable', reason: 'This process was started without account management.' } }),
    })
    accountsUnavailable()
    render(App)
    await waitFor(() => expect(document.getElementById('m365-status')).toHaveTextContent('This process was started without account management.'))
    expect(document.getElementById('m365-register')).toBeNull()
    expect(screen.queryByRole('button', { name: 'Sign in another M365 account' })).toBeNull()
    expect(fake.log.some(request => request.path === '/dashboard/api/m365/probe')).toBe(false)
  })

  it.each([
    [{ kind: 'installing' }, 'installing', null],
    [{ kind: 'not_installed' }, 'not_installed', null],
    [{ kind: 'failed', cause: 'Authenticode verification failed.' }, 'failed', 'Authenticode verification failed.'],
  ])('renders backend A install state %o', async (installState, expected, cause) => {
    setup({
      '/dashboard/api/m365': () => m365Registered({ servingBackend: 'winrt', installState }),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-active')).toBeTruthy())
    expect(document.getElementById('m365-install')).toHaveTextContent(expected)
    const warning = document.querySelector('.m365 .fg-warn')
    if (cause)
      expect(warning).toHaveTextContent(cause)
    else
      expect(warning).toBeNull()
  })

  it('keeps a dirty hostname draft through a broker re-probe', async () => {
    setup({
      '/dashboard/api/m365': () => m365Registered(),
      'POST /dashboard/api/m365/probe': () => m365Probe(),
    })
    render(App)
    await waitFor(() => expect(document.getElementById('m365-hostname')).toHaveValue('m365.localhost'))
    await fireEvent.input(document.getElementById('m365-hostname')!, { target: { value: 'copilot.localhost' } })
    await fireEvent.click(screen.getAllByRole('button', { name: 'Refresh broker accounts' })[0]!)
    await waitFor(() => expect(document.getElementById('m365-readiness')).toHaveTextContent('Platform: supported'))
    expect(document.getElementById('m365-hostname')).toHaveValue('copilot.localhost')
  })

  it('re-reads the state on an accounts reload without probing again', async () => {
    const fake = setup({})
    render(App)
    await waitFor(() => expect(document.getElementById('m365-register')).toBeTruthy())
    const loads = () => fake.log.filter(request => request.path === '/dashboard/api/m365')
    const before = loads().length
    await poller.loadAccounts()
    await waitFor(() => expect(loads().length).toBeGreaterThan(before))
    expect(fake.log.filter(request => request.path === '/dashboard/api/m365/probe')).toHaveLength(1)
  })
})
