import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/svelte'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App.svelte'
import { addForm } from '../lib/device-auth.svelte.ts'
import { resetM365Load } from '../lib/m365-load.svelte.ts'
import * as poller from '../lib/poller.svelte.ts'
import { startRouter } from '../lib/router.svelte.ts'
import { app } from '../lib/store.svelte.ts'
import { account, accountsLegacy, accountsRouting, authenticationSession, clearFaults, dashboardRoutes, overview } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'

let stopRouter: () => void

interface State { default: string, added: boolean, removedPersonal: boolean }

function listFor(state: State) {
  const names = state.removedPersonal ? ['work'] : ['personal', 'work']
  const accounts = names.map(name => account({
    name,
    hostname: `${name}.localhost`,
    isDefault: name === state.default,
    identity: name === 'work' ? 'octo-work' : 'octocat',
    github: { status: 'ok', login: name === 'work' ? 'octo-work' : 'octocat', accountType: 'individual' },
  }))
  if (state.added)
    accounts.push(account({ name: 'extra', hostname: 'extra.localhost', identity: 'extra-user', isDefault: false }))
  return accountsRouting({ defaultAccount: state.default, accounts })
}

function setup(mode: 'routing' | 'legacy' | 'unavailable' = 'routing') {
  const state: State = { default: 'work', added: false, removedPersonal: false }
  const fake = createFakeFetch(dashboardRoutes({
    '/dashboard/api/accounts': () => {
      if (mode === 'unavailable')
        return jsonError(409, 'Account management is unavailable for this process configuration.')
      return mode === 'legacy' ? accountsLegacy() : listFor(state)
    },
    'POST /dashboard/api/accounts': () => authenticationSession(),
    'GET /dashboard/api/account-auth/session-1': () => authenticationSession({ state: 'succeeded', accountName: 'extra' }),
    'POST /dashboard/api/accounts/default': () => { state.default = 'personal'; return listFor(state) },
    'DELETE /dashboard/api/accounts/personal': () => { state.removedPersonal = true; return listFor(state) },
    'POST /dashboard/api/accounts/bootstrap': () => accountsRouting({ baseHostname: 'base.localhost' }),
  }))
  vi.stubGlobal('fetch', fake.fetch)
  app.data.overview = overview()
  app.data.accounts = null
  app.loadedAt.accounts = null
  app.accountsMode = 'unknown'
  app.connection.state = 'connected'
  app.deviceAuth.busy = false
  app.deviceAuth.session = null
  app.ui.targetsOpen = []
  app.accountBusy = {}
  clearFaults()
  Object.assign(addForm, { name: '', hostname: '', gheDomain: '', hostnameDirty: false, status: { text: '', tone: '' } })
  return { fake, state }
}

async function loadAccounts() {
  const response = await fetch('/dashboard/api/accounts')
  app.data.accounts = await response.json() as typeof app.data.accounts
  app.loadedAt.accounts = new Date()
  if (modeRouting(app.data.accounts))
    app.accountsMode = 'routing'
}

function modeRouting(accounts: typeof app.data.accounts) {
  return accounts?.routingEnabled === true
}

