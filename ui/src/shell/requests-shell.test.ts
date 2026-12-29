import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/svelte'
import { tick } from 'svelte'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App.svelte'
import { startRouter } from '../lib/router.svelte.ts'
import { app, raiseFault } from '../lib/store.svelte.ts'
import { clearFaults, overview, request, requests } from '../test/fixtures.ts'

let stopRouter: () => void

beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: false,
    media: query,
    addEventListener() {},
    removeEventListener() {},
  }))
  history.replaceState(null, '', '/dashboard#/requests')
  localStorage.clear()
  clearFaults()
  app.data.overview = overview()
  app.data.accounts = null
  app.data.requests = requests({ recent: [request('r1')] })
  app.loadedAt.requests = new Date()
  app.accountsMode = 'routing'
  app.connection.state = 'connected'
  app.selection.requestId = null
  app.live = true
  app.prefs.shortcuts = true
  app.ui.issuesOpen = false
  app.ui.shortcutsOpen = false
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  stopRouter()
  vi.unstubAllGlobals()
})

describe('requests shell integration', () => {
  it('marks the Requests rail item active and titles the tab Requests', async () => {
    render(App)
    const nav = within(screen.getByRole('navigation', { name: 'Dashboard views' }))
    expect(nav.getByRole('link', { name: 'Requests' })).toHaveAttribute('aria-current', 'page')
    expect(nav.getByRole('link', { name: 'Overview' })).not.toHaveAttribute('aria-current')
    expect(screen.getByRole('heading', { level: 1 })).toHaveAccessibleName('Requests')
    await waitFor(() => expect(document.title).toBe('Requests · ghcp'))
  })

  it('navigates to Requests with the 2 shortcut', async () => {
    history.replaceState(null, '', '/dashboard#/overview')
    stopRouter()
    stopRouter = startRouter(() => {})
    render(App)
    expect(screen.getByRole('heading', { level: 1 })).toHaveAccessibleName('Overview')

    await fireEvent.keyDown(window, { key: '2' })
    await tick()
    await waitFor(() => expect(location.hash).toBe('#/requests'))
    await waitFor(() => expect(screen.getByRole('heading', { level: 1 })).toHaveAccessibleName('Requests'))
  })

  it('focuses the Requests filter with / and leaves the key alone on Overview', async () => {
    const first = render(App)
    const search = screen.getByRole('searchbox', { name: 'Filter requests' })
    await fireEvent.keyDown(window, { key: '/' })
    expect(search).toHaveFocus()

    first.unmount()
    stopRouter()
    history.replaceState(null, '', '/dashboard#/overview')
    stopRouter = startRouter(() => {})
    render(App)
    await fireEvent.keyDown(window, { key: '/' })
    expect(document.body).toHaveFocus()
  })

  it('keeps the connection strip overview-driven while surfacing a Requests fault', async () => {
    raiseFault('requests', new Error('Requests offline'))
    render(App)
    const connection = within(screen.getByRole('group', { name: 'Connection' }))
    expect(connection.getByText('Connected')).toBeVisible()
    expect(screen.getByText(/^Couldn't load Requests: Requests offline$/)).toBeVisible()
    expect(screen.getByRole('button', { name: 'Retry' })).toBeVisible()

    const context = within(screen.getByRole('group', { name: 'Page context' }))
    expect(context.getByRole('button', { name: '1 issue' })).toBeVisible()
  })
})
