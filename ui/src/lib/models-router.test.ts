import { afterEach, describe, expect, it, vi } from 'vitest'
import * as poller from './poller.svelte.ts'
import { app } from './store.svelte.ts'
import { buildHash, parseHash, replaceParams, router, startRouter, VIEWS } from './router.svelte.ts'
import { createFakeFetch } from '../test/fake-fetch.ts'
import { clearFaults, dashboardRoutes } from '../test/fixtures.ts'

describe('configure views routing', () => {
  it('parses every Models param and drops invalid values', () => {
    expect(parseHash('#/models?target=personal&q=gpt&group=0&sort=desc')).toEqual({
      view: 'models',
      params: { target: 'personal', q: 'gpt', group: '0', sort: 'desc' },
    })
    expect(parseHash('#/models?target=&group=2&sort=up&id=x').params).toEqual({})
    expect(parseHash('#/accounts?section=quota').params).toEqual({})
    expect(parseHash('#/behavior?q=x').params).toEqual({})
  })

  it('builds canonical hashes with the accepted params only', () => {
    expect(buildHash('models')).toBe('#/models')
    expect(buildHash('models', { target: 'work', group: '0', sort: 'desc', q: 'x' })).toBe('#/models?target=work&group=0&sort=desc&q=x')
    expect(buildHash('models', { target: '', group: '3' })).toBe('#/models')
    expect(buildHash('accounts')).toBe('#/accounts')
    expect(buildHash('behavior')).toBe('#/behavior')
  })

  it('lists the Monitor views in rail order with their labels', () => {
    expect(VIEWS).toEqual(['overview', 'requests', 'accounts', 'models', 'behavior'])
  })

  it('titles each configure view from its hash', () => {
    const titles: string[] = []
    for (const view of ['accounts', 'models', 'behavior'] as const) {
      history.replaceState(null, '', `/dashboard#/${view}`)
      const stop = startRouter(() => {})
      titles.push(document.title)
      expect(router.view).toBe(view)
      stop()
    }
    expect(titles).toEqual(['Accounts · ghcp', 'Models · ghcp', 'Behavior · ghcp'])
  })

  it('keeps the target param while filtering and removes params without history', () => {
    history.replaceState(null, '', '/dashboard#/models?target=personal')
    startRouter(() => {})()
    replaceParams({ q: 'gpt' })
    expect(location.hash).toBe('#/models?target=personal&q=gpt')
    replaceParams({ target: undefined })
    expect(location.hash).toBe('#/models?q=gpt')
  })

  it('loads every data scope once at startup, including a deep-linked Models view', async () => {
    const fake = createFakeFetch(dashboardRoutes())
    vi.stubGlobal('fetch', fake.fetch)
    app.data.models = null
    app.data.behavior = null
    app.loadedAt.models = null
    app.loadedAt.behavior = null
    clearFaults()
    history.replaceState(null, '', '/dashboard#/models')
    startRouter(() => {})()
    await poller.startPolling()
    expect(fake.calls().filter(call => call === 'GET /dashboard/api/models')).toHaveLength(1)
    expect(fake.calls().filter(call => call === 'GET /dashboard/api/behavior')).toHaveLength(1)
    expect(app.loadedAt.models).not.toBeNull()
    expect(app.loadedAt.behavior).not.toBeNull()
  })

  it('loads the configure scopes at startup on Overview too, so later navigation needs no prefetch', async () => {
    const fake = createFakeFetch(dashboardRoutes())
    vi.stubGlobal('fetch', fake.fetch)
    app.data.models = null
    app.loadedAt.models = null
    app.data.behavior = null
    app.loadedAt.behavior = null
    clearFaults()
    history.replaceState(null, '', '/dashboard#/overview')
    startRouter(() => {})()
    await poller.startPolling()
    expect(fake.calls().filter(call => call === 'GET /dashboard/api/models')).toHaveLength(1)
    expect(fake.calls().filter(call => call === 'GET /dashboard/api/behavior')).toHaveLength(1)
    expect(app.loadedAt.models).not.toBeNull()
    expect(app.loadedAt.behavior).not.toBeNull()
  })
})

afterEach(() => {
  poller.stopAll()
  vi.unstubAllGlobals()
  history.replaceState(null, '', '/dashboard#/overview')
})
