import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { tick } from 'svelte'
import { accountsUi, bootstrapRouting, focusTargets, removeTarget, setDefault } from './account-actions.svelte.ts'
import { confirmState } from './confirm.svelte.ts'
import * as poller from './poller.svelte.ts'
import { page } from './redirect.ts'
import { app, faults } from './store.svelte.ts'
import { accountsRouting, clearFaults, dashboardRoutes, overview } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'

const ACCOUNTS = 'GET /dashboard/api/accounts'
const original = page.location

function setup(overrides: Parameters<typeof dashboardRoutes>[0] = {}) {
  app.data.overview = overview()
  app.data.accounts = accountsRouting()
  app.loadedAt.overview = new Date()
  app.loadedAt.accounts = new Date()
  app.accountsMode = 'routing'
  app.busy.bootstrap = false
  app.accountBusy = {}
  accountsUi.status = { text: '', tone: '' }
  accountsUi.bootstrapStatus = { text: '', tone: '' }
  clearFaults()
  const fake = createFakeFetch(dashboardRoutes({
    '/dashboard/api/accounts': () => accountsRouting({ defaultAccount: 'work' }),
    'POST /dashboard/api/accounts/default': () => accountsRouting({ defaultAccount: 'work' }),
    'DELETE /dashboard/api/accounts/personal': () => accountsRouting({ defaultAccount: 'work' }),
    'POST /dashboard/api/accounts/bootstrap': () => accountsRouting({ baseHostname: 'base.localhost' }),
    ...overrides,
  }))
  vi.stubGlobal('fetch', fake.fetch)
  return fake
}

async function answerConfirm(confirmed: boolean) {
  await tick()
  expect(confirmState.request).not.toBeNull()
  confirmState.request?.resolve(confirmed)
  await tick()
}

beforeEach(() => {
  document.body.innerHTML = ''
})

afterEach(() => {
  poller.stopAll()
  page.location = original
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  confirmState.request = null
})

describe('account mutations', () => {
  it('switches the default account, then reloads the list from the server', async () => {
    const fake = setup()
    const pending = setDefault('personal')
    expect(app.accountBusy.personal).toBe('default')
    await pending
    expect(fake.calls()).toEqual(['POST /dashboard/api/accounts/default', ACCOUNTS])
    expect(fake.log[0]!.body).toEqual({ accountName: 'personal' })
    expect(fake.log[0]!.contentType).toBe('application/json')
    expect(app.data.accounts?.defaultAccount).toBe('work')
    expect(accountsUi.status).toEqual({ text: 'Default account is now personal.', tone: 'ok' })
    expect(app.accountBusy.personal).toBeUndefined()
  })

  it('reports a failed default switch as an accounts fault and releases the row', async () => {
    setup({ 'POST /dashboard/api/accounts/default': () => jsonError(404, 'Account "personal" does not exist.') })
    await setDefault('personal')
    expect(faults.accounts?.message).toBe('Account "personal" does not exist.')
    expect(accountsUi.status).toEqual({ text: "Couldn't set the default account: Account \"personal\" does not exist.", tone: 'error' })
    expect(app.accountBusy.personal).toBeUndefined()
  })

  it('removes a non-default account after confirmation, then reloads every view', async () => {
    const fake = setup()
    const pending = removeTarget({ name: 'personal', hostname: 'personal.localhost' })
    await answerConfirm(true)
    await pending
    expect(fake.calls()).toEqual(['DELETE /dashboard/api/accounts/personal', 'GET /dashboard/api/overview', ACCOUNTS,
      'GET /dashboard/api/models', 'GET /dashboard/api/behavior', 'GET /dashboard/api/requests'])
    expect(accountsUi.status).toEqual({ text: 'Removed personal.', tone: 'ok' })
  })

  it('sends nothing when the removal is declined', async () => {
    const fake = setup()
    const pending = removeTarget({ name: 'personal', hostname: 'personal.localhost' })
    await answerConfirm(false)
    await pending
    expect(fake.calls()).toEqual([])
    expect(accountsUi.status).toEqual({ text: '', tone: '' })
  })

  it('leaves for the base hostname when the removed account serves this page', async () => {
    setup()
    const replace = vi.fn()
    page.location = { href: 'http://personal.localhost:4141/dashboard#/accounts', hostname: 'personal.localhost', replace }
    const stop = vi.spyOn(poller, 'stopAll')
    const pending = removeTarget({ name: 'personal', hostname: 'personal.localhost' })
    await answerConfirm(true)
    await pending
    expect(stop).toHaveBeenCalled()
    expect(replace).toHaveBeenCalledWith('http://localhost:4141/dashboard#/accounts')
  })

  it('enables named accounts and reopens on the base hostname', async () => {
    const fake = setup()
    const replace = vi.fn()
    page.location = { href: 'http://localhost:4141/dashboard#/accounts', hostname: 'localhost', replace }
    const stop = vi.spyOn(poller, 'stopAll')
    const pending = bootstrapRouting('default-account.localhost')
    await pending
    expect(fake.log[0]!.body).toEqual({ hostname: 'default-account.localhost' })
    expect(stop).toHaveBeenCalled()
    expect(replace).toHaveBeenCalledWith('http://base.localhost:4141/dashboard#/accounts')
    expect(app.busy.bootstrap).toBe(false)
  })

  it('moves focus to a target name cell once it renders', async () => {
    document.body.innerHTML = '<h2 id="targets-h" tabindex="-1"></h2><span id="target-work" tabindex="-1"></span>'
    await focusTargets('work')
    expect(document.getElementById('target-work')).toHaveFocus()
    await focusTargets()
    expect(document.getElementById('targets-h')).toHaveFocus()
  })
})