beforeEach(async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} }))
  history.replaceState(null, '', '/dashboard#/accounts')
  localStorage.clear()
  resetM365Load()
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  poller.stopAll()
  stopRouter()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('Accounts view', () => {
  it('lists every target with its identity, health, quota and the base hostname', async () => {
    setup()
    await loadAccounts()
    render(App)
    expect(screen.getByRole('heading', { level: 1, name: 'Accounts' })).toBeVisible()
    expect(document.getElementById('accounts-summary')).toHaveTextContent('Base hostname localhost')
    const rows = screen.getAllByRole('row').filter(row => row.querySelector('[id^=target-]'))
    expect(rows).toHaveLength(2)
    expect(document.getElementById('target-work')).toHaveTextContent('work')
    expect(screen.getAllByText('default').length).toBeGreaterThan(0)
    const table = screen.getByRole('table')
    expect(within(table).getByText('octo-work')).toBeVisible()
    expect(within(table).getAllByText('github.com').length).toBeGreaterThan(0)
    expect(within(table).getAllByText('ok').length).toBeGreaterThan(0)
    expect(within(table).getAllByText(/Premium 812 \/ 1,000/).length).toBeGreaterThan(0)
  })

  it('explains that account management is unavailable on a 409 process', async () => {
    setup('unavailable')
    app.accountsMode = 'unavailable'
    render(App)
    expect(screen.getByText('Named-account management is unavailable')).toBeVisible()
    expect(screen.queryByRole('heading', { name: 'Add GitHub account' })).not.toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it('offers the named-account bootstrap form in legacy mode and posts the hostname', async () => {
    const { fake } = setup('legacy')
    app.data.accounts = accountsLegacy()
    app.loadedAt.accounts = new Date()
    app.accountsMode = 'legacy'
    render(App)
    const input = screen.getByLabelText(/Dedicated hostname/)
    expect(input).toHaveValue('default-account.localhost')
    await fireEvent.input(input, { target: { value: 'base.localhost' } })
    await fireEvent.click(screen.getByRole('button', { name: 'Enable named accounts' }))
    await waitFor(() => expect(fake.calls()).toContain('POST /dashboard/api/accounts/bootstrap'))
    expect(fake.log.find(request => request.path === '/dashboard/api/accounts/bootstrap')?.body).toEqual({ hostname: 'base.localhost' })
  })

  it('runs a device authorization from the Add form and shows the new account', async () => {
    const { fake, state } = setup()
    await loadAccounts()
    state.added = false
    render(App)
    // The M365 panel also renders a Hostname field, so scope these to the Add account form.
    const addFormElement = document.getElementById('account-add-form')!
    const name = within(addFormElement).getByLabelText('Name')
    await fireEvent.input(name, { target: { value: 'extra' } })
    expect(within(addFormElement).getByLabelText('Hostname')).toHaveValue('extra.localhost')
    await fireEvent.submit(document.getElementById('account-add-form')!)
    await waitFor(() => expect(app.deviceAuth.session?.state).toBe('pending'))
    expect(fake.log.find(request => request.method === 'POST' && request.path === '/dashboard/api/accounts')?.body).toEqual({ accountName: 'extra', hostname: 'extra.localhost', gheDomain: '' })
    expect(await screen.findByText('ABCD-1234')).toBeVisible()
    state.added = true
    await waitFor(() => expect(document.getElementById('account-add-status')).toHaveTextContent('Account added'), { timeout: 4000 })
    await waitFor(() => expect(document.getElementById('target-extra')).toHaveTextContent('extra'))
  })

  it('switches the default account and re-tags the rows', async () => {
    setup()
    await loadAccounts()
    render(App)
    const personalRow = document.getElementById('target-personal')!.closest('tr')!
    await fireEvent.click(within(personalRow).getByRole('button', { name: 'Set default' }))
    await waitFor(() => expect(document.getElementById('accounts-status')).toHaveTextContent('Default account is now personal.'))
    const rows = screen.getAllByRole('row').filter(row => row.querySelector('[id^=target-]'))
    expect(within(personalRow).getByText('default')).toBeVisible()
    expect(within(rows[1]!).queryByText('default')).not.toBeInTheDocument()
  })

  it('refuses to remove the default account and removes a non-default one after confirmation', async () => {
    setup()
    await loadAccounts()
    render(App)
    const workRow = document.getElementById('target-work')!.closest('tr')!
    expect(within(workRow).getByText('Choose another default account before removing this one.')).toBeVisible()
    const personalRow = document.getElementById('target-personal')!.closest('tr')!
    await fireEvent.click(within(personalRow).getByRole('button', { name: 'Remove' }))
    await waitFor(() => expect(screen.getByRole('dialog', { name: /Remove personal/ })).toBeVisible())
    await fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }))
    await waitFor(() => expect(document.getElementById('target-personal')).toBeNull())
    await waitFor(() => expect(document.getElementById('accounts-status')).toHaveTextContent('Removed personal.'))
  })

  it('opens a row detail with copyable base URLs', async () => {
    setup()
    await loadAccounts()
    render(App)
    const workRow = document.getElementById('target-work')!.closest('tr')!
    await fireEvent.click(within(workRow).getByRole('button', { name: 'Details' }))
    expect(screen.getByText('Client base URL')).toBeVisible()
    expect(screen.getByText('http://work.localhost:4141/v1')).toBeVisible()
    expect(screen.getByRole('button', { name: 'Copy Client base URL' })).toBeVisible()
  })
})
